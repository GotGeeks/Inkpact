using System.Security.Claims;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Permissions;

/// <summary>
/// The only place that decides what someone may do. Endpoints ask it, directly or through
/// <see cref="PermissionEndpointExtensions"/>, and never look at roles themselves. One instance lives for one
/// request and remembers its answers, so asking twice costs one query.
/// </summary>
public interface IPermissionService
{
    /// <summary>The user's role in the workspace, or <see cref="WorkspaceRole.None"/>.</summary>
    Task<WorkspaceRole> GetWorkspaceRoleAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// What the user may open of the workspace: their role when they are a member, else viewer when a share to them in it
    /// counts, else <see cref="WorkspaceRole.None"/>. Viewer here is not a right to read the workspace, only to ask for the
    /// pages a share reaches (run 2.3).
    /// </summary>
    Task<WorkspaceRole> GetWorkspaceAccessAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Locks and rereads the membership until the current transaction ends, for a commit-time permission check.
    /// A caller that also locks the workspace must take that lock first.
    /// </summary>
    Task<WorkspaceRole> LockWorkspaceRoleAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The user's role on the page, or <see cref="WorkspaceRole.None"/> when there is no such page: the highest of their
    /// role in the page's workspace and every share to them on the page or a page above it that counts (run 2.2; the SQL
    /// function <c>page_role</c>).
    /// </summary>
    Task<WorkspaceRole> GetPageRoleAsync(Guid userId, Guid pageId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The user's role on a place in the tree of a workspace: under a parent, their role on that parent; at the top level
    /// (no parent), their role in the workspace. What making, moving, trashing and restoring a page ask of every parent
    /// they change (run 2.2).
    /// </summary>
    Task<WorkspaceRole> GetPlaceRoleAsync(Guid userId, Guid workspaceId, Guid? parentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the user's role on the page again, and locks what it rests on until the current transaction ends: their
    /// membership, their shares on the page and above it, and the memberships of those shares' creators. Removing or
    /// changing any of them waits for the transaction, for a commit-time check. The caller holds the workspace's tree lock,
    /// so the page's ancestors cannot change meanwhile.
    /// </summary>
    Task<WorkspaceRole> LockPageRoleAsync(Guid userId, Guid pageId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The user's role on the page the attachment was added to, or <see cref="WorkspaceRole.None"/> when there is no
    /// such attachment. Whoever may read the page may read its files, wherever the file is shown.
    /// </summary>
    Task<WorkspaceRole> GetAttachmentRoleAsync(Guid userId, Guid attachmentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The user's role on an import: their role in its workspace, when they started it, else
    /// <see cref="WorkspaceRole.None"/>. Its report lists titles from the workspace, so someone who has left it does not
    /// read it any more.
    /// </summary>
    Task<WorkspaceRole> GetImportRoleAsync(Guid userId, Guid importId, CancellationToken cancellationToken = default);

    Task<bool> IsAdminAsync(Guid userId, CancellationToken cancellationToken = default);
}

public sealed class PermissionService(InkpactDbContext db) : IPermissionService
{
    private readonly Dictionary<(Guid User, Guid Workspace), WorkspaceRole> _workspaceRoles = [];
    private readonly Dictionary<Guid, Guid?> _pageWorkspaces = [];
    private readonly Dictionary<(Guid User, Guid Page), WorkspaceRole> _pageRoles = [];
    private readonly Dictionary<(Guid User, Guid Workspace), bool> _shares = [];
    private readonly Dictionary<(Guid User, Guid Workspace), bool> _countingShares = [];
    private readonly Dictionary<Guid, Guid?> _attachmentPages = [];
    private readonly Dictionary<Guid, bool> _admins = [];

    public async Task<WorkspaceRole> GetWorkspaceRoleAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        if (_workspaceRoles.TryGetValue((userId, workspaceId), out var cached))
        {
            return cached;
        }

        return await ReadWorkspaceRoleAsync(userId, workspaceId, cancellationToken);
    }

    public async Task<WorkspaceRole> GetWorkspaceAccessAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var role = await GetWorkspaceRoleAsync(userId, workspaceId, cancellationToken);
        if (role != WorkspaceRole.None)
        {
            return role;
        }

        if (!_countingShares.TryGetValue((userId, workspaceId), out var counts))
        {
            counts = await db.Database
                .SqlQuery<bool>($"""SELECT EXISTS (SELECT 1 FROM counting_shares({userId}, {workspaceId})) AS "Value" """)
                .SingleAsync(cancellationToken);
            _countingShares[(userId, workspaceId)] = counts;
        }

        return counts ? WorkspaceRole.Viewer : WorkspaceRole.None;
    }

    public async Task<WorkspaceRole> LockWorkspaceRoleAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Locking a workspace role requires a transaction.");
        }

        var locked = await db.WorkspaceMembers.Where(m => m.UserId == userId && m.WorkspaceId == workspaceId)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, m => m.Role), cancellationToken);
        foreach (var key in _pageRoles.Keys.Where(k => k.User == userId).ToList())
        {
            _pageRoles.Remove(key);
        }

        return locked == 0
            ? _workspaceRoles[(userId, workspaceId)] = WorkspaceRole.None
            : await ReadWorkspaceRoleAsync(userId, workspaceId, cancellationToken);
    }

    private async Task<WorkspaceRole> ReadWorkspaceRoleAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken)
    {
        var role = await db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.UserId == userId && m.WorkspaceId == workspaceId)
            .Select(m => (WorkspaceRole?)m.Role)
            .SingleOrDefaultAsync(cancellationToken) ?? WorkspaceRole.None;
        return _workspaceRoles[(userId, workspaceId)] = role;
    }

    public async Task<WorkspaceRole> GetPageRoleAsync(Guid userId, Guid pageId, CancellationToken cancellationToken = default)
    {
        if (_pageRoles.TryGetValue((userId, pageId), out var cached))
        {
            return cached;
        }

        if (await GetPageWorkspaceAsync(pageId, cancellationToken) is not { } workspaceId)
        {
            return _pageRoles[(userId, pageId)] = WorkspaceRole.None;
        }

        var role = await GetWorkspaceRoleAsync(userId, workspaceId, cancellationToken);

        // A share gives viewer or editor, so it can raise only a viewer or someone who is not a member, and only someone who
        // has a share in this workspace at all: everyone else is answered without the recursive query.
        if (role < WorkspaceRole.Editor && await HasSharesAsync(userId, workspaceId, cancellationToken))
        {
            role = await ReadPageRoleAsync(userId, pageId, cancellationToken);
        }

        return _pageRoles[(userId, pageId)] = role;
    }

    public async Task<WorkspaceRole> GetPlaceRoleAsync(Guid userId, Guid workspaceId, Guid? parentId, CancellationToken cancellationToken = default)
    {
        var role = await GetWorkspaceRoleAsync(userId, workspaceId, cancellationToken);

        // An editor of the workspace may change any place in it. A parent of another workspace gives nothing here: a role
        // on it must not open this workspace's tree (the tree refuses that parent for those who get past this).
        return parentId is { } parent && role < WorkspaceRole.Editor
               && await GetPageWorkspaceAsync(parent, cancellationToken) == workspaceId
            ? await GetPageRoleAsync(userId, parent, cancellationToken)
            : role;
    }

    public async Task<WorkspaceRole> LockPageRoleAsync(Guid userId, Guid pageId, CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Locking a page role requires a transaction.");
        }

        // Not from the cache: what was read before the locks may have changed.
        var workspaceId = await db.Pages.AsNoTracking()
            .Where(p => p.Id == pageId)
            .Select(p => (Guid?)p.WorkspaceId)
            .SingleOrDefaultAsync(cancellationToken);
        _pageWorkspaces[pageId] = workspaceId;
        if (workspaceId is null)
        {
            return _pageRoles[(userId, pageId)] = WorkspaceRole.None;
        }

        // The person's shares on the page and above it, then the memberships the role rests on: theirs and the creators'.
        var creators = await db.Database.SqlQuery<Guid>($"""
            WITH RECURSIVE chain AS (
                SELECT id, parent_id FROM pages WHERE id = {pageId}
              UNION
                SELECT p.id, p.parent_id FROM pages p JOIN chain c ON p.id = c.parent_id
            )
            SELECT s.created_by_id AS "Value"
            FROM page_shares s JOIN chain c ON s.page_id = c.id
            WHERE s.user_id = {userId}
            FOR SHARE OF s
            """).ToListAsync(cancellationToken);
        var members = creators.Append(userId).Distinct().ToArray();
        await db.Database.SqlQuery<Guid>($"""
            SELECT user_id AS "Value" FROM workspace_members
            WHERE workspace_id = {workspaceId.Value} AND user_id = ANY({members})
            FOR SHARE
            """).ToListAsync(cancellationToken);

        var role = await ReadPageRoleAsync(userId, pageId, cancellationToken);
        _workspaceRoles.Remove((userId, workspaceId.Value));
        _shares.Remove((userId, workspaceId.Value));
        return _pageRoles[(userId, pageId)] = role;
    }

    private async Task<Guid?> GetPageWorkspaceAsync(Guid pageId, CancellationToken cancellationToken)
    {
        if (!_pageWorkspaces.TryGetValue(pageId, out var workspaceId))
        {
            workspaceId = await db.Pages.AsNoTracking()
                .Where(p => p.Id == pageId)
                .Select(p => (Guid?)p.WorkspaceId)
                .SingleOrDefaultAsync(cancellationToken);
            _pageWorkspaces[pageId] = workspaceId;
        }

        return workspaceId;
    }

    private async Task<bool> HasSharesAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken)
    {
        if (!_shares.TryGetValue((userId, workspaceId), out var has))
        {
            has = await db.PageShares.AsNoTracking().AnyAsync(s => s.UserId == userId && s.Page!.WorkspaceId == workspaceId, cancellationToken);
            _shares[(userId, workspaceId)] = has;
        }

        return has;
    }

    /// <summary>The SQL function <c>page_role</c> (migration AddPageShares): one recursive query.</summary>
    private async Task<WorkspaceRole> ReadPageRoleAsync(Guid userId, Guid pageId, CancellationToken cancellationToken) =>
        (WorkspaceRole)await db.Database.SqlQuery<int>($"""SELECT page_role({userId}, {pageId}) AS "Value" """)
            .SingleAsync(cancellationToken);

    public async Task<WorkspaceRole> GetAttachmentRoleAsync(Guid userId, Guid attachmentId, CancellationToken cancellationToken = default)
    {
        if (!_attachmentPages.TryGetValue(attachmentId, out var pageId))
        {
            pageId = await db.Attachments.AsNoTracking()
                .Where(a => a.Id == attachmentId)
                .Select(a => (Guid?)a.PageId)
                .SingleOrDefaultAsync(cancellationToken);
            _attachmentPages[attachmentId] = pageId;
        }

        return pageId is { } id ? await GetPageRoleAsync(userId, id, cancellationToken) : WorkspaceRole.None;
    }

    public async Task<WorkspaceRole> GetImportRoleAsync(Guid userId, Guid importId, CancellationToken cancellationToken = default)
    {
        var workspaceId = await db.Imports.AsNoTracking()
            .Where(i => i.Id == importId && i.UserId == userId)
            .Select(i => (Guid?)i.WorkspaceId)
            .SingleOrDefaultAsync(cancellationToken);
        return workspaceId is { } id ? await GetWorkspaceRoleAsync(userId, id, cancellationToken) : WorkspaceRole.None;
    }

    public async Task<bool> IsAdminAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (!_admins.TryGetValue(userId, out var isAdmin))
        {
            // Read from the database on purpose: taking the flag away works at once, not when a session ends.
            isAdmin = await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsAdmin, cancellationToken);
            _admins[userId] = isAdmin;
        }

        return isAdmin;
    }
}

