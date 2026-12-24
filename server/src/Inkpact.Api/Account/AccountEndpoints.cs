using Inkpact.Api.Attachments;
using Inkpact.Api.Auth;
using Inkpact.Api.Export;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Account;

public sealed record AccountUpdate(string? DisplayName);

/// <summary>
/// One signed-in browser as its owner sees it (run B.9). <paramref name="Id"/> is the session's handle, never its key:
/// see <see cref="PostgresTicketStore.HandleOf"/>.
/// </summary>
public sealed record SessionSummary(string Id, DateTimeOffset SignedInAt, DateTimeOffset LastSeenAt, string? UserAgent, bool Current);

/// <summary>The sessions shown, and how many more there are beyond them.</summary>
public sealed record SessionList(IReadOnlyList<SessionSummary> Sessions, int More);

public sealed record SessionsEnded(int Ended);

/// <summary>The person's password, to delete their account (run 2.9c).</summary>
public sealed record AccountDelete(string? Password);

/// <summary>The bytes of the files in the workspaces someone owns, whoever added them, and how many it may be (run 2.9c); null for no limit.</summary>
public sealed record AccountStorage(long Files, long? Limit);

/// <param name="CurrentPassword">The password as it is.</param>
/// <param name="NewPassword">The one to be.</param>
/// <param name="Language">The language of the browser, for the mail that says it was changed (run 2.10).</param>
public sealed record PasswordChange(string? CurrentPassword, string? NewPassword, string? Language = null);

