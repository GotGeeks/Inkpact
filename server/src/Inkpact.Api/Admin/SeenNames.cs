using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Admin;

public sealed record PersonRef(Guid Id, string DisplayName);

/// <summary>A workspace on the administrator's page. <c>Name</c> is null when they cannot see it in the app: then it is "a workspace of" its owner.</summary>
public sealed record WorkspaceRef(Guid Id, string? Name, PersonRef Owner);

/// <summary>A page on the administrator's page. <c>Title</c> is null when they cannot open it in the app.</summary>
public sealed record PageRef(Guid Id, string? Title);

/// <summary>
/// The names on the administrator's page (run 2.9, decision 2): that of a workspace or a page is only given when the
/// administrator could see it in the app too, as a member or through a share. Running the server is no reason to read along.
/// </summary>
internal sealed class SeenNames
{
    private readonly Dictionary<Guid, WorkspaceRef> _workspaces = [];
    private readonly Dictionary<Guid, (Guid WorkspaceId, PageRef Ref)> _pages = [];

    private SeenNames()
    {
    }

    public WorkspaceRef? Workspace(Guid? id) => id is { } known ? _workspaces.GetValueOrDefault(known) : null;

    public PageRef? Page(Guid? id) => id is { } known && _pages.TryGetValue(known, out var page) ? page.Ref : null;

    /// <summary>The workspace the page is in now.</summary>
    public WorkspaceRef? WorkspaceOf(Guid pageId) => _pages.TryGetValue(pageId, out var page) ? _workspaces.GetValueOrDefault(page.WorkspaceId) : null;

    /// <summary>What there is to say about these workspaces and pages, and the workspaces those pages are in.</summary>
    public static async Task<SeenNames> LoadAsync(
        InkpactDbContext db, IPermissionService permissions, Guid administrator,
        IEnumerable<Guid> workspaceIds, IEnumerable<Guid> pageIds, CancellationToken cancellationToken)
    {
        var names = new SeenNames();
        var wantedPages = pageIds.Distinct().ToList();
        var pages = wantedPages.Count == 0
            ? []
            : await db.Pages.AsNoTracking().Where(p => wantedPages.Contains(p.Id))
                .Select(p => new { p.Id, p.WorkspaceId, p.Title })
                .ToListAsync(cancellationToken);
        var wantedWorkspaces = workspaceIds.Concat(pages.Select(p => p.WorkspaceId)).Distinct().ToList();
        if (wantedWorkspaces.Count == 0)
        {
            return names;
        }

        var workspaces = await db.Workspaces.AsNoTracking().Where(w => wantedWorkspaces.Contains(w.Id))
            .Select(w => new { w.Id, w.Name, w.OwnerId, Owner = w.Owner!.DisplayName })
            .ToListAsync(cancellationToken);

        // Where they are a member or have a share, so that the permission service is not asked about everybody else's.
        var near = (await db.WorkspaceMembers.Where(m => m.UserId == administrator).Select(m => m.WorkspaceId)
            .Union(db.PageShares.Where(s => s.UserId == administrator).Select(s => s.Page!.WorkspaceId))
            .ToListAsync(cancellationToken)).ToHashSet();

        foreach (var workspace in workspaces)
        {
            var member = near.Contains(workspace.Id)
                && await permissions.GetWorkspaceRoleAsync(administrator, workspace.Id, cancellationToken) != WorkspaceRole.None;
            var seen = member
                || (near.Contains(workspace.Id)
                    && await permissions.GetWorkspaceAccessAsync(administrator, workspace.Id, cancellationToken) != WorkspaceRole.None);
            names._workspaces[workspace.Id] = new WorkspaceRef(
                workspace.Id, seen ? workspace.Name : null, new PersonRef(workspace.OwnerId, workspace.Owner));

            var inside = pages.Where(p => p.WorkspaceId == workspace.Id).ToList();
            var open = member ? inside.Select(p => p.Id).ToHashSet()
                : seen && inside.Count > 0
                    ? await VisiblePages.LiveAmongAsync(db, administrator, workspace.Id, [.. inside.Select(p => p.Id)], cancellationToken)
                    : [];
            foreach (var page in inside)
            {
                names._pages[page.Id] = (workspace.Id, new PageRef(page.Id, open.Contains(page.Id) ? page.Title : null));
            }
        }

        return names;
    }
}
