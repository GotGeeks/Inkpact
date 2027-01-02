using System.Globalization;
using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.ShareLinks;

public sealed record LinkRequest(string? Role, DateTimeOffset? ExpiresAt, string? Password);

/// <summary>
/// A link as the people who may share see it. Never its token. <c>Inherited</c>: it is on a page above this one.
/// <c>Counts</c>: it works now, so it has not expired and its creator is still a member of the workspace with at least the
/// role it gives, and is not blocked.
/// </summary>
public sealed record LinkSummary(
    Guid Id, Guid PageId, bool Inherited, string Role, bool HasPassword, DateTimeOffset? ExpiresAt, string CreatedBy, DateTimeOffset CreatedAt, bool Counts);

/// <summary>The link, answered once: the server keeps only its token's hash.</summary>
public sealed record LinkCreated(Guid Id, string Url, LinkSummary Link);

/// <summary>
/// Share links to a page for people without an account (run 2.4), made, listed and revoked by the members who may share
/// (the workspace's editors and owner, as for a person's share). A link never changes: to give it another role, expiry or
/// password, revoke it and make another.
/// </summary>
public static class LinkShareEndpoints
{
    /// <summary>How many links that work (not revoked, not expired) one page can have.</summary>
    public const int MaxPerPage = 20;

    /// <summary>A link may not last longer than this.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(366);

    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 128;

    public static IEndpointRouteBuilder MapLinkShareEndpoints(this IEndpointRouteBuilder app)
    {
        // As for a person's share: viewer on the page lets the handler answer 403 rather than 404 to someone who can see the
        // page but may not share it; who may share is the workspace role, asked in the handler.
        app.MapGet("/api/pages/{pageId}/links", List).RequirePageRole(WorkspaceRole.Viewer);
        app.MapPost("/api/pages/{pageId}/links", Create).RequirePageRole(WorkspaceRole.Viewer);
        app.MapDelete("/api/pages/{pageId}/links/{linkId}", Revoke).RequirePageRole(WorkspaceRole.Viewer);
        return app;
    }

