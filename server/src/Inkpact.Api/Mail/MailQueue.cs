namespace Inkpact.Api.Mail;

/// <summary>
/// A mail to make and send. <paramref name="Prepare"/> makes it when its turn comes, or answers null when there is none to send
/// after all; <paramref name="StillWanted"/> is asked before it is tried again. <paramref name="Done"/> hears of a mail that was made
/// how it ended, once: true when the mail server took it, false when it is not sent any more.
/// </summary>
public sealed record MailJob(
    string Kind,
    Func<IServiceProvider, CancellationToken, Task<OutgoingMail?>> Prepare,
    Func<IServiceProvider, CancellationToken, Task<bool>>? StillWanted = null,
    Func<IServiceProvider, bool, Task>? Done = null);

/// <summary>Whether mail works: why the last one did not go out, until one does again. In memory, as what waits is.</summary>
public sealed class MailHealth
{
    private readonly Lock _lock = new();
    private volatile string? _failure;
    private string? _refusedAddress;

    /// <summary>One of <see cref="MailFailureReasons"/>, or null.</summary>
    public string? Failure => _failure;

    internal void Note(MailResult result, string to)
    {
        lock (_lock)
        {
            if (result.Sent)
            {
                (_failure, _refusedAddress) = (null, null);
            }
            else if (result.Reason != MailFailureReasons.RecipientRefused)
            {
                _failure = result.Reason;
            }
            else if (_refusedAddress is null)
            {
                // One address that does not exist any more says nothing about the others.
                _refusedAddress = to;
            }
            else if (!string.Equals(_refusedAddress, to, StringComparison.OrdinalIgnoreCase))
            {
                // A second one, and none that was taken since: many servers only say here that they do not send for this sender.
                _failure = result.Reason;
            }
        }
    }
}

