using System.Text.Json.Serialization;
using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Permissions;

public sealed record ShareRequest(string? Email, string? Role);

/// <summary>
/// A share as the people who may share see it. <c>Inherited</c>: it is on a page above this one. <c>Counts</c>: its creator is
/// still a member of the workspace with at least the role it gives, so it gives that role now.
/// </summary>
public sealed record ShareSummary(
    Guid Id, Guid PageId, bool Inherited, Guid UserId, string DisplayName, string Email, string Role, string SharedBy, DateTimeOffset CreatedAt, bool Counts);

/// <summary>
/// A page shared with the person who asks, in a workspace they are not a member of (run 2.3): where it is, who shared it,
/// the role it gives and since when. <c>ShareId</c> is what they send to leave it (<c>DELETE .../shares/{shareId}</c>).
/// </summary>
public sealed record SharedWithMe(Guid ShareId, Guid PageId, string Title, Guid WorkspaceId, string WorkspaceName, string Role, string SharedBy, DateTimeOffset SharedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Icon = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null);

/// <summary>
/// Sharing a page with one person (run 2.2): a role on the page and everything below it. Only members of the workspace with
/// the role editor or owner share, list and take shares away; the person a page is shared with may remove their own share.
/// After every change, the open pages of the subtree read their access again.
/// </summary>
public static class ShareEndpoints
{
    /// <summary>How many people one page can be shared with.</summary>
    public const int MaxPerPage = 100;

    /// <summary>How many pages <c>GET /api/shared</c> lists.</summary>
    public const int MaxShared = 200;

    public static IEndpointRouteBuilder MapShareEndpoints(this IEndpointRouteBuilder app)
    {
        // Viewer on the page lets the handler answer 403 rather than 404 to someone who can see the page but may not share
        // it; who may share is the workspace role, asked in the handler, as for removing a member. Removing asks no role on
        // the page: the person a share is for may leave it when it gives them nothing any more (its creator lost the role);
        // anyone else is answered as if there were no such share.
        app.MapGet("/api/pages/{pageId}/shares", List).RequirePageRole(WorkspaceRole.Viewer);
        app.MapPost("/api/pages/{pageId}/shares", Share).RequirePageRole(WorkspaceRole.Viewer);
        app.MapDelete("/api/pages/{pageId}/shares/{shareId}", Remove).RequireAuthorization(Policies.SignedIn);
        app.MapGet("/api/shared", ListShared).RequireAuthorization(Policies.SignedIn);
        return app;
    }

    /// <summary>
    /// The pages shared with the signed-in person that count now, in workspaces they are not a member of, newest share first,
    /// at most <see cref="MaxShared"/>: the "Shared with me" list. A page in the trash, or below something that is, is left
    /// out; so is one in a workspace the person belongs to, where the tree shows it.
    /// </summary>
    private static async Task<IResult> ListShared(HttpContext http, InkpactDbContext db, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var rows = await db.Database.SqlQuery<SharedRow>($"""
            SELECT c.share_id AS "ShareId", c.page_id AS "PageId", p.title AS "Title", p.icon AS "Icon", NULLIF(p.kind, 'page') AS "Kind", c.workspace_id AS "WorkspaceId", w.name AS "WorkspaceName",
                   c.role AS "Role", u.display_name AS "SharedBy", c.created_at AS "SharedAt"
            FROM counting_shares({userId}) c
            JOIN pages p ON p.id = c.page_id
            JOIN workspaces w ON w.id = c.workspace_id
            JOIN users u ON u.id = c.created_by_id
            WHERE NOT EXISTS (SELECT 1 FROM workspace_members m WHERE m.workspace_id = c.workspace_id AND m.user_id = {userId})
              AND NOT EXISTS (
                WITH RECURSIVE above AS (
                    SELECT id, parent_id, deleted_at FROM pages WHERE id = c.page_id
                  UNION
                    SELECT a.id, a.parent_id, a.deleted_at FROM pages a JOIN above x ON a.id = x.parent_id
                )
                SELECT 1 FROM above WHERE deleted_at IS NOT NULL)
            ORDER BY c.created_at DESC, c.share_id
            LIMIT {MaxShared}
            """).ToListAsync(cancellationToken);
        return Results.Ok(rows.Select(r => new SharedWithMe(r.ShareId, r.PageId, r.Title, r.WorkspaceId, r.WorkspaceName, r.Role, r.SharedBy, r.SharedAt, r.Icon, r.Kind)));
    }

    // What the raw query returns; the names match the aliases in the SQL.
    private sealed class SharedRow
    {
        public Guid ShareId { get; set; }

        public Guid PageId { get; set; }

