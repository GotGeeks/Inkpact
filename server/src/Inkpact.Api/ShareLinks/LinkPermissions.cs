using System.Buffers.Text;
using System.Security.Cryptography;
using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.ShareLinks;

/// <summary>Whoever opened a share link, as the request's cookie proves it (run 2.4). Not a user: it has no id of its own.</summary>
public sealed record LinkGuest(Guid LinkId, Guid PageId, Guid WorkspaceId, string SessionHandle)
{
    internal const string ItemKey = "inkpact.link-guest";
}

/// <summary>
/// What a guest may do. The one place that asks the link's rules (the SQL function <c>link_role</c>): endpoints under
/// <c>/api/links/{linkId}</c> ask it through <see cref="LinkEndpointExtensions.RequireLinkRole"/>, and never look at links
/// themselves. One instance lives for one request and remembers its answers.
/// </summary>
public interface ILinkPermissions
{
    /// <summary>
    /// The guest this request's cookie names for the link, or null: no cookie, a cookie for another link, a session that has
    /// ended, or a link that gives nothing now (revoked, expired, its creator lost the role or is blocked, its page in the trash). A session
    /// that has not been used for a day is renewed, and its cookie sent again.
    /// </summary>
    Task<LinkGuest?> GetGuestAsync(HttpContext http, Guid linkId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The link's role on the page: its own role when the page is the link's page or below it and the rules hold, else
    /// <see cref="WorkspaceRole.None"/>. The page need not exist.
    /// </summary>
    Task<WorkspaceRole> GetPageRoleAsync(Guid linkId, Guid pageId, CancellationToken cancellationToken = default);

    /// <summary>The role each of these links gives on the page, as <see cref="GetPageRoleAsync"/>, in one query (the sync hub's recheck).</summary>
    Task<IReadOnlyDictionary<Guid, WorkspaceRole>> GetPageRolesAsync(
        IReadOnlyCollection<Guid> linkIds, Guid pageId, CancellationToken cancellationToken = default);

    /// <summary>The link's role on the page an attachment was added to, or <see cref="WorkspaceRole.None"/> when there is none.</summary>
    Task<WorkspaceRole> GetAttachmentRoleAsync(Guid linkId, Guid attachmentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// For a guest's open sync socket (run 2.4): when the session ends at the latest (its expiry, never past the link's), or null
    /// when it holds no more: the session is gone or has run out, or the link gives nothing on its page now. An open socket is
    /// use, as a request is: the session is marked as seen, at most once per <paramref name="touchAfter"/>, and its expiry moved
    /// on, so a guest who only types is neither taken for idle nor pushed out as a stale session when the link is opened often.
    /// </summary>
    Task<DateTimeOffset?> HoldSessionAsync(Guid linkId, byte[] keyHash, TimeSpan touchAfter, CancellationToken cancellationToken = default);
}

public sealed class LinkPermissions(InkpactDbContext db, TimeProvider time, LinkCookies cookies) : ILinkPermissions
{
    private readonly Dictionary<(Guid Link, Guid Page), WorkspaceRole> _pageRoles = [];
    private readonly Dictionary<Guid, Guid?> _attachmentPages = [];

    public async Task<LinkGuest?> GetGuestAsync(HttpContext http, Guid linkId, CancellationToken cancellationToken = default)
    {
        if (cookies.ReadKeyHash(http, linkId) is not { } keyHash)
        {
            return null;
        }

        var now = time.GetUtcNow();
        var found = await db.LinkSessions.AsNoTracking()
            .Where(s => s.KeyHash == keyHash && s.LinkId == linkId && s.ExpiresAt > now)
            .Select(s => new
            {
                s.LastSeenAt,
                s.Link!.PageId,
                s.Link.Page!.WorkspaceId,
                LinkExpiresAt = s.Link.ExpiresAt,
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (found is null || await GetPageRoleAsync(linkId, found.PageId, cancellationToken) == WorkspaceRole.None)
        {
            return null;
        }

        if (now - found.LastSeenAt > LinkCookies.RenewAfter)
        {
            var expires = LinkCookies.ExpiryFor(now, found.LinkExpiresAt);
            await db.LinkSessions.Where(s => s.KeyHash == keyHash)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, now).SetProperty(s => s.ExpiresAt, expires), cancellationToken);
            cookies.Append(http, linkId, cookies.ReadKey(http, linkId)!, expires);
        }

        return new LinkGuest(linkId, found.PageId, found.WorkspaceId, LinkCookies.HandleOf(keyHash));
    }

    public async Task<WorkspaceRole> GetPageRoleAsync(Guid linkId, Guid pageId, CancellationToken cancellationToken = default)
    {
        if (_pageRoles.TryGetValue((linkId, pageId), out var cached))
        {
            return cached;
        }

        var role = (WorkspaceRole)await db.Database
            .SqlQuery<int>($"""SELECT link_role({linkId}, {pageId}, {time.GetUtcNow()}) AS "Value" """)
            .SingleAsync(cancellationToken);
        return _pageRoles[(linkId, pageId)] = role;
    }

    public async Task<IReadOnlyDictionary<Guid, WorkspaceRole>> GetPageRolesAsync(
        IReadOnlyCollection<Guid> linkIds, Guid pageId, CancellationToken cancellationToken = default)
    {
        var missing = linkIds.Where(l => !_pageRoles.ContainsKey((l, pageId))).Distinct().ToArray();
        if (missing.Length > 0)
        {
            var rows = await db.Database.SqlQuery<LinkRoleRow>($"""
                SELECT link AS "LinkId", link_role(link, {pageId}, {time.GetUtcNow()}) AS "Role" FROM unnest({missing}) AS link
                """).ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                _pageRoles[(row.LinkId, pageId)] = (WorkspaceRole)row.Role;
            }
        }

        return linkIds.Distinct().ToDictionary(l => l, l => _pageRoles[(l, pageId)]);
    }

    public async Task<DateTimeOffset?> HoldSessionAsync(Guid linkId, byte[] keyHash, TimeSpan touchAfter, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        var found = await db.LinkSessions.AsNoTracking()
            .Where(s => s.KeyHash == keyHash && s.LinkId == linkId && s.ExpiresAt > now)
            .Select(s => new { s.ExpiresAt, s.LastSeenAt, s.Link!.PageId, LinkExpiresAt = s.Link.ExpiresAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (found is null || await GetPageRoleAsync(linkId, found.PageId, cancellationToken) == WorkspaceRole.None)
        {
            return null;
        }

        if (now - found.LastSeenAt < touchAfter)
        {
            return found.ExpiresAt;
        }

        // The browser's cookie keeps the expiry it was last sent with; its next request renews that too.
        var expires = LinkCookies.ExpiryFor(now, found.LinkExpiresAt);
        await db.LinkSessions.Where(s => s.KeyHash == keyHash)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, now).SetProperty(s => s.ExpiresAt, expires), cancellationToken);
        return expires;
    }

    private sealed class LinkRoleRow
    {
        public Guid LinkId { get; set; }

        public int Role { get; set; }
    }

    public async Task<WorkspaceRole> GetAttachmentRoleAsync(Guid linkId, Guid attachmentId, CancellationToken cancellationToken = default)
    {
        if (!_attachmentPages.TryGetValue(attachmentId, out var pageId))
        {
            pageId = await db.Attachments.AsNoTracking()
                .Where(a => a.Id == attachmentId)
                .Select(a => (Guid?)a.PageId)
                .SingleOrDefaultAsync(cancellationToken);
            _attachmentPages[attachmentId] = pageId;
        }

        return pageId is { } id ? await GetPageRoleAsync(linkId, id, cancellationToken) : WorkspaceRole.None;
    }
}

/// <summary>
/// The cookie that proves a guest opened a link: its name, its path and its flags. The path is the link's own addresses, so
/// several links open in one browser do not meet, and the cookie reaches nothing else of the API. Only the SHA-256 of its
/// value is stored.
/// </summary>
public sealed class LinkCookies(CookieSecurePolicy securePolicy)
{
    public const string Name = "inkpact-link";
    public const string SecureName = "__Secure-inkpact-link";
    public const int KeyBytes = 32;