/// <summary>
/// The mails that wait to be sent (run 2.10), in memory: a link that is a key to an account is never written down. So a restart
/// loses what was waiting, and a reset is asked again. One at a time, tried again after 1, 5 and 15 minutes where that can help.
/// </summary>
public sealed class MailQueue(
    IServiceScopeFactory scopes, MailSender sender, MailHealth health, TimeProvider time, ILogger<MailQueue> logger)
{
    /// <summary>The most that may wait. What comes on top is refused, so that nobody fills the memory with questions.</summary>
    public const int MaxWaiting = 200;

    /// <summary>The most that may wait when a question of a stranger is added: they leave room for the mails of people who are signed in.</summary>
    public const int MaxWaitingForStrangers = 100;

    public static readonly IReadOnlyList<TimeSpan> RetryAfter = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    private readonly Lock _lock = new();
    private readonly PriorityQueue<Waiting, (DateTimeOffset Due, long Number)> _waiting = new();
    private readonly SemaphoreSlim _added = new(0, 1);
    private long _number;

    private sealed record Waiting(MailJob Job, OutgoingMail? Mail, int Attempts);

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _waiting.Count;
            }
        }
    }

    /// <summary>Puts a mail in the queue; false when it is full.</summary>
    public bool TryAdd(MailJob job, bool fromStranger = false)
    {
        lock (_lock)
        {
            if (_waiting.Count >= (fromStranger ? MaxWaitingForStrangers : MaxWaiting))
            {
                logger.LogWarning("Mail {Kind} dropped: {Count} are waiting already", job.Kind, _waiting.Count);
                return false;
            }

            Enqueue(new Waiting(job, null, 0), time.GetUtcNow());
        }

        return true;
    }

    private void Enqueue(Waiting waiting, DateTimeOffset due)
    {
        lock (_lock)
        {
            _waiting.Enqueue(waiting, (due, _number++));
            if (_added.CurrentCount == 0)
            {
                _added.Release();
            }
        }
    }

    /// <summary>Sends everything whose time has come, one after another; answers how many the mail server took.</summary>
    internal async Task<int> SendDueAsync(CancellationToken cancellationToken = default)
    {
        var sent = 0;
        while (TakeDue() is { } waiting)
        {
            if (await HandleAsync(waiting, cancellationToken))
            {
                sent++;
            }
        }

        return sent;
    }

    /// <summary>Until there is something to send, or something may have been added.</summary>
    internal async Task WaitAsync(CancellationToken cancellationToken)
    {
        TimeSpan? until = null;
        lock (_lock)
        {
            if (_waiting.TryPeek(out _, out var next))
            {
                until = next.Due - time.GetUtcNow();
            }
        }

        if (until <= TimeSpan.Zero)
        {
            return;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var added = _added.WaitAsync(stop.Token);
        await (until is { } delay ? Task.WhenAny(added, Task.Delay(delay, time, stop.Token)) : added);
        await stop.CancelAsync();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private Waiting? TakeDue()
    {
        lock (_lock)
        {
            return _waiting.TryPeek(out var first, out var priority) && priority.Due <= time.GetUtcNow() ? _waiting.Dequeue() : null;
        }
    }

    private async Task<bool> HandleAsync(Waiting waiting, CancellationToken cancellationToken)
    {
        var mail = waiting.Mail;
        var ready = false;
        MailResult? result = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (mail is null)
            {
                mail = await waiting.Job.Prepare(scope.ServiceProvider, cancellationToken);
                if (mail is null)
                {
                    return false;
                }
            }
            else if (waiting.Job.StillWanted is { } stillWanted && !await stillWanted(scope.ServiceProvider, cancellationToken))
            {
                await DoneAsync(waiting.Job, sent: false);
                return false;
            }

            ready = true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The database, most likely. Nothing to do with the mail server, so not a failure of mail. One that is made already is
            // not sent either: whether it still may be is not known now.
            logger.LogError(exception, "Mail {Kind} could not be made or checked", waiting.Job.Kind);
        }

        if (ready)
        {
            result = await sender.SendAsync(mail!, cancellationToken);
            if (result.Sent || !result.Later)
            {
                health.Note(result, mail!.To);
                await DoneAsync(waiting.Job, result.Sent);
                return result.Sent;
            }
        }

        if (waiting.Attempts < RetryAfter.Count)
        {
            Enqueue(new Waiting(waiting.Job, mail, waiting.Attempts + 1), time.GetUtcNow() + RetryAfter[waiting.Attempts]);
            return false;
        }

        logger.LogWarning("Mail {Kind} given up after {Attempts} tries", waiting.Job.Kind, waiting.Attempts + 1);
        if (result is not null)
        {
            health.Note(result, mail!.To);
        }

        if (mail is not null)
        {
            await DoneAsync(waiting.Job, sent: false);
        }

        return false;
    }

    /// <summary>Not cancelled when the app stops: what became of the mail is certain by now.</summary>
    private async Task DoneAsync(MailJob job, bool sent)
    {
        if (job.Done is null)
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await job.Done(scope.ServiceProvider, sent);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "What became of mail {Kind} could not be stored", job.Kind);
        }
    }
}

internal sealed class MailWorker(MailQueue queue, MailOptions options, ILogger<MailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled || !options.DeliveryEnabled)
        {
            return;
        }

        try
        {
            while (true)
            {
                try
                {
                    await queue.WaitAsync(stoppingToken);
                    await queue.SendDueAsync(stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError("Sending mail failed with {Exception}; going on with the next", exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            if (queue.Count is > 0 and var lost)
            {
                logger.LogWarning("Stopping with {Count} mail(s) still waiting; they are not sent", lost);
            }
        }
    }
}

public static class MailSetup
{
    public static IServiceCollection AddMail(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(MailOptions.From(config));
        services.AddSingleton<MailSender>();
        services.AddSingleton<MailHealth>();
        services.AddSingleton<MailQueue>();
        services.AddSingleton<MailTexts>();
        services.AddHostedService<MailWorker>();
        return services;
    }
}
