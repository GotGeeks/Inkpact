using Inkpact.Api.Metrics;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Reminders;

/// <summary>What one round of the reminder job did, counted.</summary>
public readonly record struct ReminderRound(int Sent, int NotSent, int ToTryAgain, int GivenUp)
{
    public int Handled => Sent + NotSent + ToTryAgain + GivenUp;

    public static ReminderRound operator +(ReminderRound a, ReminderRound b) =>
        new(a.Sent + b.Sent, a.NotSent + b.NotSent, a.ToTryAgain + b.ToTryAgain, a.GivenUp + b.GivenUp);
}

/// <summary>The ways a reminder goes out, for the log and the metrics: fixed words.</summary>
public static class ReminderWays
{
    public const string Push = "push";
    public const string Mail = "mail";

    public static readonly IReadOnlyList<string> All = [Push, Mail];
}

/// <summary>What became of sending one reminder one way.</summary>
public enum ReminderOutcome
{
    Sent,

    /// <summary>The person has not turned this way on.</summary>
    NotWanted,

    /// <summary>No connection, or an answer that says "not now".</summary>
    Later,

    /// <summary>Refused: trying again does not help.</summary>
    Refused,
}

/// <summary>
/// Sends the reminders whose time has come, one way (run 2.6, decision 6; by mail as well since run 2.10). Checked when it is sent,
/// not when it was set: a reminder of a page that is in the trash, no longer a to-do, done, due at another time, or that its person
/// may no longer see, goes without a message, as does one more than a day late, or of someone who did not turn this way on.
/// <para>
/// Each way has rounds, tries and a state of its own (<see cref="Columns"/>). So a mail that is tried again does not repeat the
/// notification, and a mail server that hangs holds up no notification.
/// </para>
/// <para>
/// Each reminder is claimed on its own, with a lease long enough to send it, and sent outside any transaction, so a slow service holds
/// no lock. What became of it is written only over the claim: a reminder that its person set again, moved or turned off while it was
/// being sent is left as they left it.
/// </para>
/// </summary>
public abstract class ReminderRounds(IServiceScopeFactory scopes, TimeProvider time, ServerMetrics metrics, ILogger logger)
{
    /// <summary>The longest a reminder may be late: one later than that, after the server was down, is not sent at all.</summary>
    public static readonly TimeSpan MaxLate = TimeSpan.FromHours(24);

    /// <summary>
    /// How long a round has a claimed reminder to itself before another round may take it: more than sending it to the most
    /// devices a person may have, each to its timeout, and more than a mail may take.
    /// </summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long a round waits for a reminder that something else is changing. Deleting a large workspace holds its reminders for minutes,
    /// and the others must not wait for that.
    /// </summary>
    private static readonly TimeSpan ClaimTimeout = TimeSpan.FromSeconds(2);

    /// <summary>When nothing took it for want of a connection or an answer: tried again after each of these, then given up.</summary>
    public static readonly IReadOnlyList<TimeSpan> RetryAfter = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    /// <summary>The longest title a message carries; push messages are small, and a notification shows less.</summary>
    public const int MaxTitleLength = 200;

    /// <summary>The properties of <see cref="Reminder"/> that hold the state of this way.</summary>
    protected sealed record StateColumns(string DeliveredAt, string Attempts, string NextAttemptAt);

    /// <summary>A reminder taken by this round: as it was read, and the end of the lease that marks it as this round's.</summary>
    protected sealed record Claim(Guid Id, Guid PageId, Guid UserId, DateTimeOffset RemindAt, int Attempts, DateTimeOffset Lease)
    {
        /// <summary>Whether it is given up when nothing takes it now either.</summary>
        public bool LastTry => Attempts >= RetryAfter.Count;
    }

    protected sealed record PageFacts(string Title, bool IsTodo, DateTimeOffset? CompletedAt, DateTimeOffset? DueAt);

    /// <summary>Whether this way is there at all.</summary>
    public virtual bool Enabled => true;

    /// <summary>One of <see cref="ReminderWays"/>.</summary>
    protected abstract string Way { get; }

    protected abstract StateColumns Columns { get; }

    /// <summary>Whose reminders this way may send at all; all of them where nothing is said.</summary>
    protected virtual IQueryable<Reminder> Wanted(InkpactDbContext db, DateTimeOffset now) => db.Reminders;

    protected abstract Task<ReminderOutcome> SendAsync(InkpactDbContext db, Claim claim, PageFacts page, CancellationToken cancellationToken);

