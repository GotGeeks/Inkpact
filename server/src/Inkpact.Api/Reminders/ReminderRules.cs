using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Reminders;

/// <summary>A page's to-do state as far as reminders care: whether it is a to-do, and its due date.</summary>
public readonly record struct TodoState(bool IsTodo, DateTimeOffset? Due);

/// <summary>
/// What becomes of a page's reminders when its to-do fields change (run 2.6, decision 1), the same for a person's change and
/// for the Joplin re-import. A reminder is at the to-do's due date, one per person; it goes off only for a time that was still
/// to come when it was set, so a due date set or moved into the past, or a bell turned on for an overdue to-do, is stored as
/// delivered and never goes off late. Web push and mail (run 2.10) each have their state, and the rules hold for both.
/// </summary>
public static class ReminderRules
{
    /// <summary>
    /// After a change from <paramref name="before"/> to <paramref name="after"/>, called in the change's transaction:
    /// <list type="bullet">
    /// <item>no longer a to-do, or no due date: the page's reminders go, delivered or not;</item>
    /// <item>a due date where there was none: <paramref name="actor"/>, who set it, is reminded (as Joplin's due date is its
    /// alarm), and nobody else;</item>
    /// <item>a due date moved: every reminder of the page moves with it, and goes off again when the new time is still to
    /// come, also one that went off already, so moving an overdue to-do to tomorrow reminds you tomorrow.</item>
    /// </list>
    /// </summary>
    public static async Task FollowTodoAsync(
        InkpactDbContext db, Guid pageId, TodoState before, TodoState after, Guid? actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!after.IsTodo || after.Due is not { } due)
        {
            if (before.IsTodo)
            {
                await db.Reminders.Where(r => r.PageId == pageId).ExecuteDeleteAsync(cancellationToken);
            }

            return;
        }

        if (before is { IsTodo: true, Due: { } old })
        {
            if (old == due)
            {
                return;
            }

            // Every reminder of the page, not only those at the old time: one that is not at the due date would keep its bell on
            // and never go off.
            var reminders = db.Reminders.Where(r => r.PageId == pageId);
            if (due > now)
            {
                await reminders.ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.RemindAt, due)
                    .SetProperty(r => r.DeliveredAt, (DateTimeOffset?)null)
                    .SetProperty(r => r.Attempts, 0)
                    .SetProperty(r => r.NextAttemptAt, (DateTimeOffset?)null)
                    .SetProperty(r => r.MailDeliveredAt, (DateTimeOffset?)null)
                    .SetProperty(r => r.MailAttempts, 0)
                    .SetProperty(r => r.MailNextAttemptAt, (DateTimeOffset?)null), cancellationToken);
            }
            else
            {
                await reminders.ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.RemindAt, due)
                    .SetProperty(r => r.DeliveredAt, r => r.DeliveredAt ?? now)
                    .SetProperty(r => r.NextAttemptAt, (DateTimeOffset?)null)
                    .SetProperty(r => r.MailDeliveredAt, r => r.MailDeliveredAt ?? now)
                    .SetProperty(r => r.MailNextAttemptAt, (DateTimeOffset?)null), cancellationToken);
            }

            return;
        }

        if (actor is { } userId)
        {
            await SetAsync(db, pageId, userId, due, now, cancellationToken);
        }
    }

    /// <summary>
    /// Turns a person's reminder of a to-do on at <paramref name="due"/>, its due date: a new one, or theirs again, set to go
    /// off when that time is still to come. Saves.
    /// </summary>
    public static async Task SetAsync(InkpactDbContext db, Guid pageId, Guid userId, DateTimeOffset due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var reminder = await db.Reminders.SingleOrDefaultAsync(r => r.PageId == pageId && r.UserId == userId, cancellationToken);
        if (reminder is null)
        {
            db.Reminders.Add(New(pageId, userId, due, now));
        }
        else
        {
            reminder.RemindAt = due;
            reminder.DeliveredAt = due > now ? null : reminder.DeliveredAt ?? now;
            reminder.Attempts = 0;
            reminder.NextAttemptAt = null;
            reminder.MailDeliveredAt = due > now ? null : reminder.MailDeliveredAt ?? now;
            reminder.MailAttempts = 0;
            reminder.MailNextAttemptAt = null;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>A reminder of a page that has none yet for this person (the import's new to-dos).</summary>
    public static Reminder New(Guid pageId, Guid userId, DateTimeOffset due, DateTimeOffset now) => new()
    {
        PageId = pageId,
        UserId = userId,
        RemindAt = due,
        DeliveredAt = due > now ? null : now,
        MailDeliveredAt = due > now ? null : now,
        CreatedAt = now,
    };
}