        public string Title { get; set; } = "";

        public string? Icon { get; set; }

        public string? Kind { get; set; }

        public Guid WorkspaceId { get; set; }

        public string WorkspaceName { get; set; } = "";

        public string Role { get; set; } = "";

        public string SharedBy { get; set; } = "";

        public DateTimeOffset SharedAt { get; set; }
    }

    /// <summary>The page's workspace, and whether the caller may share in it: a member with the role editor or owner.</summary>
    internal static async Task<(Guid WorkspaceId, bool MayShare)> SharingAsync(
        Guid pageId, Guid userId, InkpactDbContext db, IPermissionService permissions, CancellationToken cancellationToken)
    {
        var workspaceId = await db.Pages.AsNoTracking().Where(p => p.Id == pageId).Select(p => p.WorkspaceId).SingleAsync(cancellationToken);
        return (workspaceId, await permissions.GetWorkspaceRoleAsync(userId, workspaceId, cancellationToken) >= WorkspaceRole.Editor);
    }

    private static async Task<IResult> List(
        Guid pageId, HttpContext http, InkpactDbContext db, IPermissionService permissions, CancellationToken cancellationToken)
    {
        var (workspaceId, mayShare) = await SharingAsync(pageId, http.UserId(), db, permissions, cancellationToken);
        if (!mayShare)
        {
            return ApiResults.Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        return Results.Ok(await SummariesAsync(db, workspaceId, pageId, onlyShareId: null, cancellationToken));
    }

    private static async Task<IResult> Share(
        Guid pageId, ShareRequest request, HttpContext http, InkpactDbContext db, IPermissionService permissions, SyncHub hub, TimeProvider time,
        CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var (workspaceId, mayShare) = await SharingAsync(pageId, userId, db, permissions, cancellationToken);
        if (!mayShare)
        {
            return ApiResults.Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        if (AuthEndpoints.NormalizeEmail(request.Email) is not { } email)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "email_invalid", "email");
        }

        // Editor or viewer; never owner. Every member who may share is an editor or the owner, so either is theirs to give.
        if (RoleNames.Grantable(request.Role) is not { } role)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "share_role_invalid", "role");
        }

        // Sharing never makes an account: that is the administrator's invite. This answer tells a workspace editor whether
        // the address has an account here; every editor is someone an owner let in, which the architecture accepts.
        var recipient = await db.Users.AsNoTracking().Where(u => u.NormalizedEmail == email).Select(u => (Guid?)u.Id).SingleOrDefaultAsync(cancellationToken);
        if (recipient is not { } recipientId)
        {
            return ApiResults.Error(StatusCodes.Status404NotFound, "share_no_account", "email");
        }

        if (recipientId == userId)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "share_self", "email");
        }

        var now = time.GetUtcNow();
        PageShare share;
        int status;
        var changed = false;
        // Two requests for the same person at once meet the unique index: once more, and the later one finds the share.
        for (var attempt = 1; ; attempt++)
        {
            status = StatusCodes.Status200OK;
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                // The page's row, locked for the count below: two shares with two people at once cannot both be the 100th.
                await db.Pages.Where(p => p.Id == pageId).ExecuteUpdateAsync(set => set.SetProperty(p => p.Version, p => p.Version), cancellationToken);
                var existing = await db.PageShares.SingleOrDefaultAsync(s => s.PageId == pageId && s.UserId == recipientId, cancellationToken);
                // Unchanged only when it is this person's share already: someone else's, which may have stopped counting with
                // its creator's role, becomes theirs, so that sharing again is how a share is made to count again.
                if (existing is not null && existing.Role == role && existing.CreatedById == userId)
                {
                    share = existing;
                    break;
                }

                if (existing is not null)
                {
                    // The share is now this person's: it counts for as long as they hold the role it gives.
                    existing.Role = role;
                    existing.CreatedById = userId;
                    existing.UpdatedAt = now;
                    share = existing;
                    db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.ShareChanged, userId, email, workspaceId, pageId));
                }
                else
                {
                    if (await db.PageShares.CountAsync(s => s.PageId == pageId, cancellationToken) >= MaxPerPage)
                    {
                        return ApiResults.Error(StatusCodes.Status409Conflict, "too_many_shares");
                    }

                    share = new PageShare { PageId = pageId, UserId = recipientId, Role = role, CreatedById = userId, CreatedAt = now, UpdatedAt = now };
                    db.PageShares.Add(share);
                    db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.ShareCreated, userId, email, workspaceId, pageId));
                    status = StatusCodes.Status201Created;
                }

                WorkspaceChanges.Note(db, workspaceId, WorkspaceParts.Sharing);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                changed = true;
                break;
            }
            catch (Exception exception) when (attempt == 1 && AuthEndpoints.IsSerializationOrUniqueViolation(exception))
            {
                db.ChangeTracker.Clear();
            }
            catch (DbUpdateException exception) when (AccountGoneMiddleware.MissesARow(exception))
            {
                // The account of the one it is for may have been deleted meanwhile (run 2.9c).
                db.ChangeTracker.Clear();
                if (await db.Users.AnyAsync(u => u.Id == recipientId, cancellationToken))
                {
                    throw;
                }

                return ApiResults.Error(StatusCodes.Status404NotFound, "share_no_account", "email");
            }
        }

        // After the commit: a member who was a viewer and is given editor on a notebook may edit its open pages at once.
        if (changed)
        {
            await hub.RecheckSubtreeAsync(pageId);
        }

        var summary = (await SummariesAsync(db, workspaceId, pageId, share.Id, cancellationToken)).Single();
        return Results.Json(summary, statusCode: status);
    }

    private static async Task<IResult> Remove(
        Guid pageId, string shareId, HttpContext http, InkpactDbContext db, IPermissionService permissions, SyncHub hub, TimeProvider time,
        CancellationToken cancellationToken)
    {
        var notFound = ApiResults.Error(StatusCodes.Status404NotFound, "share_not_found");
        if (!Guid.TryParse(shareId, out var id))
        {
            return notFound;
        }

        var userId = http.UserId();
        var share = await db.PageShares.AsNoTracking()
            .Where(s => s.Id == id && s.PageId == pageId)
            .Select(s => new { s.UserId, s.User!.NormalizedEmail })
            .SingleOrDefaultAsync(cancellationToken);
        if (share is null)
        {
            return notFound;
        }

        var (workspaceId, mayShare) = await SharingAsync(pageId, userId, db, permissions, cancellationToken);
        var leaving = share.UserId == userId;
        // Someone who may not take it away learns nothing about it.
        if (!leaving && !mayShare)
        {
            return notFound;
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            if (await db.PageShares.Where(s => s.Id == id).ExecuteDeleteAsync(cancellationToken) == 0)
            {
                return notFound;
            }

            WorkspaceChanges.Note(db, workspaceId, WorkspaceParts.Sharing);
            db.AuditEvents.Add(leaving
                ? AuditLog.Create(http, time, AuditEventTypes.ShareLeft, userId, email: null, workspaceId, pageId)
                : AuditLog.Create(http, time, AuditEventTypes.ShareRevoked, userId, share.NormalizedEmail, workspaceId, pageId));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await hub.RecheckSubtreeAsync(pageId);
        return Results.NoContent();
    }

    /// <summary>
    /// The shares on the page and on the pages above it, nearest first, then by name; or only the one share named.
    /// </summary>
    private static async Task<List<ShareSummary>> SummariesAsync(
        InkpactDbContext db, Guid workspaceId, Guid pageId, Guid? onlyShareId, CancellationToken cancellationToken)
    {
        var chain = await db.Database.SqlQuery<Guid>($"""
            WITH RECURSIVE chain AS (
                SELECT id, parent_id, 0 AS depth FROM pages WHERE id = {pageId}
              UNION ALL
                SELECT p.id, p.parent_id, c.depth + 1 FROM pages p JOIN chain c ON p.id = c.parent_id
            )
            SELECT id AS "Value" FROM chain ORDER BY depth
            """).ToListAsync(cancellationToken);
        var shares = await db.PageShares.AsNoTracking()
            .Where(s => chain.Contains(s.PageId) && (onlyShareId == null || s.Id == onlyShareId))
            .Select(s => new
            {
                s.Id,
                s.PageId,
                s.UserId,
                s.User!.DisplayName,
                s.User.Email,
                s.Role,
                s.CreatedById,
                SharedBy = s.CreatedBy!.DisplayName,
                s.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var creators = shares.Select(s => s.CreatedById).Distinct().ToList();
        var creatorRoles = await db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId && creators.Contains(m.UserId))
            .ToDictionaryAsync(m => m.UserId, m => m.Role, cancellationToken);

        // The chain is ordered from the page up, so its index is the distance.
        var distance = chain.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        return shares
            .OrderBy(s => distance[s.PageId])
            .ThenBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(s => new ShareSummary(
                s.Id, s.PageId, s.PageId != pageId, s.UserId, s.DisplayName, s.Email, RoleNames.Of(s.Role), s.SharedBy, s.CreatedAt,
                creatorRoles.GetValueOrDefault(s.CreatedById) >= s.Role))
            .ToList();
    }
}