    private static async Task<IResult> List(
        Guid pageId, HttpContext http, InkpactDbContext db, IPermissionService permissions, TimeProvider time, CancellationToken cancellationToken)
    {
        var (workspaceId, mayShare) = await ShareEndpoints.SharingAsync(pageId, http.UserId(), db, permissions, cancellationToken);
        if (!mayShare)
        {
            return ApiResults.Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        return Results.Ok(await SummariesAsync(db, time, workspaceId, pageId, onlyLinkId: null, cancellationToken));
    }

    private static async Task<IResult> Create(
        Guid pageId, LinkRequest request, HttpContext http, InkpactDbContext db, IPermissionService permissions, IPasswordHasher hasher,
        TimeProvider time, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var (workspaceId, mayShare) = await ShareEndpoints.SharingAsync(pageId, userId, db, permissions, cancellationToken);
        if (!mayShare)
        {
            return ApiResults.Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        // Editor or viewer; never owner. Every member who may share is an editor or the owner, so either is theirs to give.
        if (RoleNames.Grantable(request.Role) is not { } role)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "link_role_invalid", "role");
        }

        var now = Stored(time.GetUtcNow());
        // Judged against the clock itself, not the stored microsecond below it: an expiry of "now" is not in the future.
        if (request.ExpiresAt is { } expiresAt && (expiresAt <= time.GetUtcNow() || expiresAt > now + MaxLifetime))
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "link_expiry_invalid", "expiresAt");
        }

        // No password, or an empty one, is a link without one.
        var password = string.IsNullOrEmpty(request.Password) ? null : request.Password;
        if (password is not null)
        {
            var length = new StringInfo(password).LengthInTextElements;
            if (length < MinPasswordLength)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "link_password_too_short", "password");
            }

            if (length > MaxPasswordLength)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "link_password_too_long", "password");
            }
        }

        // A link to a page in the trash would give nothing, and nobody could tell why.
        if (await InTrashAsync(db, pageId, cancellationToken))
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "page_in_trash");
        }

        // The slow part happens before the transaction opens.
        var passwordHash = password is null ? null : hasher.Hash(password);
        var token = InviteEndpoints.NewToken(out var tokenHash);
        var link = new LinkShare
        {
            PageId = pageId,
            Role = role,
            TokenHash = tokenHash,
            PasswordHash = passwordHash,
            // In UTC: Postgres stores a timestamptz without the offset, and Npgsql writes only offset 0.
            ExpiresAt = request.ExpiresAt is { } given ? Stored(given.ToUniversalTime()) : null,
            CreatedById = userId,
            CreatedAt = now,
        };

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // The page's row, locked for the count below: two links at once cannot both be the 21st.
            await db.Pages.Where(p => p.Id == pageId).ExecuteUpdateAsync(set => set.SetProperty(p => p.Version, p => p.Version), cancellationToken);
            if (await db.LinkShares.CountAsync(l => l.PageId == pageId && l.RevokedAt == null && (l.ExpiresAt == null || l.ExpiresAt > now), cancellationToken) >= MaxPerPage)
            {
                return ApiResults.Error(StatusCodes.Status409Conflict, "too_many_links");
            }

            db.LinkShares.Add(link);
            WorkspaceChanges.Note(db, workspaceId, WorkspaceParts.Sharing);
            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.LinkCreated, userId, email: null, workspaceId, pageId));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // The address as the person's browser reached this server (after the forwarded headers, behind a proxy). The token is in
        // the fragment, which a browser never sends: it is in no access log of this server or of the proxy in front of it.
        var url = $"{http.Request.Scheme}://{http.Request.Host}/s#{token}";
        var summary = (await SummariesAsync(db, time, workspaceId, pageId, link.Id, cancellationToken)).Single();
        return Results.Json(new LinkCreated(link.Id, url, summary), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> Revoke(
        Guid pageId, string linkId, HttpContext http, InkpactDbContext db, IPermissionService permissions, TimeProvider time,
        SessionEvents sessionEvents, CancellationToken cancellationToken)
    {
        var notFound = ApiResults.Error(StatusCodes.Status404NotFound, "link_not_found");
        var userId = http.UserId();
        var (workspaceId, mayShare) = await ShareEndpoints.SharingAsync(pageId, userId, db, permissions, cancellationToken);
        if (!mayShare)
        {
            return ApiResults.Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        if (!Guid.TryParse(linkId, out var id))
        {
            return notFound;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var revoked = await db.LinkShares
            .Where(l => l.Id == id && l.PageId == pageId && l.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(l => l.RevokedAt, Stored(time.GetUtcNow())), cancellationToken);
        if (revoked == 0)
        {
            return notFound;
        }

        // Nobody who opened it keeps a session: what they have open is closed the next time they ask.
        await db.LinkSessions.Where(s => s.LinkId == id).ExecuteDeleteAsync(cancellationToken);
        WorkspaceChanges.Note(db, workspaceId, WorkspaceParts.Sharing);
        db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.LinkRevoked, userId, email: null, workspaceId, pageId));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // The sockets of its guests end at once; they would otherwise run until the next check of their session.
        sessionEvents.LinkEnded(id);
        return Results.NoContent();
    }

    /// <summary>Whether the page, or a page above it, is in the trash.</summary>
    private static Task<bool> InTrashAsync(InkpactDbContext db, Guid pageId, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<bool>($"""
            WITH RECURSIVE chain AS (
                SELECT id, parent_id, deleted_at FROM pages WHERE id = {pageId}
              UNION
                SELECT p.id, p.parent_id, p.deleted_at FROM pages p JOIN chain c ON p.id = c.parent_id
            )
            SELECT EXISTS (SELECT 1 FROM chain WHERE deleted_at IS NOT NULL) AS "Value"
            """).SingleAsync(cancellationToken);

    /// <summary>
    /// The links that are not revoked on the page and on the pages above it, nearest first, then newest first; or only the
    /// one named.
    /// </summary>
    private static async Task<List<LinkSummary>> SummariesAsync(
        InkpactDbContext db, TimeProvider time, Guid workspaceId, Guid pageId, Guid? onlyLinkId, CancellationToken cancellationToken)
    {
        // The page and the pages above it, from the page up, with whether each is in the trash.
        var rows = await db.Database.SqlQuery<ChainRow>($"""
            WITH RECURSIVE chain AS (
                SELECT id, parent_id, deleted_at, 0 AS depth FROM pages WHERE id = {pageId}
              UNION ALL
                SELECT p.id, p.parent_id, p.deleted_at, c.depth + 1 FROM pages p JOIN chain c ON p.id = c.parent_id
            )
            SELECT id AS "Id", deleted_at IS NOT NULL AS "Trashed" FROM chain ORDER BY depth
            """).ToListAsync(cancellationToken);
        var chain = rows.Select(r => r.Id).ToList();

        // A link gives nothing while its page or any page above it is in the trash (link_role): a link on the highest page in
        // the trash, or on any page below that one, does not count.
        var highestTrashed = rows.FindLastIndex(r => r.Trashed);
        var links = await db.LinkShares.AsNoTracking()
            .Where(l => chain.Contains(l.PageId) && l.RevokedAt == null && (onlyLinkId == null || l.Id == onlyLinkId))
            .Select(l => new
            {
                l.Id,
                l.PageId,
                l.Role,
                HasPassword = l.PasswordHash != null,
                l.ExpiresAt,
                l.CreatedById,
                CreatedBy = l.CreatedBy!.DisplayName,
                l.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var creators = links.Select(l => l.CreatedById).Distinct().ToList();
        var creatorRoles = await db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId && creators.Contains(m.UserId) && m.User!.BlockedAt == null)
            .ToDictionaryAsync(m => m.UserId, m => m.Role, cancellationToken);

        var now = time.GetUtcNow();
        // The chain is ordered from the page up, so its index is the distance.
        var distance = chain.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        return links
            .OrderBy(l => distance[l.PageId])
            .ThenByDescending(l => l.CreatedAt)
            .ThenBy(l => l.Id)
            .Select(l => new LinkSummary(
                l.Id, l.PageId, l.PageId != pageId, RoleNames.Of(l.Role), l.HasPassword, l.ExpiresAt, l.CreatedBy, l.CreatedAt,
                Counts: (l.ExpiresAt is null || l.ExpiresAt > now)
                    && creatorRoles.GetValueOrDefault(l.CreatedById) >= l.Role
                    && distance[l.PageId] > highestTrashed))
            .ToList();
    }

    // What the chain query returns; the names match the aliases in the SQL.
    private sealed class ChainRow
    {
        public Guid Id { get; set; }

        public bool Trashed { get; set; }
    }

    /// <summary>Postgres keeps microseconds: times are made as they will be stored, so an answer agrees with a later read.</summary>
    internal static DateTimeOffset Stored(DateTimeOffset time) => time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));
}
