using Inkpact.Api.Auth;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Permissions;

/// <summary>A workspace as one member sees it: their role in it, and when it was made (the client opens the oldest one a person owns when nothing else was chosen).</summary>
public sealed record WorkspaceSummary(Guid Id, string Name, string Role, DateTimeOffset CreatedAt);

/// <summary>The name of a new workspace, or the new name of one.</summary>
public sealed record WorkspaceNameRequest(string? Name);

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

        return app;
    }

    /// <summary>The workspaces the signed-in user belongs to, with the role they have in each.</summary>
    private static async Task<IResult> ListWorkspaces(HttpContext http, InkpactDbContext db, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var memberships = await db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.UserId == userId)
            .OrderBy(m => m.Workspace!.Name)
            .ThenBy(m => m.Workspace!.CreatedAt)
            .Select(m => new { m.Workspace!.Id, m.Workspace.Name, m.Role, m.Workspace.CreatedAt })
            .ToListAsync(cancellationToken);
        return Results.Ok(memberships.Select(m => new WorkspaceSummary(m.Id, m.Name, RoleName(m.Role), m.CreatedAt)));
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

    /// <summary>Setup's rule: 1 to 200 characters once trimmed.</summary>
    private static string? ValidName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        return trimmed.Length is 0 or > AuthEndpoints.MaxNameLength ? null : trimmed;
    }

    private static string RoleName(WorkspaceRole role) => role.ToString().ToLowerInvariant();
}
