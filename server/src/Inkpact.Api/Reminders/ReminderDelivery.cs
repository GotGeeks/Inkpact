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
/// late, or of someone with no device. Each reminder is claimed with a lease and sent outside any transaction, so a slow push
/// service holds no lock; a round that stops half way leaves the rest to the next round once the lease ends.
/// </summary>
public sealed class ReminderDelivery(IServiceScopeFactory scopes, PushSender sender, TimeProvider time, ILogger<ReminderDelivery> logger)
{
    public const int BatchSize = 100;

    /// <summary>The longest a reminder may be late: one later than that, after the server was down, is not sent at all.</summary>
    public static readonly TimeSpan MaxLate = TimeSpan.FromHours(24);

    /// <summary>How long a round has a claimed reminder to itself before another round may take it.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    /// <summary>When no push service took it for want of a connection or an answer: tried again after each of these, then given up.</summary>
    public static readonly IReadOnlyList<TimeSpan> RetryAfter = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    /// <summary>The longest title a notification carries; push messages are small, and a notification shows less.</summary>
    public const int MaxTitleLength = 200;

    /// <summary>Every reminder whose time has come, a batch at a time, until none is left.</summary>
    public async Task<ReminderRound> DeliverDueAsync(CancellationToken cancellationToken = default)
    {
        var total = new ReminderRound();
        int claimed;
        do
        {
            (var round, claimed) = await DeliverBatchAsync(cancellationToken);
            total += round;
        }
        while (claimed == BatchSize);

        if (total.Handled > 0)
        {
            logger.LogInformation(
                "Reminders: {Sent} sent, {NotSent} not sent, {ToTryAgain} to try again, {GivenUp} given up",
                total.Sent, total.NotSent, total.ToTryAgain, total.GivenUp);
        }

        return total;
    }

    private async Task<(ReminderRound Round, int Claimed)> DeliverBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        var reminders = await ClaimAsync(db, cancellationToken);
        if (reminders.Count == 0)
        {
            return (new ReminderRound(), 0);
        }

        var pageIds = reminders.Select(r => r.PageId).Distinct().ToList();
        var pages = await db.Pages.AsNoTracking()
            .Where(p => pageIds.Contains(p.Id))
            .Select(p => new PageFacts(p.Id, p.Title, p.IsTodo, p.CompletedAt, p.DueAt))
            .ToDictionaryAsync(p => p.Id, cancellationToken);
        var userIds = reminders.Select(r => r.UserId).Distinct().ToList();
        var subscriptions = (await db.PushSubscriptions.AsNoTracking().Where(s => userIds.Contains(s.UserId)).ToListAsync(cancellationToken))
            .ToLookup(s => s.UserId);
        var tree = scope.ServiceProvider.GetRequiredService<TreeService>();
        var permissions = scope.ServiceProvider.GetRequiredService<IPermissionService>();

        var round = new ReminderRound();
        foreach (var reminder in reminders)
        {
            var result = await DeliverAsync(db, tree, permissions, reminder, pages.GetValueOrDefault(reminder.PageId), subscriptions[reminder.UserId].ToList(), cancellationToken);
            round += result;
            await db.SaveChangesAsync(cancellationToken);
        }

        return (round, reminders.Count);
    }

    /// <summary>
    /// The reminders whose time has come, each given a lease so that no other round takes it while this one sends. Locked with
    /// <c>skip locked</c>, so two rounds at once (a second app on the same database) take different reminders.
    /// </summary>
    private async Task<List<Reminder>> ClaimAsync(InkpactDbContext db, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var reminders = await db.Reminders
            .FromSql($"""
                SELECT * FROM reminders
                WHERE delivered_at IS NULL AND remind_at <= {now} AND (next_attempt_at IS NULL OR next_attempt_at <= {now})
                ORDER BY remind_at
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
        foreach (var reminder in reminders)
        {
            reminder.NextAttemptAt = now + Lease;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return reminders;
    }

    private async Task<ReminderRound> DeliverAsync(
        InkpactDbContext db,
        TreeService tree,
        IPermissionService permissions,
        Reminder reminder,
        PageFacts? page,
        List<PushSubscription> devices,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var reason = WhyNot(reminder, page, devices, now);
        if (reason is null && !await tree.IsLiveAsync(reminder.PageId, cancellationToken))
        {
            reason = "in_trash";
        }

        if (reason is null && await permissions.GetPageRoleAsync(reminder.UserId, reminder.PageId, cancellationToken) < WorkspaceRole.Viewer)
        {
            reason = "no_access";
        }

        if (reason is not null)
        {
            logger.LogDebug("Reminder {ReminderId} not sent: {Reason}", reminder.Id, reason);
            Close(reminder, now);
            return new ReminderRound(NotSent: 1, Sent: 0, ToTryAgain: 0, GivenUp: 0);
        }

        var anyTaken = false;
        var anyLater = false;
        foreach (var device in devices)
        {
            var message = JsonSerializer.SerializeToUtf8Bytes(new
            {
                type = "reminder",
                pageId = reminder.PageId,
                title = Cut(page!.Title),
                dueAt = page.DueAt,
                locale = device.Locale,
            });
            var outcome = await sender.SendAsync(new PushTarget(device.Id, device.Endpoint, device.P256dh, device.Auth, device.Origin), message, cancellationToken);
            switch (outcome)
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
            Close(reminder, time.GetUtcNow());
            return new ReminderRound(Sent: 1, NotSent: 0, ToTryAgain: 0, GivenUp: 0);
        }

        if (anyLater && reminder.Attempts < RetryAfter.Count)
        {
            reminder.NextAttemptAt = time.GetUtcNow() + RetryAfter[reminder.Attempts];
            reminder.Attempts++;
            return new ReminderRound(ToTryAgain: 1, Sent: 0, NotSent: 0, GivenUp: 0);
        }

        logger.LogDebug("Reminder {ReminderId} given up after {Attempts} tries", reminder.Id, reminder.Attempts + 1);
        Close(reminder, time.GetUtcNow());
        return new ReminderRound(GivenUp: 1, Sent: 0, NotSent: 0, ToTryAgain: 0);
    }

    /// <summary>Why this reminder goes without a message, from what is known without asking the database; null: send it.</summary>
    private static string? WhyNot(Reminder reminder, PageFacts? page, List<PushSubscription> devices, DateTimeOffset now) => page switch
    {
        null => "no_page",
        { IsTodo: false } => "not_todo",
        { CompletedAt: not null } => "done",
        { DueAt: var due } when due != reminder.RemindAt => "moved",
        _ when reminder.RemindAt < now - MaxLate => "too_late",
        _ when devices.Count == 0 => "no_device",
        _ => null,
    };

    private static void Close(Reminder reminder, DateTimeOffset now)
    {
        reminder.DeliveredAt = now;
        reminder.NextAttemptAt = null;
    }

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

    private sealed record PageFacts(Guid Id, string Title, bool IsTodo, DateTimeOffset? CompletedAt, DateTimeOffset? DueAt);
}