    /// <summary>Every reminder whose time has come, one at a time, until none is left.</summary>
    public async Task<ReminderRound> DeliverDueAsync(CancellationToken cancellationToken = default)
    {
        var total = new ReminderRound();
        var held = new List<Guid>();
        while (await ClaimAsync(held, cancellationToken) is { } claim)
        {
            var round = await HandleAsync(claim, cancellationToken);
            metrics.Reminder(Way, round);
            total += round;
        }

        if (total.Handled > 0)
        {
            logger.LogInformation(
                "Reminders by {Way}: {Sent} sent, {NotSent} not sent, {ToTryAgain} to try again, {GivenUp} given up",
                Way, total.Sent, total.NotSent, total.ToTryAgain, total.GivenUp);
        }

        return total;
    }

    /// <summary>
    /// The reminder whose time came first, given a lease so that no other round takes it while this one sends. Read without a lock, and
    /// taken in one statement that only works while it is as it was read: of two rounds at once (a second app on the same database) one
    /// gets it, and the other looks again. No row is skipped at once for being locked: the other way of sending may hold it for a moment,
    /// and this one would then be a whole round late. One that stays locked goes into <paramref name="held"/>, for the next round.
    /// </summary>
    private async Task<Claim?> ClaimAsync(List<Guid> held, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        while (true)
        {
            var now = time.GetUtcNow();
            var due = await Wanted(db, now)
                .Where(r => r.RemindAt <= now && !held.Contains(r.Id)
                    && EF.Property<DateTimeOffset?>(r, Columns.DeliveredAt) == null
                    && (EF.Property<DateTimeOffset?>(r, Columns.NextAttemptAt) == null || EF.Property<DateTimeOffset?>(r, Columns.NextAttemptAt) <= now))
                .OrderBy(r => r.RemindAt).ThenBy(r => r.Id)
                .Select(r => new
                {
                    r.Id,
                    r.PageId,
                    r.UserId,
                    r.RemindAt,
                    Attempts = EF.Property<int>(r, Columns.Attempts),
                    NextAttemptAt = EF.Property<DateTimeOffset?>(r, Columns.NextAttemptAt),
                })
                .FirstOrDefaultAsync(cancellationToken);
            if (due is null)
            {
                return null;
            }

            // Postgres keeps microseconds: the lease is compared again when the outcome is written, so it must survive the trip.
            DateTimeOffset? lease = ToMicroseconds(now + Lease);
            var claiming = db.Reminders
                .Where(r => r.Id == due.Id && r.RemindAt == due.RemindAt
                    && EF.Property<DateTimeOffset?>(r, Columns.DeliveredAt) == null
                    && EF.Property<DateTimeOffset?>(r, Columns.NextAttemptAt) == due.NextAttemptAt);
            db.Database.SetCommandTimeout(ClaimTimeout);
            try
            {
                if (await claiming.ExecuteUpdateAsync(
                    set => set.SetProperty(r => EF.Property<DateTimeOffset?>(r, Columns.NextAttemptAt), lease), cancellationToken) == 1)
                {
                    return new Claim(due.Id, due.PageId, due.UserId, due.RemindAt, due.Attempts, lease.Value);
                }
            }
            catch (Exception exception) when (exception.GetBaseException() is TimeoutException)
            {
                logger.LogDebug("Reminder {ReminderId} is held by something else, left for the next round", due.Id);
                held.Add(due.Id);
            }
            finally
            {
                db.Database.SetCommandTimeout((int?)null);
            }
        }
    }

