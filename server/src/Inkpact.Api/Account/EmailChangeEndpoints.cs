using Inkpact.Api.Auth;
using Inkpact.Api.Mail;
using Inkpact.Api.Permissions;
using Inkpact.Api.Texts;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inkpact.Api.Account;

/// <param name="NewEmail">The address to be.</param>
/// <param name="Password">The person's password.</param>
/// <param name="Language">The language of the browser, for the mail.</param>
public sealed record EmailChangeRequest(string? NewEmail, string? Password, string? Language);

/// <param name="Token">What came after the <c>#</c> in the link.</param>
/// <param name="Language">The language of the browser, for the mail to the old address.</param>
public sealed record EmailChangeConfirmation(string? Token, string? Language);

/// <summary>
/// Another address for one's account (run 2.10, decision 3): asked with the password, and made when the link that was mailed to the new
/// address is opened by someone signed in to this account. So an address with a typo gives nobody else anything. The address is the key
/// to a forgotten password, so whoever gives up a mailbox must be able to take it along.
/// </summary>
public static class EmailChangeEndpoints
{
    /// <summary>How long the link works.</summary>
    public static readonly TimeSpan Lifetime = PasswordResets.Lifetime;

    /// <summary>
    /// How many of these mails a person may have sent in a day, as each goes to an address of their choice. One that waits counts too,
    /// one that did not go out does not: they would have none left by the time mail works again.
    /// </summary>
    public const int MaxPerDay = 5;

