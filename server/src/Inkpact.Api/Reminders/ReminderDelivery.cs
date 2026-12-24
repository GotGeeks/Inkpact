using System.Text.Json;
using Inkpact.Api.Metrics;
using Inkpact.Api.Push;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Reminders;

/// <summary>Reminders as web push (run 2.6), to every device where their person turned reminders on.</summary>
public sealed class ReminderDelivery(IServiceScopeFactory scopes, PushSender sender, TimeProvider time, ServerMetrics metrics, ILogger<ReminderDelivery> logger)
    : ReminderRounds(scopes, time, metrics, logger)
{
    private readonly TimeProvider _time = time;

    protected override string Way => ReminderWays.Push;

    protected override StateColumns Columns { get; } = new(nameof(Reminder.DeliveredAt), nameof(Reminder.Attempts), nameof(Reminder.NextAttemptAt));

    protected override async Task<ReminderOutcome> SendAsync(InkpactDbContext db, Claim claim, PageFacts page, CancellationToken cancellationToken)
    {
        var devices = await db.PushSubscriptions.AsNoTracking().Where(s => s.UserId == claim.UserId).ToListAsync(cancellationToken);
        if (devices.Count == 0)
        {
            return ReminderOutcome.NotWanted;
        }

        var anyTaken = false;
        var anyLater = false;
        foreach (var device in devices)
        {
            var message = JsonSerializer.SerializeToUtf8Bytes(new
            {
                type = "reminder",
                pageId = claim.PageId,
                title = Cut(page.Title),
                dueAt = page.DueAt,
                locale = device.Locale,
            });
            switch (await sender.SendAsync(new PushTarget(device.Id, device.Endpoint, device.P256dh, device.Auth, device.Origin), message, cancellationToken))
            {
                case PushOutcome.Delivered:
                    anyTaken = true;
                    var deliveredAt = _time.GetUtcNow();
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
        return anyTaken ? ReminderOutcome.Sent : anyLater ? ReminderOutcome.Later : ReminderOutcome.Refused;
    }
}