    private async Task<ReminderRound> HandleAsync(Claim claim, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        try
        {
            return await DeliverAsync(scope.ServiceProvider, db, claim, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Counted as a try that failed, so one reminder that always fails cannot hold up the others for good.
            logger.LogError(exception, "Reminder {ReminderId} could not be handled", claim.Id);
            return await FailedAsync(db, claim, cancellationToken);
        }
    }

    private async Task<ReminderRound> DeliverAsync(IServiceProvider services, InkpactDbContext db, Claim claim, CancellationToken cancellationToken)
    {
        var page = await db.Pages.AsNoTracking()
            .Where(p => p.Id == claim.PageId)
            .Select(p => new PageFacts(p.Title, p.IsTodo, p.CompletedAt, p.DueAt))
            .SingleOrDefaultAsync(cancellationToken);

        var reason = WhyNot(claim, page, time.GetUtcNow());
        if (reason is null && !await services.GetRequiredService<TreeService>().IsLiveAsync(claim.PageId, cancellationToken))
        {
            reason = "in_trash";
        }

        if (reason is null
            && await services.GetRequiredService<IPermissionService>().GetPageRoleAsync(claim.UserId, claim.PageId, cancellationToken) < WorkspaceRole.Viewer)
        {
            reason = "no_access";
        }

        if (reason is not null)
        {
            return await NotSentAsync(db, claim, reason, cancellationToken);
        }

        switch (await SendAsync(db, claim, page!, cancellationToken))
        {
            case ReminderOutcome.Sent:
                // Not given up when the app stops: it was sent, and would go a second time after the restart.
                await CloseAsync(db, claim, CancellationToken.None);
                return new ReminderRound(Sent: 1, NotSent: 0, ToTryAgain: 0, GivenUp: 0);
            case ReminderOutcome.NotWanted:
                return await NotSentAsync(db, claim, "not_wanted", cancellationToken);
            case ReminderOutcome.Later:
                return await FailedAsync(db, claim, cancellationToken);
            default:
                return await GiveUpAsync(db, claim, cancellationToken);
        }
    }

    private async Task<ReminderRound> NotSentAsync(InkpactDbContext db, Claim claim, string reason, CancellationToken cancellationToken)
    {
        logger.LogDebug("Reminder {ReminderId} not sent by {Way}: {Reason}", claim.Id, Way, reason);
        await CloseAsync(db, claim, cancellationToken);
        return new ReminderRound(NotSent: 1, Sent: 0, ToTryAgain: 0, GivenUp: 0);
    }

    /// <summary>Nothing took it, for want of a connection or an answer: another try later, or given up after the last.</summary>
    private async Task<ReminderRound> FailedAsync(InkpactDbContext db, Claim claim, CancellationToken cancellationToken)
    {
        if (claim.LastTry)
        {
            return await GiveUpAsync(db, claim, cancellationToken);
        }

        DateTimeOffset? next = time.GetUtcNow() + RetryAfter[claim.Attempts];
        await Claimed(db, claim).ExecuteUpdateAsync(set => set
            .SetProperty(r => EF.Property<int>(r, Columns.Attempts), claim.Attempts + 1)
            .SetProperty(r => EF.Property<DateTimeOffset?>(r, Columns.NextAttemptAt), next), cancellationToken);
        return new ReminderRound(ToTryAgain: 1, Sent: 0, NotSent: 0, GivenUp: 0);
    }

    private async Task<ReminderRound> GiveUpAsync(InkpactDbContext db, Claim claim, CancellationToken cancellationToken)
    {
        logger.LogDebug("Reminder {ReminderId} by {Way} given up after {Attempts} tries", claim.Id, Way, claim.Attempts + 1);
        await CloseAsync(db, claim, cancellationToken);
        return new ReminderRound(GivenUp: 1, Sent: 0, NotSent: 0, ToTryAgain: 0);
    }

    private async Task CloseAsync(InkpactDbContext db, Claim claim, CancellationToken cancellationToken)
    {
        DateTimeOffset? now = time.GetUtcNow();
        await Claimed(db, claim).ExecuteUpdateAsync(set => set
            .SetProperty(r => EF.Property<DateTimeOffset?>(r, Columns.DeliveredAt), now)
            .SetProperty(r => EF.Property<DateTimeOffset?>(r, Columns.NextAttemptAt), (DateTimeOffset?)null), cancellationToken);
    }

    /// <summary>
    /// The reminder as this round claimed it, and nothing else: once its person moved it, set it again or turned it off, it is
    /// no longer this round's to write, and nothing is written.
    /// </summary>
    private IQueryable<Reminder> Claimed(InkpactDbContext db, Claim claim) =>
        db.Reminders.Where(r => r.Id == claim.Id && r.RemindAt == claim.RemindAt
            && EF.Property<DateTimeOffset?>(r, Columns.DeliveredAt) == null
            && EF.Property<DateTimeOffset?>(r, Columns.NextAttemptAt) == claim.Lease);

    /// <summary>Why this reminder goes without a message, from what is known without asking more; null: send it.</summary>
    private static string? WhyNot(Claim claim, PageFacts? page, DateTimeOffset now) => page switch
    {
        null => "no_page",
        { IsTodo: false } => "not_todo",
        { CompletedAt: not null } => "done",
        { DueAt: var due } when due != claim.RemindAt => "moved",
        _ when claim.RemindAt < now - MaxLate => "too_late",
        _ => null,
    };

    /// <summary>A title no longer than <see cref="MaxTitleLength"/>, never cut through a character made of two.</summary>
    internal static string Cut(string title)
    {
        if (title.Length <= MaxTitleLength)
        {
            return title;
        }

        var length = char.IsHighSurrogate(title[MaxTitleLength - 1]) ? MaxTitleLength - 1 : MaxTitleLength;
        return title[..length];
    }

    private static DateTimeOffset ToMicroseconds(DateTimeOffset value) =>
        new(value.Ticks - (value.Ticks % 10), value.Offset);
}
