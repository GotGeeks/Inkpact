using System.Text.Json.Serialization;
using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Permissions;

/// <summary>
/// A workspace as one person sees it: their role in it, and when it was made (the client opens the oldest one a person owns
/// when nothing else was chosen). A workspace that someone only has shares in (run 2.3) has no role (<c>null</c>) and
/// <c>Shared</c> true (left out otherwise, so a member's answer is what it was): they may open it, and see what the shares reach.
/// </summary>
public sealed record WorkspaceSummary(
    Guid Id,
    string Name,
    string? Role,
    DateTimeOffset CreatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Shared = false);

/// <summary>The name of a new workspace, or the new name of one.</summary>
public sealed record WorkspaceNameRequest(string? Name);

/// <summary>
/// A member as the others see them (run 2.1): members see each other's address, which is how they invite and recognise
/// each other. <c>You</c> marks the person asking.
/// </summary>
public sealed record MemberSummary(Guid UserId, string DisplayName, string Email, string Role, DateTimeOffset JoinedAt, bool You);

/// <summary>The workspace's name, as its owner typed it to delete it (run 2.9c).</summary>
public sealed record WorkspaceDeletionRequest(string? Name);

/// <summary>The member who becomes the workspace's owner (run 2.9c).</summary>
public sealed record WorkspaceOwnerRequest(Guid? UserId);

/// <summary>A member's new role: <c>editor</c> or <c>viewer</c>.</summary>
public sealed record MemberRoleRequest(string? Role);

public static class WorkspaceEndpoints
{
    /// <summary>How many workspaces one person can own (run 2.1). Enough for a household, a club and a few projects.</summary>
    public const int MaxOwned = 50;

    public static IEndpointRouteBuilder MapWorkspaceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/workspaces");

        group.MapGet("/", ListWorkspaces).RequireAuthorization(Policies.SignedIn);
        group.MapPost("/", CreateWorkspace).RequireAuthorization(Policies.SignedIn);
        group.MapGet("/{workspaceId}", GetWorkspace).RequireWorkspaceRole(WorkspaceRole.Viewer);
        group.MapPatch("/{workspaceId}", RenameWorkspace).RequireWorkspaceRole(WorkspaceRole.Owner);
        group.MapDelete("/{workspaceId}", DeleteWorkspace).RequireWorkspaceRole(WorkspaceRole.Owner);
        group.MapPost("/{workspaceId}/owner", HandOver).RequireWorkspaceRole(WorkspaceRole.Owner);
        group.MapGet("/{workspaceId}/members", ListMembers).RequireWorkspaceRole(WorkspaceRole.Viewer);
        group.MapPatch("/{workspaceId}/members/{memberId}", ChangeRole).RequireWorkspaceRole(WorkspaceRole.Owner);
        // Any member: the owner removes someone, or a member removes themselves (leaves). The handler tells the two apart.
        group.MapDelete("/{workspaceId}/members/{memberId}", RemoveMember).RequireWorkspaceRole(WorkspaceRole.Viewer);

