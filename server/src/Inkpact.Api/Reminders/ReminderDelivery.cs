using System.Text.Json;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Push;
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

/// <summary>
/// Sends the reminders whose time has come (run 2.6, decision 6), as web push to every device where their person turned
/// reminders on. Checked when it is sent, not when it was set: a reminder of a page that is in the trash, no longer a to-do,
/// done, due at another time, or that its person may no longer see, goes without a message, as does one more than a day
/// late, or of someone with no device.
/// <para>
/// Each reminder is claimed on its own, with a lease long enough to send it to every device of its person, and sent outside
/// any transaction, so a slow push service holds no lock. What became of it is written only over the claim: a reminder that
/// its person set again, moved or turned off while it was being sent is left as they left it.
/// </para>
/// </summary>
public sealed class ReminderDelivery(IServiceScopeFactory scopes, PushSender sender, TimeProvider time, ILogger<ReminderDelivery> logger)
{
    /// <summary>The longest a reminder may be late: one later than that, after the server was down, is not sent at all.</summary>
    public static readonly TimeSpan MaxLate = TimeSpan.FromHours(24);

    /// <summary>
    /// How long a round has a claimed reminder to itself before another round may take it: more than sending it to the most
    /// devices a person may have, each to its timeout.
    /// </summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    /// <summary>When no push service took it for want of a connection or an answer: tried again after each of these, then given up.</summary>
    public static readonly IReadOnlyList<TimeSpan> RetryAfter = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    /// <summary>The longest title a notification carries; push messages are small, and a notification shows less.</summary>
    public const int MaxTitleLength = 200;

    /// <summary>Every reminder whose time has come, one at a time, until none is left.</summary>
    public async Task<ReminderRound> DeliverDueAsync(CancellationToken cancellationToken = default)
    {
        var total = new ReminderRound();
        while (await ClaimAsync(cancellationToken) is { } claim)
        {
            total += await HandleAsync(claim, cancellationToken);
        }

        if (total.Handled > 0)
        {
            logger.LogInformation(
                "Reminders: {Sent} sent, {NotSent} not sent, {ToTryAgain} to try again, {GivenUp} given up",
                total.Sent, total.NotSent, total.ToTryAgain, total.GivenUp);
        }

        return total;
    }

    /// <summary>A reminder taken by this round: as it was read, and the end of the lease that marks it as this round's.</summary>
    private sealed record Claim(Guid Id, Guid PageId, Guid UserId, DateTimeOffset RemindAt, int Attempts, DateTimeOffset Lease);

    /// <summary>
    /// The reminder whose time came first, given a lease so that no other round takes it while this one sends. Locked with
    /// <c>skip locked</c>, so two rounds at once (a second app on the same database) take different reminders.
    /// </summary>
    private async Task<Claim?> ClaimAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var reminder = await db.Reminders
            .FromSql($"""
                SELECT * FROM reminders
                WHERE delivered_at IS NULL AND remind_at <= {now} AND (next_attempt_at IS NULL OR next_attempt_at <= {now})
                ORDER BY remind_at
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """)
            .SingleOrDefaultAsync(cancellationToken);
        if (reminder is null)
        {
            return null;
        }

        // Postgres keeps microseconds: the lease is compared again when the outcome is written, so it must survive the trip.
        var lease = ToMicroseconds(now + Lease);
        reminder.NextAttemptAt = lease;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new Claim(reminder.Id, reminder.PageId, reminder.UserId, reminder.RemindAt, reminder.Attempts, lease);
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
        var now = time.GetUtcNow();
        var page = await db.Pages.AsNoTracking()
            .Where(p => p.Id == claim.PageId)
            .Select(p => new PageFacts(p.Title, p.IsTodo, p.CompletedAt, p.DueAt))
            .SingleOrDefaultAsync(cancellationToken);
        var devices = await db.PushSubscriptions.AsNoTracking().Where(s => s.UserId == claim.UserId).ToListAsync(cancellationToken);

