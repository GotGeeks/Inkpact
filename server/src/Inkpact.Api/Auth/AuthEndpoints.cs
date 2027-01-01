using Inkpact.Api.Account;
using System.Data;
using System.Globalization;
using System.Net.Mail;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Inkpact.Api.Auth.Oidc;
using Inkpact.Api.Demo;
using Inkpact.Api.Import;
using Inkpact.Api.Permissions;
using Inkpact.Api.Security;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Inkpact.Api.Auth;

public sealed record SetupRequest(string? SetupCode, string? Email, string? DisplayName, string? Password, string? WorkspaceName);

public sealed record LoginRequest(string? Email, string? Password);

public sealed record CurrentUser(Guid Id, string Email, string DisplayName, bool IsAdmin);

/// <summary>The identity provider people may sign in through (run 2.8), by the name its button gets; null for the client's own words.</summary>
public sealed record OidcProvider(string? Name);

/// <summary>
/// Who is signed in, whether the installation still needs its first account, the token for the next state-changing call, the
/// identity provider when there is one, whether a password signs anyone in, whether a forgotten one can be replaced by mail, and
/// on a demo with which accounts to get in.
/// </summary>
public sealed record AuthState(
    bool SetupRequired, CurrentUser? User, string? CsrfToken, OidcProvider? Oidc = null, bool PasswordLogin = true, bool PasswordReset = false,
    DemoState? Demo = null);

public static class AuthEndpoints
{
    /// <summary>The longest display name or workspace name, after trimming (setup, and run B.9's account settings).</summary>
    internal const int MaxNameLength = 200;
    private const int MaxEmailLength = 320;

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth");

        group.MapGet("/state", GetState).AllowAnonymous();
        group.MapPost("/setup", Setup).AllowAnonymous().RequireRateLimiting(ThrottleOptions.RateLimitPolicy);
        group.MapPost("/login", Login).AllowAnonymous().RequireRateLimiting(ThrottleOptions.RateLimitPolicy);
        group.MapPost("/logout", Logout).RequireAuthorization(Policies.SignedIn);
        group.MapPost("/logout-everywhere", LogoutEverywhere).RequireAuthorization(Policies.SignedIn);