    /// <summary>A session that is used keeps working for this long after its last use, never past its link's own expiry.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    /// <summary>A session is renewed (its expiry moved on) when it was last used longer ago than this.</summary>
    public static readonly TimeSpan RenewAfter = TimeSpan.FromDays(1);

    public static DateTimeOffset ExpiryFor(DateTimeOffset now, DateTimeOffset? linkExpiresAt) =>
        linkExpiresAt is { } end && end < now + Lifetime ? end : now + Lifetime;

    public static string PathOf(Guid linkId) => $"/api/links/{linkId}/";

    /// <summary>Over HTTPS, and wherever <c>Auth:CookieSecure</c> says so, the cookie is <c>Secure</c> and carries the <c>__Secure-</c> prefix.</summary>
    private bool IsSecure(HttpContext http) =>
        securePolicy switch
        {
            CookieSecurePolicy.Always => true,
            CookieSecurePolicy.None => false,
            _ => http.Request.IsHttps,
        };

    /// <summary>The key in the request's cookie, or null when there is none for this link.</summary>
    public string? ReadKey(HttpContext http, Guid linkId) =>
        // The browser sends it only to this link's addresses; the check is for a request made by hand.
        http.Request.Cookies.TryGetValue(IsSecure(http) ? SecureName : Name, out var key) && key.Length > 0
            && http.Request.Path.StartsWithSegments(PathOf(linkId).TrimEnd('/'))
            ? key
            : null;