        return app;
    }

    /// <summary>
    /// The workspaces the signed-in user belongs to, with the role they have in each, by name; then the workspaces they only
    /// have shares in (run 2.3), also by name, with no role.
    /// </summary>
    private static async Task<IResult> ListWorkspaces(HttpContext http, InkpactDbContext db, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var memberships = await db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.UserId == userId)
            .OrderBy(m => m.Workspace!.Name)
            .ThenBy(m => m.Workspace!.CreatedAt)
            .Select(m => new { m.Workspace!.Id, m.Workspace.Name, m.Role, m.Workspace.CreatedAt })
            .ToListAsync(cancellationToken);
        // A share counts while its creator is still a member (counting_shares); a person who is a member is listed above.
        var shared = await db.Database.SqlQuery<SharedWorkspaceRow>($"""
            SELECT w.id AS "Id", w.name AS "Name", w.created_at AS "CreatedAt"
            FROM workspaces w
            WHERE w.id IN (SELECT c.workspace_id FROM counting_shares({userId}) c)
              AND NOT EXISTS (SELECT 1 FROM workspace_members m WHERE m.workspace_id = w.id AND m.user_id = {userId})
            ORDER BY w.name, w.created_at
            """).ToListAsync(cancellationToken);
        return Results.Ok(memberships.Select(m => new WorkspaceSummary(m.Id, m.Name, RoleName(m.Role), m.CreatedAt))
            .Concat(shared.Select(w => new WorkspaceSummary(w.Id, w.Name, null, w.CreatedAt, Shared: true))));
    }

    private static async Task<IResult> GetWorkspace(Guid workspaceId, HttpContext http, InkpactDbContext db, IPermissionService permissions, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var workspace = await db.Workspaces.AsNoTracking().Where(w => w.Id == workspaceId).Select(w => new { w.Name, w.CreatedAt }).SingleOrDefaultAsync(cancellationToken);
        if (workspace is null)
        {
            return ApiResults.NotFound();
        }

        var role = await permissions.GetWorkspaceRoleAsync(userId, workspaceId, cancellationToken);
        return Results.Ok(new WorkspaceSummary(workspaceId, workspace.Name, RoleName(role), workspace.CreatedAt));
    }

    /// <summary>
    /// A new workspace, owned by whoever makes it: the owner on the row and a member row with the role, as setup makes the
    /// first one, saved together with the audit row.
    /// </summary>
    private static async Task<IResult> CreateWorkspace(
        WorkspaceNameRequest request, HttpContext http, InkpactDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (AuthEndpoints.CleanName(request.Name) is not { } name)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "workspace_name_invalid", "name");
        }

        var userId = http.UserId();
        // Two requests at once can both pass the count and end one over the cap. The cap stops a runaway client, not a
        // determined owner, so that is accepted rather than serialising every new workspace.
        if (await db.Workspaces.CountAsync(w => w.OwnerId == userId, cancellationToken) >= MaxOwned)
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "too_many_workspaces");
        }

        var now = time.GetUtcNow();
        // Postgres keeps microseconds: the answer gives the time as it is stored, so a later read of the list agrees with it.
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        var workspace = new Workspace { Name = name, OwnerId = userId, CreatedAt = now };
        db.Workspaces.Add(workspace);
        db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = workspace.Id, UserId = userId, Role = WorkspaceRole.Owner, CreatedAt = now });
        // One SaveChanges is one transaction: no workspace without its owner's membership or its audit row.
        db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.WorkspaceCreated, userId, email: null, workspace.Id));
        await db.SaveChangesAsync(cancellationToken);

        var summary = new WorkspaceSummary(workspace.Id, workspace.Name, RoleName(WorkspaceRole.Owner), workspace.CreatedAt);
        return Results.Created($"/api/workspaces/{workspace.Id}", summary);
    }

    /// <summary>A new name for a workspace, by its owner.</summary>
    private static async Task<IResult> RenameWorkspace(
        Guid workspaceId, WorkspaceNameRequest request, InkpactDbContext db, CancellationToken cancellationToken)
    {
        if (AuthEndpoints.CleanName(request.Name) is not { } name)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "workspace_name_invalid", "name");
        }

        // Deleted while the request was on its way: not found, as for any other.
        var workspace = await db.Workspaces.SingleOrDefaultAsync(w => w.Id == workspaceId, cancellationToken);
        if (workspace is null)
        {
            return ApiResults.NotFound();
        }

        workspace.Name = name;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiResults.NotFound();
        }

        return Results.Ok(new WorkspaceSummary(workspace.Id, workspace.Name, RoleName(WorkspaceRole.Owner), workspace.CreatedAt));
    }

    /// <summary>
    /// Deletes the workspace for good with everything in it, by its owner, who typed its name (run 2.9c). Not the last one they own,
    /// and not while an import is at work in it. Not cancelled when the browser goes away: it is one transaction.
    /// </summary>
    private static async Task<IResult> DeleteWorkspace(
        Guid workspaceId, [FromBody] WorkspaceDeletionRequest request, HttpContext http, WorkspaceDeletion deletion, TimeProvider time)
    {
        var userId = http.UserId();
        // The row names who did it, and no workspace: there is none any more.
        var error = await deletion.DeleteAsync(
            workspaceId, userId, request.Name, () => AuditLog.Create(http, time, AuditEventTypes.WorkspaceDeleted, userId, email: null), CancellationToken.None);
        return error is null ? Results.NoContent() : ApiResults.Error(error.Status, error.Code, error.Field);
    }

    /// <summary>
    /// Makes another member the owner, and the owner an editor, in one step (run 2.9c). Not when it is the last workspace they own,
    /// and not to someone who is blocked. What they shared and whom they invited stays as it is: they are still a member.
    /// </summary>
    private static async Task<IResult> HandOver(
        Guid workspaceId, WorkspaceOwnerRequest request, HttpContext http, InkpactDbContext db, SyncHub hub, TimeProvider time,
        CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        if (request.UserId == userId)
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "already_owner");
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await WorkspaceDeletion.LockOwnerAsync(db, userId, cancellationToken);
            // Before the members: a restore of a version holds the workspace and then asks what the person's role is.
            if (!await TreeService.HoldWorkspaceAsync(db, workspaceId, cancellationToken))
            {
                return ApiResults.NotFound();
            }

            var members = db.WorkspaceMembers.Where(m => m.WorkspaceId == workspaceId);
            // Under the lock, and each in a statement that looks again: one of the two may have left, or handed it over already.
            if (await members.Where(m => m.UserId == userId && m.Role == WorkspaceRole.Owner)
                    .ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Editor), cancellationToken) == 0)
            {
                return ApiResults.Error(StatusCodes.Status403Forbidden, "forbidden");
            }

            if (await WorkspaceDeletion.IsLastOwnedAsync(db, userId, cancellationToken))
            {
                return ApiResults.Error(StatusCodes.Status409Conflict, "last_workspace");
            }

            if (request.UserId is not { } newOwner
                || await members.Where(m => m.UserId == newOwner)
                    .ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Owner), cancellationToken) == 0)
            {
                return ApiResults.Error(StatusCodes.Status404NotFound, "member_not_found");
            }

            if (await db.Users.AnyAsync(u => u.Id == newOwner && u.BlockedAt != null, cancellationToken))
            {
                return ApiResults.Error(StatusCodes.Status409Conflict, "member_blocked");
            }

            await db.Workspaces.Where(w => w.Id == workspaceId).ExecuteUpdateAsync(set => set.SetProperty(w => w.OwnerId, newOwner), cancellationToken);
            WorkspaceChanges.Note(db, workspaceId, WorkspaceParts.Sharing);
            // The row names the new owner; the old one did it.
            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.WorkspaceOwnerChanged, newOwner, email: null, workspaceId));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // A viewer who became the owner can write from now on, on the pages they have open.
        await hub.RecheckWorkspaceAsync(workspaceId);
        return Results.NoContent();
    }

    /// <summary>The workspace's members, the owner first and then by name, for any member.</summary>
    private static async Task<IResult> ListMembers(Guid workspaceId, HttpContext http, InkpactDbContext db, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var members = await db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId)
            .OrderByDescending(m => m.Role == WorkspaceRole.Owner)
            .ThenBy(m => m.User!.DisplayName)
            .ThenBy(m => m.CreatedAt)
            .Select(m => new { m.UserId, m.User!.DisplayName, m.User.Email, m.Role, m.CreatedAt })
            .ToListAsync(cancellationToken);
        return Results.Ok(members.Select(m => new MemberSummary(m.UserId, m.DisplayName, m.Email, RoleName(m.Role), m.CreatedAt, m.UserId == userId)));
    }

    /// <summary>
    /// A member's role, changed by the owner: editor or viewer, never on the owner. The member's open pages in the workspace
    /// take the new role at once.
    /// </summary>
    private static async Task<IResult> ChangeRole(
        Guid workspaceId, Guid memberId, MemberRoleRequest request, HttpContext http, InkpactDbContext db, SyncHub hub, TimeProvider time,
        CancellationToken cancellationToken)
    {
        WorkspaceRole? parsed = request.Role switch
        {
            "editor" => WorkspaceRole.Editor,
            "viewer" => WorkspaceRole.Viewer,
            _ => null,
        };
        if (parsed is not { } role)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "member_role_invalid", "role");
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // In one statement, which looks at the role again when it had to wait: the member may just have been made the owner.
            var members = db.WorkspaceMembers.Where(m => m.WorkspaceId == workspaceId && m.UserId == memberId);
            if (await members.Where(m => m.Role != WorkspaceRole.Owner && m.Role != role)
                    .ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, role), cancellationToken) == 0)
            {
                return await members.Select(m => (WorkspaceRole?)m.Role).SingleOrDefaultAsync(cancellationToken) switch
                {
                    null => ApiResults.Error(StatusCodes.Status404NotFound, "member_not_found"),
                    WorkspaceRole.Owner => ApiResults.Error(StatusCodes.Status409Conflict, "owner_role_fixed"),
                    _ => Results.NoContent(),
                };
            }

            WorkspaceChanges.Note(db, workspaceId, WorkspaceParts.Sharing);
            // The row names the member whose role it is; the owner made the change (one owner per workspace).
            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.MemberRoleChanged, memberId, email: null, workspaceId));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // After the commit, so that a page the member opens from now on reads the new role itself. Everyone's open pages of
        // the workspace are read again: a member made viewer switches off the editor shares they made (run 2.2).
        await hub.RecheckWorkspaceAsync(workspaceId);
        return Results.NoContent();
    }

    /// <summary>
    /// Someone leaves the workspace: removed by the owner, or by themselves. In one transaction, the member row, the shares
    /// of the workspace's pages to them (run 2.2: leaving is leaving all of it), and their favorites and recent visits of the
    /// workspace's pages, private lists that would only point at what they can no longer open. Pages, versions, imports and
    /// the shares they made stay; those shares stop counting while they are not a member. The owner cannot leave: they hand the
    /// workspace over first, or delete it. Their open
    /// pages, and those of the people they shared with, stop syncing at once.
    /// </summary>
    private static async Task<IResult> RemoveMember(
        Guid workspaceId, Guid memberId, HttpContext http, InkpactDbContext db, IPermissionService permissions, SyncHub hub, TimeProvider time,
        CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var leaving = memberId == userId;
        if (!leaving && await permissions.GetWorkspaceRoleAsync(userId, workspaceId, cancellationToken) != WorkspaceRole.Owner)
        {
            return ApiResults.Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // The workspace first and the member last, as everything else that takes several of these.
            if (!await TreeService.HoldWorkspaceAsync(db, workspaceId, cancellationToken))
            {
                return ApiResults.NotFound();
            }

            await db.PageShares
                .Where(s => s.UserId == memberId && db.Pages.Any(p => p.Id == s.PageId && p.WorkspaceId == workspaceId))
                .ExecuteDeleteAsync(cancellationToken);
            await db.Favorites
                .Where(f => f.UserId == memberId && db.Pages.Any(p => p.Id == f.PageId && p.WorkspaceId == workspaceId))
                .ExecuteDeleteAsync(cancellationToken);
            await db.PageVisits
                .Where(v => v.UserId == memberId && db.Pages.Any(p => p.Id == v.PageId && p.WorkspaceId == workspaceId))
                .ExecuteDeleteAsync(cancellationToken);
            // In one statement, as a change of the role. When nobody leaves, what was deleted above comes back with the transaction.
            var members = db.WorkspaceMembers.Where(m => m.WorkspaceId == workspaceId && m.UserId == memberId);
            if (await members.Where(m => m.Role != WorkspaceRole.Owner).ExecuteDeleteAsync(cancellationToken) == 0)
            {
                return await members.AnyAsync(cancellationToken)
                    ? ApiResults.Error(StatusCodes.Status409Conflict, "owner_cannot_leave")
                    : ApiResults.Error(StatusCodes.Status404NotFound, "member_not_found");
            }

            WorkspaceChanges.Note(db, workspaceId, WorkspaceParts.Sharing);
            // The row names the member who left; the owner removed them unless they left themselves.
            var type = leaving ? AuditEventTypes.MemberLeft : AuditEventTypes.MemberRemoved;
            db.AuditEvents.Add(AuditLog.Create(http, time, type, memberId, email: null, workspaceId));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await hub.RecheckWorkspaceAsync(workspaceId);
        return Results.NoContent();
    }

    private static string RoleName(WorkspaceRole role) => role.ToString().ToLowerInvariant();

    // What the raw query returns; the names match the aliases in the SQL.
    private sealed class SharedWorkspaceRow
    {
        public Guid Id { get; set; }

        public string Name { get; set; } = "";

        public DateTimeOffset CreatedAt { get; set; }
    }
}
