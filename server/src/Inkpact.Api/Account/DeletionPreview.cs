using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Account;

/// <summary>A workspace that stays when its owner's account goes, and who gets it.</summary>
public sealed record WorkspaceHandedOver(Guid Id, string Name, string NewOwner);

/// <summary>
/// What goes with someone's own account (run 2.9c): the workspaces nobody else is a member of, all of their pages with those in the
/// trash, and how many of them somebody else can open now; and the workspaces that stay, with their new owner.
/// </summary>
public sealed record AccountDeletionPreview(int Workspaces, int Pages, int SharedPages, IReadOnlyList<WorkspaceHandedOver> HandedOver);

/// <summary>The same for the administrator: only how many, and nothing about which.</summary>
public sealed record PersonDeletionPreview(int Workspaces, int Pages, int SharedPages, int HandedOver);

internal static class DeletionPreview
{
    /// <summary>What would happen now. It is worked out again when the account is deleted, and may have changed by then.</summary>
    internal static async Task<AccountDeletionPreview> OfAsync(InkpactDbContext db, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var plan = await AccountDeletion.PlanAsync(db, userId, cancellationToken);
        var going = plan.Where(w => w.Heir is null).Select(w => w.Id).ToList();
        var pages = db.Pages.Where(p => going.Contains(p.WorkspaceId));
        var shared = await SharedAsync(db, userId, going, now, cancellationToken);

        var staying = plan.Where(w => w.Heir is not null).ToDictionary(w => w.Id, w => w.Heir!.Value);
        var ids = staying.Keys.ToList();
        var heirs = staying.Values.Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => heirs.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        var handedOver = (await db.Workspaces.AsNoTracking()
                .Where(w => ids.Contains(w.Id)).OrderBy(w => w.Name).ThenBy(w => w.CreatedAt).Select(w => new { w.Id, w.Name }).ToListAsync(cancellationToken))
            .Select(w => new WorkspaceHandedOver(w.Id, w.Name, names.GetValueOrDefault(staying[w.Id], "")))
            .ToList();
        return new AccountDeletionPreview(going.Count, await pages.CountAsync(cancellationToken), shared, handedOver);
    }

    /// <summary>
    /// How many live pages of these workspaces somebody else can open: a share or a link reaches everything below its page. Nobody
    /// else is a member there, so only what the owner made still counts, and a link not while they are blocked (<c>link_role</c>).
    /// </summary>
    private static Task<int> SharedAsync(InkpactDbContext db, Guid ownerId, List<Guid> workspaceIds, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<int>($"""
            WITH RECURSIVE below AS (
                SELECT p.id FROM pages p
                WHERE p.workspace_id = ANY({workspaceIds})
                  AND (EXISTS (SELECT 1 FROM page_shares s WHERE s.page_id = p.id AND s.created_by_id = {ownerId})
                    OR EXISTS (
                        SELECT 1 FROM link_shares l JOIN users u ON u.id = l.created_by_id
                        WHERE l.page_id = p.id AND l.created_by_id = {ownerId} AND u.blocked_at IS NULL
                          AND l.revoked_at IS NULL AND (l.expires_at IS NULL OR l.expires_at > {now})))
              UNION
                SELECT child.id FROM pages child JOIN below b ON child.parent_id = b.id
            )
            SELECT count(*)::int AS "Value"
            FROM unnest({workspaceIds}) workspace CROSS JOIN LATERAL live_pages(workspace) live JOIN below b ON b.id = live.page_id
            """).SingleAsync(cancellationToken);
}