        return app;
    }

    private static async Task<IResult> GetState(
        HttpContext http, InkpactDbContext db, IAntiforgery antiforgery, OidcOptions oidc, PasswordLogin passwordLogin, PasswordResets resets,
        DemoMode demo, CancellationToken cancellationToken)
    {
        var user = await LoadUser(http, db, cancellationToken);
        // Nobody sets a demo up by hand: what fills it makes the first account too.
        var setupRequired = user is null && !demo.Enabled && !await db.Users.AnyAsync(cancellationToken);
        // The token is made for whoever is signed in right now, so it is asked for again after every login and logout.
        var tokens = antiforgery.GetAndStoreTokens(http);
        return Results.Ok(new AuthState(
            setupRequired, user, tokens.RequestToken, oidc.Enabled ? new OidcProvider(oidc.Name) : null, passwordLogin.Enabled, resets.Available,
            await demo.GetStateAsync(db, cancellationToken)));
    }

    private static async Task<IResult> Setup(
        SetupRequest request,
        HttpContext http,
        InkpactDbContext db,
        IPasswordHasher hasher,
        SetupCode setupCode,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (await db.Users.AnyAsync(cancellationToken))
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "setup_not_available");
        }

        if (!setupCode.Matches(request.SetupCode))
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "setup_code_invalid", "setupCode");
        }

        var email = NormalizeEmail(request.Email);
        var displayName = CleanName(request.DisplayName);
        var workspaceName = CleanName(request.WorkspaceName);
        var password = request.Password ?? "";

        if (email is null)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "email_invalid", "email");
        }

        if (displayName is null)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "display_name_invalid", "displayName");
        }

        if (workspaceName is null)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "workspace_name_invalid", "workspaceName");
        }

        if (PasswordPolicy.Validate(password, email) is { } passwordError)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, passwordError, "password");
        }

        // The slow part happens before the transaction opens.
        var hash = hasher.Hash(password);
        var now = time.GetUtcNow();
        var user = new User { Email = email, DisplayName = displayName, PasswordHash = hash, IsAdmin = true, CreatedAt = now };
        var workspace = new Workspace { Name = workspaceName, OwnerId = user.Id, CreatedAt = now };

        try
        {
            // Serializable: two requests that both saw an empty table cannot both commit.
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            if (await db.Users.AnyAsync(cancellationToken))
            {
                return ApiResults.Error(StatusCodes.Status409Conflict, "setup_not_available");
            }

            db.Users.Add(user);
            db.Workspaces.Add(workspace);
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = workspace.Id, UserId = user.Id, Role = WorkspaceRole.Owner, CreatedAt = now });
            // In the same transaction: an account without its audit row, or the other way round, cannot exist.
            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.SetupCompleted, user.Id, email));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception exception) when (IsSerializationOrUniqueViolation(exception))
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "setup_not_available");
        }

        await SignIn(http, user);
        return Results.NoContent();
    }

    private static async Task<IResult> Login(
        LoginRequest request,
        HttpContext http,
        InkpactDbContext db,
        IPasswordHasher hasher,
        LoginThrottling throttle,
        IAuditLog audit,
        PasswordLogin passwordLogin,
        CancellationToken cancellationToken)
    {
        if (!passwordLogin.Enabled)
        {
            // Before anything is looked at: the answer says nothing about the address or the password.
            return PasswordLogin.Off();
        }

        var email = NormalizeEmail(request.Email);
        var password = request.Password ?? "";
        // Keyed by what was typed, so garbage cannot be used to avoid the count. An address that has no account counts too.
        var key = LoginThrottling.KeyFor(request.Email);
        var user = email is null
            ? null
            : await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.NormalizedEmail == email, cancellationToken);

        var check = await CheckPasswordAsync(throttle, hasher, key, user?.PasswordHash, password, cancellationToken);
        if (check.Outcome == PasswordCheckOutcome.Locked)
        {
            await audit.WriteAsync(http, AuditEventTypes.LoginLocked, email: Typed(request.Email), cancellationToken: cancellationToken);
            http.Response.Headers.RetryAfter = RetryAfterSeconds(check.LockedFor);
            return ApiResults.Error(StatusCodes.Status429TooManyRequests, "login_locked");
        }

        if (check.Outcome == PasswordCheckOutcome.Wrong)
        {
            await WriteRefusedAsync(http, db, audit, AuditEventTypes.LoginFailed, user?.Id, Typed(request.Email), cancellationToken);
            return ApiResults.Error(StatusCodes.Status401Unauthorized, "invalid_credentials");
        }

        var verifiedHash = user!.PasswordHash!;
        var rehash = hasher.NeedsRehash(verifiedHash) ? hasher.Hash(password) : verifiedHash;

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // Only over the hash that was checked, and the row stays locked until the session is stored: a password changed
            // meanwhile (run B.9) is not overwritten by the upgrade, and either refuses this login or, waiting for this
            // commit, removes the session it made. The same goes for blocking the account (run 2.9).
            var unchanged = await db.Users
                .Where(u => u.Id == user.Id && u.PasswordHash == verifiedHash && u.BlockedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, rehash), cancellationToken);
            if (unchanged == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                if (await db.Users.AnyAsync(u => u.Id == user.Id && u.PasswordHash == verifiedHash && u.BlockedAt != null, cancellationToken))
                {
                    // Only to someone who has the password: for anyone else a blocked account looks like every other.
                    await WriteRefusedAsync(http, db, audit, AuditEventTypes.LoginBlocked, user.Id, email: null, cancellationToken);
                    return ApiResults.Error(StatusCodes.Status403Forbidden, "account_blocked");
                }

                await WriteRefusedAsync(http, db, audit, AuditEventTypes.LoginFailed, user.Id, Typed(request.Email), cancellationToken);
                return ApiResults.Error(StatusCodes.Status401Unauthorized, "invalid_credentials");
            }

            await throttle.ResetAsync(key, cancellationToken);
            await audit.WriteAsync(http, AuditEventTypes.LoginSucceeded, user.Id, cancellationToken: cancellationToken);
            await SignInAndCommitAsync(http, user, transaction);
        }

        return Results.NoContent();
    }

    /// <summary>
    /// A login that was refused. The account was read before its password was checked, which is slow, and may be gone by now (run
    /// 2.9c): the row then names nobody. The same is done for an address without an account, so that it takes as long.
    /// </summary>
    private static async Task WriteRefusedAsync(
        HttpContext http, InkpactDbContext db, IAuditLog audit, string type, Guid? userId, string? email, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var existing = await AccountDeletion.HoldAsync(db, [userId ?? Guid.Empty], cancellationToken);
        await audit.WriteAsync(http, type, existing.Count == 1 ? userId : null, email, cancellationToken: cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// The end of every login: the session, and the commit of the transaction that holds the user's row and the audit row. The
    /// session is stored on the store's own connection, at once. From here the commit is not given up when the caller goes
    /// away; and if it fails, the session goes too, so no session lives without its audit row.
    /// </summary>
    internal static async Task SignInAndCommitAsync(HttpContext http, User user, IDbContextTransaction transaction)
    {
        await SignIn(http, user);
        try
        {
            await transaction.CommitAsync(CancellationToken.None);
        }
        catch
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            throw;
        }
    }

    /// <summary>What <see cref="CheckPasswordAsync"/> found.</summary>
    internal enum PasswordCheckOutcome
    {
        Right,
        Wrong,
        Locked,
    }

    internal readonly record struct PasswordCheck(PasswordCheckOutcome Outcome, TimeSpan LockedFor = default);

    /// <summary>
    /// The guard on every place a password is typed: login, and a person changing theirs (run B.9). While the address is
    /// locked nothing is checked, not even the right password; a wrong one counts toward the lock. The hash is worked out
    /// every time, also while locked and for an account without a password, so the time an answer takes says nothing.
    /// </summary>
    internal static async Task<PasswordCheck> CheckPasswordAsync(
        LoginThrottling throttle, IPasswordHasher hasher, string throttleKey, string? hash, string password, CancellationToken cancellationToken)
    {
        if (await throttle.GetLockRemainingAsync(throttleKey, cancellationToken) is { } lockedFor)
        {
            hasher.VerifyDummy(password);
            return new PasswordCheck(PasswordCheckOutcome.Locked, lockedFor);
        }

        if (hash is null)
        {
            hasher.VerifyDummy(password);
        }
        else if (hasher.Verify(hash, password))
        {
            return new PasswordCheck(PasswordCheckOutcome.Right);
        }

        await throttle.RecordFailureAsync(throttleKey, cancellationToken);
        return new PasswordCheck(PasswordCheckOutcome.Wrong);
    }

    private static async Task<IResult> Logout(HttpContext http, IAuditLog audit, CancellationToken cancellationToken)
    {
        await audit.WriteAsync(http, AuditEventTypes.Logout, http.UserId(), cancellationToken: cancellationToken);
        // The cookie handler removes this session's row from the store.
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.NoContent();
    }

    private static async Task<IResult> LogoutEverywhere(HttpContext http, PostgresTicketStore store, IAuditLog audit, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        await audit.WriteAsync(http, AuditEventTypes.LogoutEverywhere, userId, cancellationToken: cancellationToken);
        await store.RemoveAllForUserAsync(userId);
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.NoContent();
    }

    internal static async Task SignIn(HttpContext http, User user)
    {
        // A browser that is signed in as someone else gets a new session, not the old one with another person in it: the cookie
        // handler would keep that session's row, which is the previous person's in their device list and when they sign out
        // everywhere. The same person again (a second tab at the login page) keeps the session, and the other tabs theirs.
        var previous = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (previous.Principal is { } someone && someone.UserId() != user.Id)
        {
            // Without the header that clears the cookie: the one that sets it follows, and an answer names a cookie once.
            var cookies = http.Response.Headers.SetCookie;
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            http.Response.Headers.SetCookie = cookies;
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())],
            CookieAuthenticationDefaults.AuthenticationScheme);
        var properties = new AuthenticationProperties { IsPersistent = true };
        var userAgent = http.Request.Headers.UserAgent.ToString();
        if (userAgent.Length > 0)
        {
            properties.Items[PostgresTicketStore.UserAgentItem] = userAgent.Length > 256 ? userAgent[..256] : userAgent;
        }

        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), properties);
    }

    /// <summary>The user is read from the database on every call, so a removed or changed account counts at once.</summary>
    private static async Task<CurrentUser?> LoadUser(HttpContext http, InkpactDbContext db, CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var id = http.UserId();
        return await db.Users.AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => new CurrentUser(u.Id, u.Email, u.DisplayName, u.IsAdmin))
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// What was typed, but only when it is an email address: people sometimes type a password into this field,
    /// and the audit table must not keep it.
    /// </summary>
    private static string? Typed(string? email) => NormalizeEmail(email) is null ? null : email!.Trim();

    internal static string RetryAfterSeconds(TimeSpan wait) =>
        Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The name of a person or a workspace as it is kept: one line without control characters, trimmed. Null when that leaves
    /// nothing, or more than <see cref="MaxNameLength"/> characters.
    /// </summary>
    internal static string? CleanName(string? name)
    {
        var clean = ContentRules.CleanLine(name);
        return clean.Length is 0 or > MaxNameLength ? null : clean;
    }

    /// <summary>Trimmed, lower case, and a plausible address. Returns null otherwise.</summary>
    internal static string? NormalizeEmail(string? email)
    {
        var trimmed = email?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxEmailLength)
        {
            return null;
        }

        // MailAddress accepts "Name <a@b>" and comments; only a bare address counts.
        return MailAddress.TryCreate(trimmed, out var address) && address.Address == trimmed && address.Host.Contains('.')
            ? trimmed.ToLowerInvariant()
            : null;
    }

    /// <summary>
    /// Another setup won the race. Postgres reports that as a serialization failure, a deadlock or the unique
    /// index on the email, depending on where the two requests meet, and EF may wrap it.
    /// </summary>
    internal static bool IsSerializationOrUniqueViolation(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.UniqueViolation })
            {
                return true;
            }
        }

        return false;
    }
}