/// <summary>The names of the authorisation policies. Every endpoint uses one of them, or is reviewed as anonymous.</summary>
public static class Policies
{
    public const string SignedIn = "signed-in";
    public const string Admin = "admin";

    /// <summary>
    /// Someone who opened the share link in the route (<c>{linkId}</c>) and still holds its session (run 2.4): no account, and
    /// nothing outside <c>/api/links/{linkId}</c>. The role on a page is asked next, by <c>RequireLinkRole</c>.
    /// </summary>
    public const string LinkGuest = "link-guest";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { SignedIn, Admin, LinkGuest };

    public static IServiceCollection AddInkpactPolicies(this IServiceCollection services)
    {
        services.AddScoped<IPermissionService, PermissionService>();
        services.AddSingleton<IAuthorizationHandler, AdminHandler>();
        services.AddSingleton<IAuthorizationHandler, Inkpact.Api.ShareLinks.LinkGuestHandler>();
        services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, Inkpact.Api.ShareLinks.LinkAuthorizationResultHandler>();
        services.AddAuthorizationBuilder()
            // Anything that names no policy at all is denied to anonymous callers.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(SignedIn, policy => policy.RequireAuthenticatedUser())
            .AddPolicy(Admin, policy => policy.RequireAuthenticatedUser().AddRequirements(new AdminRequirement()))
            .AddPolicy(LinkGuest, policy => policy.AddRequirements(new Inkpact.Api.ShareLinks.LinkGuestRequirement()));
        return services;
    }
}

public sealed class AdminRequirement : IAuthorizationRequirement;

public sealed class AdminHandler : AuthorizationHandler<AdminRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminRequirement requirement)
    {
        if (context.Resource is HttpContext http
            && Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            && await http.RequestServices.GetRequiredService<IPermissionService>().IsAdminAsync(userId, http.RequestAborted))
        {
            context.Succeed(requirement);
        }
    }
}