    /// <summary>The SHA-256 of the key in the request's cookie, or null when there is none, or it cannot be a key.</summary>
    public byte[]? ReadKeyHash(HttpContext http, Guid linkId) => HashOf(ReadKey(http, linkId));

    /// <summary>A session's handle for the sync hub: its key's hash as base64url. Not the key: it cannot open the link.</summary>
    internal static string HandleOf(byte[] keyHash) => Base64Url.EncodeToString(keyHash);

    internal static byte[] KeyHashOfHandle(string handle) => Base64Url.DecodeFromChars(handle);

    /// <summary>The session's slot among the sync hub's connection counts: the first half of its key's hash, random as an id is.</summary>
    internal static Guid SlotOfHandle(string handle) => new(KeyHashOfHandle(handle).AsSpan(0, 16));

    internal static byte[]? HashOf(string? key) =>
        key is not null && Base64Url.IsValid(key, out var length) && length == KeyBytes
            ? SHA256.HashData(Base64Url.DecodeFromChars(key))
            : null;

    /// <summary>A new key: 32 random bytes, base64url, and the hash that is stored.</summary>
    public static string NewKey(out byte[] hash)
    {
        var bytes = RandomNumberGenerator.GetBytes(KeyBytes);
        hash = SHA256.HashData(bytes);
        return Base64Url.EncodeToString(bytes);
    }

    public void Append(HttpContext http, Guid linkId, string key, DateTimeOffset expires)
    {
        var secure = IsSecure(http);
        http.Response.Cookies.Append(secure ? SecureName : Name, key, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Strict,
            Path = PathOf(linkId),
            Expires = expires,
            IsEssential = true,
        });
    }
}

/// <summary>The route's <c>{linkId}</c> names a link whose session the request's cookie holds. Evaluated by <see cref="LinkGuestHandler"/>.</summary>
public sealed class LinkGuestRequirement : IAuthorizationRequirement;

public sealed class LinkGuestHandler : AuthorizationHandler<LinkGuestRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, LinkGuestRequirement requirement)
    {
        if (context.Resource is HttpContext http
            && Guid.TryParse(http.Request.RouteValues["linkId"]?.ToString(), out var linkId)
            && await http.RequestServices.GetRequiredService<ILinkPermissions>().GetGuestAsync(http, linkId, http.RequestAborted) is { } guest)
        {
            http.Items[LinkGuest.ItemKey] = guest;
            context.Succeed(requirement);
        }
    }
}

