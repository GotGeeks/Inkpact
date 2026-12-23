using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Pages;

/// <summary>What a person may see of a workspace's pages (run 2.3), for the answers that name a page's parent.</summary>
public static class VisiblePages
{
    /// <summary>
    /// Those of <paramref name="pageIds"/> that the person may see: every page of the workspace for a member, and for anyone
    /// else the pages their shares reach (<c>visible_pages</c>, the trash not looked at). A list that names a page's parent
    /// uses it to leave out a parent the person may not know of, so a page shared on its own does not say where it is.
    /// </summary>
    public static async Task<HashSet<Guid>> AmongAsync(
        InkpactDbContext db, Guid userId, Guid workspaceId, IReadOnlyCollection<Guid> pageIds, CancellationToken cancellationToken)
    {
        if (pageIds.Count == 0)
        {
            return [];
        }

        Guid[] ids = [.. pageIds];
        return (await db.Database.SqlQuery<Guid>($"""
            SELECT p.id AS "Value" FROM pages p
            WHERE p.id = ANY({ids}) AND p.workspace_id = {workspaceId}
              AND (EXISTS (SELECT 1 FROM workspace_members m WHERE m.workspace_id = {workspaceId} AND m.user_id = {userId})
                   OR p.id IN (SELECT v.page_id FROM visible_pages({userId}, {workspaceId}) v))
            """).ToListAsync(cancellationToken)).ToHashSet();
    }

    /// <summary>
    /// The same for someone who is not a member, without the pages in the trash (<c>visible_live_pages</c>): a share shows
    /// nothing of those.
    /// </summary>
    public static async Task<HashSet<Guid>> LiveAmongAsync(
        InkpactDbContext db, Guid userId, Guid workspaceId, IReadOnlyCollection<Guid> pageIds, CancellationToken cancellationToken)
    {
        Guid[] ids = [.. pageIds];
        return (await db.Database.SqlQuery<Guid>($"""
            SELECT v.page_id AS "Value" FROM visible_live_pages({userId}, {workspaceId}) v WHERE v.page_id = ANY({ids})
            """).ToListAsync(cancellationToken)).ToHashSet();
    }
}
