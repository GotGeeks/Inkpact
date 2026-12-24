using System.Security.Claims;
using Inkpact.Api.Auth;
using Inkpact.Data.Entities;
using Npgsql;

namespace Inkpact.Api.Permissions;

/// <summary>Marks an endpoint as needing a role in the workspace or page named by a route parameter. The coverage test reads it.</summary>
public sealed record RoleRequirement(RoleScope Scope, WorkspaceRole MinimumRole, string RouteParameter);

public enum RoleScope
{
    Workspace,

    /// <summary>A member of the workspace, or someone with a share in it that counts: what the lists of visible pages ask.</summary>
    WorkspaceAccess,
    Page,
    Attachment,
    Import,
}

/// <summary>A role as the API writes it: "owner", "editor", "viewer".</summary>
public static class RoleNames
{
    public static string Of(WorkspaceRole role) => role.ToString().ToLowerInvariant();

    /// <summary>The role a share or an invite may give, from the API's name for it: editor or viewer, never owner.</summary>
    public static WorkspaceRole? Grantable(string? name) => name switch
    {
        "editor" => WorkspaceRole.Editor,
        "viewer" => WorkspaceRole.Viewer,
        _ => null,
    };
}

public static class PermissionEndpointExtensions
{
    /// <summary>Signed in, and at least this role in the workspace whose id is in the route.</summary>
    public static RouteHandlerBuilder RequireWorkspaceRole(this RouteHandlerBuilder builder, WorkspaceRole minimum, string routeParameter = "workspaceId") =>
        builder.RequireRole(new RoleRequirement(RoleScope.Workspace, minimum, routeParameter));

    /// <summary>
    /// Signed in, and a member of the workspace whose id is in the route, or someone with a share in it that counts (run 2.3).
    /// The endpoint shows that person only what its queries let through (<c>visible_live_pages</c>), never the workspace.
    /// </summary>
    public static RouteHandlerBuilder RequireWorkspaceAccess(this RouteHandlerBuilder builder, string routeParameter = "workspaceId") =>
        builder.RequireRole(new RoleRequirement(RoleScope.WorkspaceAccess, WorkspaceRole.Viewer, routeParameter));

    /// <summary>Signed in, and at least this role on the page whose id is in the route.</summary>
    public static RouteHandlerBuilder RequirePageRole(this RouteHandlerBuilder builder, WorkspaceRole minimum, string routeParameter = "pageId") =>
        builder.RequireRole(new RoleRequirement(RoleScope.Page, minimum, routeParameter));

    /// <summary>Signed in, and at least this role on the page the attachment whose id is in the route belongs to.</summary>
    public static RouteHandlerBuilder RequireAttachmentRole(this RouteHandlerBuilder builder, WorkspaceRole minimum, string routeParameter = "attachmentId") =>
        builder.RequireRole(new RoleRequirement(RoleScope.Attachment, minimum, routeParameter));

    /// <summary>Signed in, the one who started the import whose id is in the route, and at least this role in its workspace.</summary>
    public static RouteHandlerBuilder RequireImportRole(this RouteHandlerBuilder builder, WorkspaceRole minimum, string routeParameter = "importId") =>
        builder.RequireRole(new RoleRequirement(RoleScope.Import, minimum, routeParameter));

    private static RouteHandlerBuilder RequireRole(this RouteHandlerBuilder builder, RoleRequirement requirement) =>
        builder
            .RequireAuthorization(Policies.SignedIn)
            .WithMetadata(requirement)
            .AddEndpointFilter(async (context, next) =>
            {
                var http = context.HttpContext;
                // A malformed or unknown id looks the same as one that belongs to somebody else.
                if (!Guid.TryParse(http.Request.RouteValues[requirement.RouteParameter]?.ToString(), out var id)
                    || !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                {
                    return ApiResults.NotFound();
                }

                var permissions = http.RequestServices.GetRequiredService<IPermissionService>();
                var role = requirement.Scope switch
                {
                    RoleScope.Workspace => await permissions.GetWorkspaceRoleAsync(userId, id, http.RequestAborted),
                    RoleScope.WorkspaceAccess => await permissions.GetWorkspaceAccessAsync(userId, id, http.RequestAborted),
                    RoleScope.Page => await permissions.GetPageRoleAsync(userId, id, http.RequestAborted),
                    RoleScope.Attachment => await permissions.GetAttachmentRoleAsync(userId, id, http.RequestAborted),
                    RoleScope.Import => await permissions.GetImportRoleAsync(userId, id, http.RequestAborted),
                    _ => WorkspaceRole.None,
                };

                // No access at all: 404, so the existence of other people's data does not leak.
                // Some access, but not enough: 403.
                if (role == WorkspaceRole.None)
                {
                    return ApiResults.NotFound();
                }

                if (role < requirement.MinimumRole)
                {
                    return ApiResults.Error(StatusCodes.Status403Forbidden, "forbidden");
                }

                return await NextUnlessPageGoneAsync(next, context);
            });

    /// <summary>
    /// The endpoint, with not found when its page or workspace was deleted for good (runs 2.9b and 2.9c) between the look at the role
    /// and the write, as if it had been gone before. An upload can take minutes.
    /// </summary>
    internal static async ValueTask<object?> NextUnlessPageGoneAsync(EndpointFilterDelegate next, EndpointFilterInvocationContext context)
    {
        try
        {
            return await next(context);
        }
        catch (Exception ex) when (IsPageGone(ex))
        {
            return ApiResults.NotFound();
        }
    }

    /// <summary>
    /// Whether a write failed because its page or workspace is not there. The foreign keys are named after their table and column
    /// (<c>fk_page_updates_page_id</c>); the one to a share link counts too, as a link only goes with its page.
    /// </summary>
    internal static bool IsPageGone(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation, ConstraintName: { } name }
                && (name.EndsWith("_page_id", StringComparison.Ordinal)
                    || name.EndsWith("_workspace_id", StringComparison.Ordinal)
                    || name == "fk_link_sessions_link_id"))
            {
                return true;
            }
        }

        return false;
    }
}
