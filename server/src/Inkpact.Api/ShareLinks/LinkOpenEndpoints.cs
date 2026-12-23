using System.Security.Cryptography;
using System.Text;
using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.ShareLinks;

public sealed record OpenLinkRequest(string? Token, string? Password);

/// <summary>What opening a link answers: where it leads and what the guest may do there. Nothing about the workspace.</summary>
public sealed record OpenedLink(Guid LinkId, Guid PageId, string Role);

/// <summary>
/// Opening a share link (run 2.4): the one way in for someone without an account. The token comes in the body, never in the
/// address, so it is in no access log; the answer is a session in a cookie that only this link's addresses read.
/// </summary>
public static class LinkOpenEndpoints
{
    /// <summary>How many sessions one link keeps; opening it again past this ends the least recently used.</summary>
    public const int MaxSessionsPerLink = 200;

    public static IEndpointRouteBuilder MapLinkOpenEndpoints(this IEndpointRouteBuilder app)
    {
        // Limited per address as an invite link is: a token cannot be guessed, but nobody gets to try. A password is limited
        // per link on top of that, as a login is per address.
        app.MapPost("/api/links/open", Open).AllowAnonymous().RequireRateLimiting(ThrottleOptions.LinkPolicy);
        return app;
    }

    /// <summary>
    /// The throttle's key for a link: a different hash from the one that keys an address, so nothing typed at a login can name
    /// a link's key.
    /// </summary>
    internal static string ThrottleKey(Guid linkId) =>
        Convert.ToHexStringLower(SHA512.HashData(Encoding.UTF8.GetBytes($"share-link|{linkId}")))[..64];

    private static async Task<IResult> Open(
        OpenLinkRequest request,
        HttpContext http,
        InkpactDbContext db,
        IPasswordHasher hasher,
        LoginThrottling throttling,
        LinkCookies cookies,
        ILinkPermissions permissions,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        // Unknown, malformed, revoked and one whose creator lost the role look the same: nothing says why a link does not work.
        if (InviteEndpoints.HashOf(request.Token) is not { } hash)
        {
            return NotFound();
        }

        var link = await db.LinkShares.AsNoTracking()
            .Where(l => l.TokenHash == hash)
            .Select(l => new { l.Id, l.PageId, l.Page!.WorkspaceId, l.Role, l.PasswordHash, l.ExpiresAt, l.RevokedAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (link is null || link.RevokedAt is not null)
        {
            return NotFound();
        }

        var now = LinkShareEndpoints.Stored(time.GetUtcNow());
        if (link.ExpiresAt is { } expiresAt && expiresAt <= now)
        {
            return ApiResults.Error(StatusCodes.Status410Gone, "link_expired");
        }

        if (await permissions.GetPageRoleAsync(link.Id, link.PageId, cancellationToken) == WorkspaceRole.None)
        {
            return NotFound();
        }

        if (link.PasswordHash is not null)
        {
            // Said before anything is checked, so a guest who has not typed one yet is not counted as a failure.
            if (string.IsNullOrEmpty(request.Password))
            {
                return ApiResults.Error(StatusCodes.Status401Unauthorized, "link_password_required", "password");
            }

            var key = ThrottleKey(link.Id);
            if (await throttling.GetLockRemainingAsync(key, cancellationToken) is { } wait)
            {
                http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return ApiResults.Error(StatusCodes.Status429TooManyRequests, "link_locked");
            }

            if (!hasher.Verify(link.PasswordHash, request.Password))
            {
                db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.LinkPasswordFailed, userId: null, email: null, link.WorkspaceId, link.PageId));
                await db.SaveChangesAsync(cancellationToken);
                await throttling.RecordFailureAsync(key, cancellationToken);
                return ApiResults.Error(StatusCodes.Status401Unauthorized, "link_password_invalid", "password");
            }

            await throttling.ResetAsync(key, cancellationToken);
        }

        var sessionKey = LinkCookies.NewKey(out var keyHash);
        var expires = LinkCookies.ExpiryFor(now, link.ExpiresAt);
        db.LinkSessions.Add(new LinkSession { KeyHash = keyHash, LinkId = link.Id, CreatedAt = now, ExpiresAt = expires, LastSeenAt = now });
        db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.LinkOpened, userId: null, email: null, link.WorkspaceId, link.PageId));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PermissionEndpointExtensions.IsPageGone(ex))
        {
            // Its page was deleted for good meanwhile (run 2.9b), and the link with it.
            return NotFound();
        }

        // The open endpoint is outside the cookie's path, so an earlier session of this browser cannot be reused: a link keeps
        // its most recently used sessions, and someone who opens it over and over only pushes out the oldest.
        var stale = await db.LinkSessions.AsNoTracking()
            .Where(s => s.LinkId == link.Id)
            .OrderByDescending(s => s.LastSeenAt)
            .ThenByDescending(s => s.CreatedAt)
            .Skip(MaxSessionsPerLink)
            .Select(s => s.KeyHash)
            .ToListAsync(cancellationToken);
        if (stale.Count > 0)
        {
            await db.LinkSessions.Where(s => stale.Contains(s.KeyHash)).ExecuteDeleteAsync(cancellationToken);
        }

        cookies.Append(http, link.Id, sessionKey, expires);
        return Results.Ok(new OpenedLink(link.Id, link.PageId, RoleNames.Of(link.Role)));
    }

    private static IResult NotFound() => ApiResults.Error(StatusCodes.Status404NotFound, "link_not_found");
}

public static class ShareLinkSetup
{
    public static IServiceCollection AddShareLinks(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(new LinkCookies(AuthenticationSetup.ResolveCookieSecurePolicy(config["Auth:CookieSecure"])));
        services.AddScoped<ILinkPermissions, LinkPermissions>();
        services.AddHostedService<LinkSessionCleanupWorker>();
        return services;
    }
}

/// <summary>
/// Removes the sessions of share links that ended (run 2.4), once an hour, as <see cref="SessionCleanupWorker"/> does for
/// signed-in sessions. A session past its expiry is refused whether or not it is still here: this keeps the table small.
/// </summary>
public sealed class LinkSessionCleanupWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<LinkSessionCleanupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), time);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var removed = await DeleteExpiredAsync(scope.ServiceProvider.GetRequiredService<InkpactDbContext>(), time.GetUtcNow(), stoppingToken);
                if (removed > 0)
                {
                    logger.LogInformation("Removed {Count} expired share link session(s)", removed);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Removing expired share link sessions failed; trying again in an hour");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal static Task<int> DeleteExpiredAsync(InkpactDbContext db, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.LinkSessions.Where(s => s.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
}