/// <summary>
/// A guest without a valid session is told so in the API's own words, whoever else the browser is signed in as: a member who
/// opens a link has no more right to it than anyone. Everything else is answered as before.
/// </summary>
public sealed class LinkAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (!authorizeResult.Succeeded && policy.Requirements.OfType<LinkGuestRequirement>().Any())
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return context.Response.WriteAsJsonAsync(new ApiError("link_session_invalid"), context.RequestAborted);
        }

        return _default.HandleAsync(next, context, policy, authorizeResult);
    }
}

/// <summary>Marks an endpoint as needing a role of a link on a page named by a route parameter. The coverage test reads it.</summary>
public sealed record LinkRoleRequirement(WorkspaceRole MinimumRole, string? RouteParameter, bool IsAttachment);

public static class LinkEndpointExtensions
{
    /// <summary>
    /// A guest of the link in the route (<c>{linkId}</c>), with at least this role on the page in <paramref name="routeParameter"/>,
    /// or, with none, on the link's own page.
    /// </summary>
    public static RouteHandlerBuilder RequireLinkRole(this RouteHandlerBuilder builder, WorkspaceRole minimum, string? routeParameter = "pageId") =>
        builder.RequireLink(new LinkRoleRequirement(minimum, routeParameter, IsAttachment: false));

    /// <summary>A guest of the link, with at least this role on the page the attachment in the route (<c>{attachmentId}</c>) belongs to.</summary>
    public static RouteHandlerBuilder RequireLinkAttachmentRole(this RouteHandlerBuilder builder, WorkspaceRole minimum, string routeParameter = "attachmentId") =>
        builder.RequireLink(new LinkRoleRequirement(minimum, routeParameter, IsAttachment: true));

    private static RouteHandlerBuilder RequireLink(this RouteHandlerBuilder builder, LinkRoleRequirement requirement) =>
        builder
            .RequireAuthorization(Policies.LinkGuest)
            .WithMetadata(requirement)
            .AddEndpointFilter(async (context, next) =>
            {
                var http = context.HttpContext;
                // The policy has put the guest here; without one it has answered already.
                if (http.Items[LinkGuest.ItemKey] is not LinkGuest guest)
                {
                    return ApiResults.Error(StatusCodes.Status401Unauthorized, "link_session_invalid");
                }

                var permissions = http.RequestServices.GetRequiredService<ILinkPermissions>();
                WorkspaceRole role;
                if (requirement.RouteParameter is null)
                {
                    role = await permissions.GetPageRoleAsync(guest.LinkId, guest.PageId, http.RequestAborted);
                }
                else if (!Guid.TryParse(http.Request.RouteValues[requirement.RouteParameter]?.ToString(), out var id))
                {
                    // A malformed id looks the same as one outside the link.
                    return ApiResults.NotFound();
                }
                else
                {
                    role = requirement.IsAttachment
                        ? await permissions.GetAttachmentRoleAsync(guest.LinkId, id, http.RequestAborted)
                        : await permissions.GetPageRoleAsync(guest.LinkId, id, http.RequestAborted);
                }

                // Nothing: 404, so a guest learns nothing about what is outside the link. Something, but not enough: 403.
                if (role == WorkspaceRole.None)
                {
                    return ApiResults.NotFound();
                }

                return role < requirement.MinimumRole
                    ? ApiResults.Error(StatusCodes.Status403Forbidden, "forbidden")
                    : await PermissionEndpointExtensions.NextUnlessPageGoneAsync(next, context);
            });

    /// <summary>The guest of this request. Call it only behind <see cref="RequireLinkRole"/>, which every guest endpoint has.</summary>
    public static LinkGuest GetLinkGuest(this HttpContext http) =>
        http.Items[LinkGuest.ItemKey] as LinkGuest
        ?? throw new InvalidOperationException("The request has no guest of a share link.");
}
