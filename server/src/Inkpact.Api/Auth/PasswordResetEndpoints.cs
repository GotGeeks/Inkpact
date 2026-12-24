using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Auth;

/// <param name="Email">The address of the account.</param>
/// <param name="Language">The language of the browser, for the mail.</param>
public sealed record PasswordResetRequest(string? Email, string? Language);

/// <param name="Token">What came after the <c>#</c> in the link.</param>
/// <param name="Password">The new password.</param>
/// <param name="Language">The language of the browser, for the mail that says the password was changed.</param>
public sealed record PasswordResetCompletion(string? Token, string? Password, string? Language);

/// <summary>A forgotten password (run 2.10, decision 2): asking for a link by mail, and choosing a new password with it.</summary>
public static class PasswordResetEndpoints
{
    /// <summary>More than an address, a link and the longest password need, however they are written.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    public static IEndpointRouteBuilder MapPasswordResetEndpoints(this IEndpointRouteBuilder app)
    {
        var small = new RequestSizeLimitAttribute(MaxBodyBytes);
        app.MapPost("/api/auth/password-reset", Ask).AllowAnonymous().RequireRateLimiting(ThrottleOptions.ResetPolicy).WithMetadata(small);
        app.MapPost("/api/auth/password-reset/complete", Complete).AllowAnonymous().RequireRateLimiting(ThrottleOptions.ResetPolicy).WithMetadata(small);
        return app;
    }

    /// <summary>
    /// The same answer whether or not the address has an account, may get a mail, or got one already: nothing is looked up here.
    /// </summary>
    private static IResult Ask(PasswordResetRequest request, HttpContext http, PasswordResets resets)
    {
        if (resets.Refuse() is { } refused)
        {
            return refused;
        }

        if (AuthEndpoints.NormalizeEmail(request.Email) is not { } email)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "email_invalid", "email");
        }

        resets.Ask(http, email, request.Language);
        return Results.NoContent();
    }

    /// <summary>
    /// The new password, by whoever has the link. In one transaction the hash is replaced, this link and every other one ended,
    /// every session of the person removed, the lockout cleared and the event written. It signs nobody in. A link that is
    /// unknown, used, too old or of a blocked account gets one and the same answer.
    /// </summary>
    private static async Task<IResult> Complete(
        PasswordResetCompletion request,
        HttpContext http,
        InkpactDbContext db,
        IPasswordHasher hasher,
        LoginThrottling throttle,
        SessionEvents sessionEvents,
        PasswordResets resets,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (resets.Refuse() is { } refused)
        {
            return refused;
        }

        var hash = InviteEndpoints.HashOf(request.Token);
        var asked = time.GetUtcNow();
        var user = hash is null
            ? null
            : await db.PasswordResets.AsNoTracking()
                .Where(r => r.TokenHash == hash && r.ExpiresAt > asked && r.User!.BlockedAt == null)
                .Select(r => new { r.User!.Id, r.User.Email, r.User.DisplayName })
                .SingleOrDefaultAsync(cancellationToken);
        if (user is null)
        {
            return NotFound();
        }

        // The link stays good after a password that is not: the person types another one.
        var password = request.Password ?? "";
        if (PasswordPolicy.Validate(password, user.Email) is { } policyError)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, policyError, "password");
        }

        // The slow part happens before the transaction opens.
        var newHash = hasher.Hash(password);
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // First, as every change of a password and every login does: the row is locked from here. A login with the old password
            // is either refused or has stored its session before the sessions are removed below.
            var changed = await db.Users
                .Where(u => u.Id == user.Id && u.BlockedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, newHash), cancellationToken);

            // Then the link, in a statement of its own: whoever waited for that lock sees here that the link was used meanwhile, or
            // ended by another change. The time is the one of now: hashing and waiting took some.
            var now = time.GetUtcNow();
            if (changed == 0
                || await db.PasswordResets
                    .Where(r => r.TokenHash == hash && r.ExpiresAt > now)
                    .ExecuteUpdateAsync(set => set.SetProperty(r => r.ExpiresAt, now), cancellationToken) == 0)
            {
                return NotFound();
            }

            await PasswordResets.EndAllAsync(db, user.Id, now, cancellationToken);
            await db.Sessions.Where(s => s.UserId == user.Id).ExecuteDeleteAsync(cancellationToken);
            await throttle.ResetAsync(LoginThrottling.KeyFor(user.Email), cancellationToken);
            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.PasswordResetCompleted, user.Id, email: null));
            await db.SaveChangesAsync(cancellationToken);
            // From here on not given up when the caller goes away: what is open has to close, and the person has to hear of it.
            await transaction.CommitAsync(CancellationToken.None);
        }

        sessionEvents.AllSessionsEnded(user.Id);
        resets.TellChanged(user.DisplayName, user.Email, request.Language);
        return Results.NoContent();
    }

    private static IResult NotFound() => ApiResults.Error(StatusCodes.Status404NotFound, "password_reset_not_found");
}