        var reason = WhyNot(claim, page, devices.Count, now);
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
            logger.LogDebug("Reminder {ReminderId} not sent: {Reason}", claim.Id, reason);
            await CloseAsync(db, claim, cancellationToken);
            return new ReminderRound(NotSent: 1, Sent: 0, ToTryAgain: 0, GivenUp: 0);
        }

        var anyTaken = false;
        var anyLater = false;
        foreach (var device in devices)
        {
            var message = JsonSerializer.SerializeToUtf8Bytes(new
            {
                type = "reminder",
                pageId = claim.PageId,
                title = Cut(page!.Title),
                dueAt = page.DueAt,
                locale = device.Locale,
            });
            switch (await sender.SendAsync(new PushTarget(device.Id, device.Endpoint, device.P256dh, device.Auth, device.Origin), message, cancellationToken))
            {
                case PushOutcome.Delivered:
                    anyTaken = true;
                    var deliveredAt = time.GetUtcNow();
                    await db.PushSubscriptions.Where(s => s.Id == device.Id)
                        .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastDeliveredAt, deliveredAt), cancellationToken);
                    break;
                case PushOutcome.Gone:
                    await db.PushSubscriptions.Where(s => s.Id == device.Id).ExecuteDeleteAsync(cancellationToken);
                    break;
                case PushOutcome.Retry:
                    anyLater = true;
                    break;
            }
        }

        // One device that took it is enough: trying again would show it twice there.
        if (anyTaken)
        {
            await CloseAsync(db, claim, cancellationToken);
            return new ReminderRound(Sent: 1, NotSent: 0, ToTryAgain: 0, GivenUp: 0);
        }

        return anyLater
            ? await FailedAsync(db, claim, cancellationToken)
            : await GiveUpAsync(db, claim, cancellationToken);
    }

    /// <summary>No device took it, for want of a connection or an answer: another try later, or given up after the last.</summary>
    private async Task<ReminderRound> FailedAsync(InkpactDbContext db, Claim claim, CancellationToken cancellationToken)
    {
        if (claim.Attempts >= RetryAfter.Count)
        {
            return await GiveUpAsync(db, claim, cancellationToken);
        }

        var next = time.GetUtcNow() + RetryAfter[claim.Attempts];
        await Claimed(db, claim).ExecuteUpdateAsync(set => set
            .SetProperty(r => r.Attempts, claim.Attempts + 1)
            .SetProperty(r => r.NextAttemptAt, next), cancellationToken);
        return new ReminderRound(ToTryAgain: 1, Sent: 0, NotSent: 0, GivenUp: 0);
    }

    private async Task<ReminderRound> GiveUpAsync(InkpactDbContext db, Claim claim, CancellationToken cancellationToken)
    {
        logger.LogDebug("Reminder {ReminderId} given up after {Attempts} tries", claim.Id, claim.Attempts + 1);
        await CloseAsync(db, claim, cancellationToken);
        return new ReminderRound(GivenUp: 1, Sent: 0, NotSent: 0, ToTryAgain: 0);
    }

    private async Task CloseAsync(InkpactDbContext db, Claim claim, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await Claimed(db, claim).ExecuteUpdateAsync(set => set
            .SetProperty(r => r.DeliveredAt, now)
            .SetProperty(r => r.NextAttemptAt, (DateTimeOffset?)null), cancellationToken);
    }

    /// <summary>
    /// The reminder as this round claimed it, and nothing else: once its person moved it, set it again or turned it off, it is
    /// no longer this round's to write, and nothing is written.
    /// </summary>
    private static IQueryable<Reminder> Claimed(InkpactDbContext db, Claim claim) =>
        db.Reminders.Where(r => r.Id == claim.Id && r.DeliveredAt == null && r.RemindAt == claim.RemindAt && r.NextAttemptAt == claim.Lease);

    /// <summary>Why this reminder goes without a message, from what is known without asking more; null: send it.</summary>
    private static string? WhyNot(Claim claim, PageFacts? page, int devices, DateTimeOffset now) => page switch
    {
        null => "no_page",
        { IsTodo: false } => "not_todo",
        { CompletedAt: not null } => "done",
        { DueAt: var due } when due != claim.RemindAt => "moved",
        _ when claim.RemindAt < now - MaxLate => "too_late",
        _ when devices == 0 => "no_device",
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

    private sealed record PageFacts(string Title, bool IsTodo, DateTimeOffset? CompletedAt, DateTimeOffset? DueAt);
}
