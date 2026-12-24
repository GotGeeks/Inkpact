using System.Text.RegularExpressions;
using Inkpact.Api.Auth;
using Inkpact.Api.Mail;
using Inkpact.Api.Permissions;
using Inkpact.Api.Texts;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Account;

/// <param name="Available">Whether this server sends mail: without it there are no reminders by mail, and no other address.</param>
/// <param name="Reminders">Whether this person wants their reminders by mail.</param>
/// <param name="Language">The language those are in, once they were turned on.</param>
/// <param name="TimeZone">The zone of the times in them.</param>
public sealed record AccountMail(bool Available, bool Reminders, string? Language, string? TimeZone);

/// <param name="Language">The language of the browser.</param>
/// <param name="TimeZone">Its time zone, by the IANA name that <c>Intl</c> gives.</param>
public sealed record ReminderMailRequest(string? Language, string? TimeZone);

/// <summary>What a person gets by mail (run 2.10, decision 4): a switch for the account, where web push has one for each device.</summary>
public static partial class AccountMailEndpoints
{
    public static IEndpointRouteBuilder MapAccountMailEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/account/mail").RequireAuthorization(Policies.SignedIn);
        group.MapGet("", Get);
        group.MapPut("/reminders", TurnOn);
        group.MapDelete("/reminders", TurnOff);
        return app;
    }

    private static async Task<IResult> Get(HttpContext http, InkpactDbContext db, MailOptions options, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var mail = await db.Users.Where(u => u.Id == userId)
            .Select(u => new AccountMail(options.Enabled, u.ReminderMailSince != null, u.Locale, u.TimeZone))
            .SingleOrDefaultAsync(cancellationToken);
        return mail is null ? AccountEndpoints.NotSignedIn() : Results.Ok(mail);
    }

    /// <summary>
    /// On, in this language and zone. Also for someone who has it on already and changed their language or travels: that is all it changes
    /// then.
    /// </summary>
    private static async Task<IResult> TurnOn(
        ReminderMailRequest request, HttpContext http, InkpactDbContext db, MailOptions options, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "mail_off");
        }

        if (request.TimeZone is not { Length: <= 64 } zone || !ZonePattern().IsMatch(zone) || !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "time_zone_unknown", "timeZone");
        }

        var userId = http.UserId();
        var language = ServerTexts.LanguageOf(request.Language);
        DateTimeOffset? now = time.GetUtcNow();
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(set => set
            .SetProperty(u => u.ReminderMailSince, u => u.ReminderMailSince ?? now)
            .SetProperty(u => u.Locale, language)
            .SetProperty(u => u.TimeZone, zone), cancellationToken);
        return await Get(http, db, options, cancellationToken);
    }

    /// <summary>Off, and the language and zone go too: they are kept for these mails only, and nothing would keep them up to date.</summary>
    private static async Task<IResult> TurnOff(HttpContext http, InkpactDbContext db, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        await db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(u => u.ReminderMailSince, (DateTimeOffset?)null)
                .SetProperty(u => u.Locale, (string?)null)
                .SetProperty(u => u.TimeZone, (string?)null), cancellationToken);
        return Results.NoContent();
    }

    /// <summary>What an IANA name is made of. A system may know zones by other names too, and would look for this one among its files.</summary>
    [GeneratedRegex("^[A-Za-z0-9_+-]+(/[A-Za-z0-9_+-]+){0,2}\\z")]
    private static partial Regex ZonePattern();
}
