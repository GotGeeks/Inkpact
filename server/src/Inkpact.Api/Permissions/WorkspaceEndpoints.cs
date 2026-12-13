using System.Text.Json.Serialization;
using Inkpact.Api.Auth;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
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
        var workspace = await db.Workspaces.AsNoTracking().Where(w => w.Id == workspaceId).Select(w => new { w.Name, w.CreatedAt }).SingleAsync(cancellationToken);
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
        if (ValidName(request.Name) is not { } name)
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
        if (ValidName(request.Name) is not { } name)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "workspace_name_invalid", "name");
        }

        // Deleted while the request was on its way (deleting arrives in run 2.9b): not found, as for any other.
        var workspace = await db.Workspaces.SingleOrDefaultAsync(w => w.Id == workspaceId, cancellationToken);
        if (workspace is null)
        {
            return ApiResults.NotFound();
        }

        workspace.Name = name;
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new WorkspaceSummary(workspace.Id, workspace.Name, RoleName(WorkspaceRole.Owner), workspace.CreatedAt));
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
            var member = await db.WorkspaceMembers
                .SingleOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == memberId, cancellationToken);
            if (member is null)
            {
                return ApiResults.Error(StatusCodes.Status404NotFound, "member_not_found");
            }

            if (member.Role == WorkspaceRole.Owner)
            {
                return ApiResults.Error(StatusCodes.Status409Conflict, "owner_role_fixed");
            }

            if (member.Role == role)
            {
                return Results.NoContent();
            }

            member.Role = role;
            // The row names the member whose role it is; the owner made the change (one owner per workspace).
            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.MemberRoleChanged, memberId, email: null, workspaceId));
            if (!await SaveUnlessGoneAsync(db, cancellationToken))
            {
                return ApiResults.Error(StatusCodes.Status404NotFound, "member_not_found");
            }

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
    /// the shares they made stay; those shares stop counting while they are not a member. The owner cannot leave. Their open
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
            var member = await db.WorkspaceMembers
                .SingleOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == memberId, cancellationToken);
            if (member is null)
            {
                return ApiResults.Error(StatusCodes.Status404NotFound, "member_not_found");
            }

            if (member.Role == WorkspaceRole.Owner)
            {
                return ApiResults.Error(StatusCodes.Status409Conflict, "owner_cannot_leave");
            }

            db.WorkspaceMembers.Remove(member);
            await db.PageShares
                .Where(s => s.UserId == memberId && db.Pages.Any(p => p.Id == s.PageId && p.WorkspaceId == workspaceId))
                .ExecuteDeleteAsync(cancellationToken);
            await db.Favorites
                .Where(f => f.UserId == memberId && db.Pages.Any(p => p.Id == f.PageId && p.WorkspaceId == workspaceId))
                .ExecuteDeleteAsync(cancellationToken);
            await db.PageVisits
                .Where(v => v.UserId == memberId && db.Pages.Any(p => p.Id == v.PageId && p.WorkspaceId == workspaceId))
                .ExecuteDeleteAsync(cancellationToken);
            // The row names the member who left; the owner removed them unless they left themselves.
            var type = leaving ? AuditEventTypes.MemberLeft : AuditEventTypes.MemberRemoved;
            db.AuditEvents.Add(AuditLog.Create(http, time, type, memberId, email: null, workspaceId));
            if (!await SaveUnlessGoneAsync(db, cancellationToken))
            {
                return ApiResults.Error(StatusCodes.Status404NotFound, "member_not_found");
            }

            await transaction.CommitAsync(cancellationToken);
        }

        await hub.RecheckWorkspaceAsync(workspaceId);
        return Results.NoContent();
    }

    /// <summary>
    /// Saves a change to a member row read in this transaction. False when the row was removed meanwhile (the member left
    /// while the owner changed or removed them): the transaction is then rolled back by its disposal.
    /// </summary>
    private static async Task<bool> SaveUnlessGoneAsync(InkpactDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    /// <summary>Setup's rule: 1 to 200 characters once trimmed.</summary>
    private static string? ValidName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        return trimmed.Length is 0 or > AuthEndpoints.MaxNameLength ? null : trimmed;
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