/// <summary>
/// A person's own account (run B.9): their display name, the browsers they are signed in on, their password, and deleting it. Only ever
/// the signed-in person's: no endpoint here takes a user id.
/// </summary>
public static class AccountEndpoints
{
    /// <summary>How many sessions the list shows; the rest are counted in <see cref="SessionList.More"/>.</summary>
    public const int MaxListed = 100;

    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/account").RequireAuthorization(Policies.SignedIn);
        group.MapPatch("", Update);
        group.MapGet("/sessions", ListSessions);
        group.MapDelete("/sessions/{id}", EndSession);
        group.MapPost("/sessions/sign-out-others", EndOtherSessions);
        // The same per-address limit as login and setup: a stolen session must not be a faster way to guess the password.
        group.MapPost("/password", ChangePassword).RequireRateLimiting(ThrottleOptions.RateLimitPolicy);
        group.MapGet("/storage", Storage);
        group.MapGet("/deletion", PreviewDeletion);
        group.MapPost("/delete", Delete).RequireRateLimiting(ThrottleOptions.RateLimitPolicy);
        return app;
    }

    private static async Task<IResult> Update(AccountUpdate request, HttpContext http, InkpactDbContext db, CancellationToken cancellationToken)
    {
        if (AuthEndpoints.CleanName(request.DisplayName) is not { } displayName)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "display_name_invalid", "displayName");
        }

        var userId = http.UserId();
        // Removed while the request was on its way (an administrator, from phase 2): signed out, not a server error.
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return NotSignedIn();
        }

        user.DisplayName = displayName;
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new CurrentUser(user.Id, user.Email, user.DisplayName, user.IsAdmin));
    }

    private static async Task<IResult> ListSessions(HttpContext http, PostgresTicketStore store, CancellationToken cancellationToken)
    {
        var current = await http.SessionIdAsync();
        if (current is null)
        {
            return NotSignedIn();
        }

        var (sessions, total) = await store.ListForUserAsync(http.UserId(), current, MaxListed, cancellationToken);
        var summaries = sessions
            .Select(s => new SessionSummary(PostgresTicketStore.HandleOf(s.Id), s.CreatedAt, s.LastSeenAt, s.UserAgent, s.Id == current))
            .ToList();
        return Results.Ok(new SessionList(summaries, Math.Max(0, total - summaries.Count)));
    }

    /// <summary>
    /// Signs one of the person's other devices out; its sync sockets close at once. The current device is refused: the
    /// client signs it out through the menu, which also clears what it kept for offline use.
    /// </summary>
    private static async Task<IResult> EndSession(
        string id, HttpContext http, PostgresTicketStore store, IAuditLog audit, CancellationToken cancellationToken)
    {
        var current = await http.SessionIdAsync();
        if (current is null)
        {
            return NotSignedIn();
        }

        var userId = http.UserId();
        var session = await store.FindForUserAsync(userId, id, current, MaxListed, cancellationToken);
        if (session is null)
        {
            return ApiResults.Error(StatusCodes.Status404NotFound, "session_not_found");
        }

        if (session == current)
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "session_is_current");
        }

        await audit.WriteAsync(http, AuditEventTypes.SessionRevoked, userId, cancellationToken: cancellationToken);
        await store.RemoveByIdAsync(session);
        return Results.NoContent();
    }

    private static async Task<IResult> EndOtherSessions(
        HttpContext http, PostgresTicketStore store, IAuditLog audit, CancellationToken cancellationToken)
    {
        var current = await http.SessionIdAsync();
        if (current is null)
        {
            return NotSignedIn();
        }

        var userId = http.UserId();
        await audit.WriteAsync(http, AuditEventTypes.SessionsRevoked, userId, cancellationToken: cancellationToken);
        var ended = await store.RemoveAllForUserExceptAsync(userId, current, cancellationToken);
        return Results.Ok(new SessionsEnded(ended));
    }

    /// <summary>
    /// A new password, with the current one asked (run B.9, decision 4). Guarded as a login is
    /// (<see cref="AuthEndpoints.CheckPasswordAsync"/>): a wrong current password counts toward the lockout of the person's
    /// email, and while it is locked nothing is checked. In one transaction the hash is replaced, every other session of the
    /// person removed, the links for a forgotten password ended, the lockout cleared and the event written; then the other devices'
    /// sync sockets close, and a mail says that it happened. This device stays signed in: its ticket holds only the user id.
    /// </summary>
    private static async Task<IResult> ChangePassword(
        PasswordChange request,
        HttpContext http,
        InkpactDbContext db,
        IPasswordHasher hasher,
        LoginThrottling throttle,
        SessionEvents sessionEvents,
        IAuditLog audit,
        PasswordResets resets,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var current = await http.SessionIdAsync();
        if (current is null)
        {
            return NotSignedIn();
        }

        var userId = http.UserId();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return NotSignedIn();
        }

        var currentPassword = request.CurrentPassword ?? "";
        var newPassword = request.NewPassword ?? "";

        // The new password's rules first: they tell nothing about the current one and need no hash, so a new password that
        // is too short is not counted as a guess.
        if (PasswordPolicy.Validate(newPassword, user.Email) is { } policyError)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, policyError, "newPassword");
        }

        // The login's guard and counter for this address, so a lock here is a lock there, and the other way round.
        var throttleKey = LoginThrottling.KeyFor(user.Email);
        if (await RefusePasswordAsync(http, user, currentPassword, throttle, hasher, audit, AuditEventTypes.PasswordChangeFailed, cancellationToken) is { } refused)
        {
            return refused;
        }

        if (string.Equals(newPassword, currentPassword, StringComparison.Ordinal))
        {
            // A change that changes nothing would only sign the other devices out.
            return ApiResults.Error(StatusCodes.Status400BadRequest, "password_unchanged", "newPassword");
        }

        // The slow part happens before the transaction opens.
        var oldHash = user.PasswordHash!;
        var newHash = hasher.Hash(newPassword);

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // First, and only over the hash that was checked: the row is locked from here, so a login that checked the old
            // password either finds it changed or has stored its session before the sessions are removed below. Of two
            // changes at once, the second finds a different hash and changes nothing.
            var expected = oldHash;
            while (await db.Users
                .Where(u => u.Id == userId && u.PasswordHash == expected)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, newHash), cancellationToken) == 0)
            {
                // A different hash. A login may have only upgraded it (same password, new parameters): then the password
                // typed is still the current one, and the change is tried once more over that hash. Otherwise it was
                // changed meanwhile, and the password typed is no longer the current one.
                var stored = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.PasswordHash).SingleOrDefaultAsync(cancellationToken);
                if (expected != oldHash || stored is null || !hasher.Verify(stored, currentPassword))
                {
                    return CurrentPasswordInvalid();
                }

                expected = stored;
            }

            // This device was already signed out (from another one): change nothing, or the person would be left with no
            // session anywhere. Two devices that sign each other out at the very same moment both end, as with "sign out
            // all other devices"; the person signs in again.
            if (!await db.Sessions.AnyAsync(s => s.Id == current && s.UserId == userId, cancellationToken))
            {
                return NotSignedIn();
            }

            // Every other session, expired ones too: none of them may outlive the password it was signed in with. The
            // lockout's reset and the event share this transaction (the services use the request's own context).
            await db.Sessions.Where(s => s.UserId == userId && s.Id != current).ExecuteDeleteAsync(cancellationToken);
            await PasswordResets.EndAllAsync(db, userId, time.GetUtcNow(), cancellationToken);
            await throttle.ResetAsync(throttleKey, cancellationToken);
            await audit.WriteAsync(http, AuditEventTypes.PasswordChanged, userId, cancellationToken: cancellationToken);
            // From here on not given up when the caller goes away: what is open has to close, and the person has to hear of it.
            await transaction.CommitAsync(CancellationToken.None);
        }

        sessionEvents.AllSessionsEndedExcept(userId, current);
        resets.TellChanged(user.DisplayName, user.Email, request.Language);
        return Results.NoContent();
    }

    private static async Task<IResult> Storage(HttpContext http, InkpactDbContext db, FileQuota quota, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var own = await db.Users.Where(u => u.Id == userId).Select(u => u.QuotaBytes).SingleOrDefaultAsync(cancellationToken);
        return Results.Ok(new AccountStorage(await FileQuota.UsedAsync(db, userId, cancellationToken), quota.LimitOf(own)));
    }

    /// <summary>What goes with the account and what stays, for the question before it is deleted (run 2.9c).</summary>
    private static async Task<IResult> PreviewDeletion(HttpContext http, InkpactDbContext db, TimeProvider time, CancellationToken cancellationToken) =>
        Results.Ok(await DeletionPreview.OfAsync(db, http.UserId(), time.GetUtcNow(), cancellationToken));

    /// <summary>
    /// Deletes the person's own account for good (run 2.9c), with their password, which is guarded as when changing it: a session that
    /// was taken from them is not enough. Someone without a password asks the administrator, whose own account cannot go. Not
    /// cancelled when the browser goes away: it is one transaction.
    /// </summary>
    private static async Task<IResult> Delete(
        AccountDelete request, HttpContext http, InkpactDbContext db, AccountDeletion deletion, IPasswordHasher hasher, LoginThrottling throttle,
        ExportSlots exports, IAuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return NotSignedIn();
        }

        if (user.IsAdmin)
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "account_is_admin");
        }

        var password = request.Password ?? "";
        if (await RefusePasswordAsync(http, user, password, throttle, hasher, audit, AuditEventTypes.AccountDeleteFailed, cancellationToken) is { } refused)
        {
            return refused;
        }

        if (exports.IsExporting(userId))
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, ExportEndpoints.InProgress);
        }

        var error = await deletion.DeleteAsync(
            userId,
            // Changed at this very moment, on another device: then the password that was typed is no longer theirs. A login may only
            // have hashed the same one again.
            now => now.PasswordHash == user.PasswordHash || (now.PasswordHash is { } hash && hasher.Verify(hash, password))
                ? null
                : new TreeError(StatusCodes.Status400BadRequest, "current_password_invalid", "password"),
            (type, person, email, workspaceId) => AuditLog.Create(http, time, type, person, email, workspaceId),
            CancellationToken.None);
        if (error is { Status: StatusCodes.Status404NotFound })
        {
            return NotSignedIn();
        }

        if (error is not null)
        {
            return ApiResults.Error(error.Status, error.Code, error.Field);
        }

        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.NoContent();
    }

    /// <summary>
    /// The current password, asked again before something that changes how a person gets in: guarded as a login is, with the
    /// login's counter for their address. Null when it is right; otherwise the answer to give. An account that was made with a
    /// login at the identity provider (run 2.8) has none: that is no wrong guess, and gets an answer of its own.
    /// </summary>
    private static async Task<IResult?> RefusePasswordAsync(
        HttpContext http, User user, string password, LoginThrottling throttle, IPasswordHasher hasher, IAuditLog audit,
        string failedEvent, CancellationToken cancellationToken)
    {
        if (user.PasswordHash is null)
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "password_not_set");
        }

        var check = await AuthEndpoints.CheckPasswordAsync(throttle, hasher, LoginThrottling.KeyFor(user.Email), user.PasswordHash, password, cancellationToken);
        if (check.Outcome == AuthEndpoints.PasswordCheckOutcome.Locked)
        {
            await audit.WriteAsync(http, AuditEventTypes.LoginLocked, user.Id, cancellationToken: cancellationToken);
            http.Response.Headers.RetryAfter = AuthEndpoints.RetryAfterSeconds(check.LockedFor);
            return ApiResults.Error(StatusCodes.Status429TooManyRequests, "login_locked");
        }

        if (check.Outcome == AuthEndpoints.PasswordCheckOutcome.Wrong)
        {
            await audit.WriteAsync(http, failedEvent, user.Id, cancellationToken: cancellationToken);
            // 400, not 401: a 401 means "not signed in", and this person still is.
            return CurrentPasswordInvalid();
        }

        return null;
    }

    /// <summary>As above, for a request that needs nothing but the password (run 2.8): a right one starts the count again.</summary>
    internal static async Task<IResult?> RefuseWithoutPasswordAsync(
        HttpContext http, User user, string? password, LoginThrottling throttle, IPasswordHasher hasher, IAuditLog audit,
        string failedEvent, CancellationToken cancellationToken)
    {
        if (await RefusePasswordAsync(http, user, password ?? "", throttle, hasher, audit, failedEvent, cancellationToken) is { } refused)
        {
            return refused;
        }

        await throttle.ResetAsync(LoginThrottling.KeyFor(user.Email), cancellationToken);
        return null;
    }

    private static IResult CurrentPasswordInvalid() =>
        ApiResults.Error(StatusCodes.Status400BadRequest, "current_password_invalid", "currentPassword");

    /// <summary>The answer the cookie handler gives a request without a session, so the client says the same.</summary>
    internal static IResult NotSignedIn() => ApiResults.Error(StatusCodes.Status401Unauthorized, "not_authenticated");
}