    public static IEndpointRouteBuilder MapEmailChangeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/account/email").RequireAuthorization(Policies.SignedIn);
        // The same per-address limit as login: a stolen session must not be a faster way to guess the password.
        group.MapPost("/change", Ask).RequireRateLimiting(ThrottleOptions.RateLimitPolicy);
        group.MapPost("/confirm", Confirm).RequireRateLimiting(ThrottleOptions.ResetPolicy);
        return app;
    }

    private static async Task<IResult> Ask(
        EmailChangeRequest request,
        HttpContext http,
        InkpactDbContext db,
        IPasswordHasher hasher,
        LoginThrottling throttle,
        IAuditLog audit,
        MailOptions options,
        MailQueue queue,
        MailTexts texts,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return MailOff();
        }

        var userId = http.UserId();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return AccountEndpoints.NotSignedIn();
        }

        // What is wrong with the address itself first, as with a new password: it tells nothing and is no guess.
        if (AuthEndpoints.NormalizeEmail(request.NewEmail) is not { } normalized || !MailOptions.IsPlain(normalized))
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "email_invalid", "newEmail");
        }

        if (normalized == user.NormalizedEmail)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "email_unchanged", "newEmail");
        }

        if (await AccountEndpoints.RefuseWithoutPasswordAsync(
            http, user, request.Password, throttle, hasher, audit, AuditEventTypes.EmailChangeFailed, cancellationToken) is { } refused)
        {
            return refused;
        }

        if (PasswordPolicy.IsEmail(request.Password!, normalized))
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "password_same_as_email", "newEmail");
        }

        // After the password, so that a session alone does not say who has an account.
        if (await db.Users.AnyAsync(u => u.NormalizedEmail == normalized, cancellationToken))
        {
            return EmailTaken();
        }

        var newEmail = request.NewEmail!.Trim();
        var token = InviteEndpoints.NewToken(out var hash);
        var now = time.GetUtcNow();
        var dayAgo = now - TimeSpan.FromDays(1);
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // Locks the account, so that two requests at once are counted one after the other. Only over the password that was checked:
            // changing it ends these links, and must not be followed by a new one that the old password asked for.
            if (await db.Users
                .Where(u => u.Id == userId && u.PasswordHash == user.PasswordHash && u.BlockedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, u => u.PasswordHash), cancellationToken) == 0)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "current_password_invalid", "currentPassword");
            }

            await db.EmailChanges.Where(c => c.CreatedAt <= dayAgo).ExecuteDeleteAsync(cancellationToken);
            if (await db.EmailChanges.CountAsync(c => c.UserId == userId, cancellationToken) >= MaxPerDay)
            {
                return ApiResults.Error(StatusCodes.Status429TooManyRequests, "email_change_limit");
            }

            // Only the last address that was typed counts.
            await EndAllAsync(db, userId, now, cancellationToken);
            db.EmailChanges.Add(new EmailChange { TokenHash = hash, UserId = userId, NewEmail = newEmail, CreatedAt = now, ExpiresAt = now + Lifetime });
            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.EmailChangeAsked, userId, newEmail));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(CancellationToken.None);
        }

        var mail = texts.ConfirmEmail(ServerTexts.LanguageOf(request.Language), newEmail, token);
        var waits = queue.TryAdd(new MailJob(
            mail.Kind,
            (_, _) => Task.FromResult<OutgoingMail?>(mail),
            (services, stopping) =>
            {
                var then = time.GetUtcNow();
                return services.GetRequiredService<InkpactDbContext>().EmailChanges.AnyAsync(c => c.TokenHash == hash && c.ExpiresAt > then, stopping);
            },
            (services, sent) => sent ? Task.CompletedTask : ForgetAsync(services.GetRequiredService<InkpactDbContext>(), hash)));
        if (!waits)
        {
            await ForgetAsync(db, hash);
            return ApiResults.Error(StatusCodes.Status503ServiceUnavailable, "mail_busy");
        }

        return Results.NoContent();
    }

    /// <summary>A link that nobody got.</summary>
    private static Task<int> ForgetAsync(InkpactDbContext db, byte[] hash) => db.EmailChanges.Where(c => c.TokenHash == hash).ExecuteDeleteAsync();

    /// <summary>
    /// The link from the mail, opened by the person themselves. In one transaction the address is replaced, this link and every other
    /// one that was mailed ended, the ones for a forgotten password included, as they went to the old mailbox, and the event written.
    /// Then the old address hears of it. A link that is unknown, used, too old or of another account gets one and the same answer.
    /// </summary>
    private static async Task<IResult> Confirm(
        EmailChangeConfirmation request,
        HttpContext http,
        InkpactDbContext db,
        MailOptions options,
        MailQueue queue,
        MailTexts texts,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return MailOff();
        }

        var userId = http.UserId();
        var hash = InviteEndpoints.HashOf(request.Token);
        var asked = time.GetUtcNow();
        var change = hash is null
            ? null
            : await db.EmailChanges.AsNoTracking()
                .Where(c => c.TokenHash == hash && c.UserId == userId && c.ExpiresAt > asked)
                .Select(c => new { c.NewEmail, OldEmail = c.User!.Email, c.User.DisplayName, c.User.IsAdmin })
                .SingleOrDefaultAsync(cancellationToken);
        if (change is null)
        {
            return NotFound();
        }

        // As the entity keeps them: the one as typed, and the one that is unique.
        var next = new User { Email = change.NewEmail };
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // The account first and then the link, each in a statement of its own, as with a forgotten password: whoever waited for the
            // account sees here that the link was used or ended meanwhile.
            var changed = await db.Users
                .Where(u => u.Id == userId && u.BlockedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.Email, next.Email).SetProperty(u => u.NormalizedEmail, next.NormalizedEmail), cancellationToken);
            var now = time.GetUtcNow();
            if (changed == 0
                || await db.EmailChanges
                    .Where(c => c.TokenHash == hash && c.ExpiresAt > now)
                    .ExecuteUpdateAsync(set => set.SetProperty(c => c.ExpiresAt, now), cancellationToken) == 0)
            {
                return NotFound();
            }

            await PasswordResets.EndAllAsync(db, userId, now, cancellationToken);
            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.EmailChanged, userId, change.OldEmail));
            await db.SaveChangesAsync(cancellationToken);
            // From here on not given up when the caller goes away: the old address has to hear of it.
            await transaction.CommitAsync(CancellationToken.None);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // Someone else got an account with it since the mail was sent.
            return EmailTaken();
        }

        var mail = texts.EmailChanged(ServerTexts.LanguageOf(request.Language), change.DisplayName, change.OldEmail);
        queue.TryAdd(new MailJob(mail.Kind, (_, _) => Task.FromResult<OutgoingMail?>(mail)));
        return Results.Ok(new CurrentUser(userId, next.Email, change.DisplayName, change.IsAdmin));
    }

    /// <summary>Ends every link to a new address that still works for this account.</summary>
    internal static Task<int> EndAllAsync(InkpactDbContext db, Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.EmailChanges
            .Where(c => c.UserId == userId && c.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.ExpiresAt, now), cancellationToken);

    private static IResult MailOff() => ApiResults.Error(StatusCodes.Status409Conflict, "mail_off");

    private static IResult EmailTaken() => ApiResults.Error(StatusCodes.Status409Conflict, "email_taken", "newEmail");

    private static IResult NotFound() => ApiResults.Error(StatusCodes.Status404NotFound, "email_change_not_found");
}
