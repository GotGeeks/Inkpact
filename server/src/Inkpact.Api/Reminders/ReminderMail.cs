using Inkpact.Api.Mail;
using Inkpact.Api.Metrics;
using Inkpact.Api.Texts;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Reminders;

/// <summary>
/// Reminders by mail (run 2.10, decision 4), for whoever turned that on for their account. Not through <see cref="MailQueue"/>: that is
/// in memory, and a reminder has its state in the database, so a restart loses none.
/// </summary>
public sealed class ReminderMail(
    IServiceScopeFactory scopes, MailOptions options, MailSender sender, MailTexts texts, MailHealth health, TimeProvider time, ServerMetrics metrics,
    ILogger<ReminderMail> logger)
    : ReminderRounds(scopes, time, metrics, logger)
{
    public override bool Enabled => options is { Enabled: true, DeliveryEnabled: true };

    protected override string Way => ReminderWays.Mail;

    protected override StateColumns Columns { get; } = new(nameof(Reminder.MailDeliveredAt), nameof(Reminder.MailAttempts), nameof(Reminder.MailNextAttemptAt));

    /// <summary>
    /// Only of people who want them, and only what came due after they said so: the others are left as they are. So nobody gets an old
    /// one by turning this on, or because the server got its settings for mail.
    /// </summary>
    protected override IQueryable<Reminder> Wanted(InkpactDbContext db, DateTimeOffset now)
    {
        var oldest = now - MaxLate;
        return db.Reminders.Where(r => r.RemindAt >= oldest
            && db.Users.Any(u => u.Id == r.UserId && u.ReminderMailSince <= r.RemindAt && u.BlockedAt == null));
    }

    protected override async Task<ReminderOutcome> SendAsync(InkpactDbContext db, Claim claim, PageFacts page, CancellationToken cancellationToken)
    {
        var person = await db.Users.AsNoTracking()
            .Where(u => u.Id == claim.UserId)
            .Select(u => new { u.Email, u.DisplayName, u.Locale, u.TimeZone })
            .SingleOrDefaultAsync(cancellationToken);
        if (person is null)
        {
            return ReminderOutcome.NotWanted;
        }

        var mail = texts.Reminder(
            ServerTexts.LanguageOf(person.Locale), person.DisplayName, person.Email, Cut(page.Title), claim.PageId, claim.RemindAt, ZoneOf(person.TimeZone));
        var result = await sender.SendAsync(mail, cancellationToken);
        if (!result.Later || claim.LastTry)
        {
            health.Note(result, mail.To);
        }

        return result.Sent ? ReminderOutcome.Sent : result.Later ? ReminderOutcome.Later : ReminderOutcome.Refused;
    }

    /// <summary>The zone by its name, or UTC when this system does not know it (any more): the mail names the one it uses.</summary>
    internal static TimeZoneInfo ZoneOf(string? id) =>
        id is not null && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Utc;
}
