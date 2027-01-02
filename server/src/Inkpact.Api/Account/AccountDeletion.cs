using Inkpact.Api.Auth;
using Inkpact.Api.Compaction;
using Inkpact.Api.History;
using Inkpact.Api.Import;
using Inkpact.Api.Pages;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Account;

/// <summary>A workspace of someone whose account goes. <paramref name="Heir"/> owns it afterwards; without one it goes too.</summary>
internal sealed record OwnedWorkspace(Guid Id, Guid? Heir);

/// <summary>
/// Deletes an account for good (run 2.9c), for the person and for the administrator: with every workspace that nobody else is a
/// member of. A workspace with other members stays and gets one of them as its owner. What the person wrote on pages that stay stays
/// too, without their name.
/// <para>
/// It is one transaction, and one at a time on the server, so that nobody gets a workspace while their own account goes. The order
/// of the locks is that of <see cref="WorkspaceDeletion"/>, with the account itself, in a way that keeps others from referring to it,
/// between the members and the workspaces. Whatever was read before that lock is looked at again after it, and when it changed it all
/// starts again.
/// </para>
/// </summary>
public sealed class AccountDeletion(
    IDbContextFactory<InkpactDbContext> dbFactory, WorkspaceDeletion workspaces, SyncHub hub, SessionEvents sessions, ILogger<AccountDeletion> logger)
{
    /// <summary>The key of the advisory lock that lets one deletion of an account run at a time. Different from the others there are.</summary>
    private const int LockClass = 0x41434344;

    /// <summary>What was read before the last lock is no longer so.</summary>
    private sealed class ChangedMeanwhileException() : Exception("Something changed while the account was being deleted.");

    /// <summary>What has to be told after the commit.</summary>
    private sealed record Deleted(List<Guid> Pages, int Workspaces, int HandedOver, List<Guid> Links, List<Guid> Recheck);

    /// <summary>
    /// The workspaces of a person, and who gets each: the editor who has been a member the longest, or else the viewer. Someone who
    /// is blocked only when there is nobody else: nobody could open it, but nothing in it is lost.
    /// </summary>
    internal static Task<List<OwnedWorkspace>> PlanAsync(InkpactDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.Workspaces.AsNoTracking()
            .Where(w => w.OwnerId == userId)
            .OrderBy(w => w.Id)
            .Select(w => new OwnedWorkspace(
                w.Id,
                db.WorkspaceMembers
                    .Where(m => m.WorkspaceId == w.Id && m.UserId != userId)
                    .OrderBy(m => m.User!.BlockedAt != null)
                    .ThenBy(m => m.Role == WorkspaceRole.Viewer)
                    .ThenBy(m => m.CreatedAt)
                    .ThenBy(m => m.UserId)
                    .Select(m => (Guid?)m.UserId)
                    .FirstOrDefault()))
            .ToListAsync(cancellationToken);

    /// <summary>
    /// Deletes the account, unless it is the administrator's, or an import of theirs or in one of the workspaces that go is at work.
    /// The reason why not is the answer, and then nothing has changed.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="confirmed">Whether the account as it is under the lock is still the one that was agreed to; otherwise the answer.</param>
    /// <param name="audit">Makes the row for the security log, of a type, with the person it is about, the address and the workspace.</param>
    /// <param name="cancellationToken">Stops it before the commit.</param>
    public async Task<TreeError?> DeleteAsync(
        Guid userId, Func<User, TreeError?>? confirmed, Func<string, Guid?, string?, Guid?, AuditEvent> audit, CancellationToken cancellationToken)
    {
        TreeResult<Deleted> result;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                result = await DeleteOnceAsync(userId, confirmed, audit, cancellationToken);
                break;
            }
            // A unique violation too: noting that a capture failed makes a page's history row without the history's lock.
            catch (Exception ex) when (attempt < PageDeletion.MaxAttempts && (ex is ChangedMeanwhileException || AuthEndpoints.IsSerializationOrUniqueViolation(ex)))
            {
                logger.LogInformation("Deleting account {UserId} met something else at work on the same rows; trying again", userId);
            }
        }

        if (result.Error is { } error)
        {
            return error;
        }

        var deleted = result.Value!;
        logger.LogInformation(
            "Deleted account {UserId} for good, with {Workspaces} workspaces and {Pages} pages; {HandedOver} workspaces have another owner",
            userId, deleted.Workspaces, deleted.Pages.Count, deleted.HandedOver);

        // As with blocking: their own sockets, and those of the guests of their links.
        sessions.AllSessionsEnded(userId);
        foreach (var link in deleted.Links)
        {
            sessions.LinkEnded(link);
        }

        await workspaces.AnnounceAsync(deleted.Pages);
        // A new owner can write; whoever had a page through a share of this person cannot open it any more.
        foreach (var workspaceId in deleted.Recheck)
        {
            await hub.RecheckWorkspaceAsync(workspaceId);
        }

        return null;
    }

    private async Task<TreeResult<Deleted>> DeleteOnceAsync(
        Guid userId, Func<User, TreeError?>? confirmed, Func<string, Guid?, string?, Guid?, AuditEvent> audit, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(PageDeletion.StatementTimeout);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockClass}, 0)", cancellationToken);
        await WorkspaceDeletion.LockOwnerAsync(db, userId, cancellationToken);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return new TreeError(StatusCodes.Status404NotFound, "account_not_found");
        }

        if (user.IsAdmin)
        {
            return new TreeError(StatusCodes.Status409Conflict, "account_is_admin");
        }

        if (confirmed?.Invoke(user) is { } refused)
        {
            return refused;
        }

        foreach (var workspaceId in await db.Workspaces.Where(w => w.OwnerId == userId).OrderBy(w => w.Id).Select(w => w.Id).ToListAsync(cancellationToken))
        {
            await TreeService.HoldWorkspaceAsync(db, workspaceId, cancellationToken);
        }

        var plan = await PlanAsync(db, userId, cancellationToken);
        var going = plan.Where(w => w.Heir is null).Select(w => w.Id).ToList();
        if (await IsImportingAsync(db, userId, going, cancellationToken))
        {
            return new TreeError(StatusCodes.Status409Conflict, "import_in_progress");
        }

        // The history of every workspace that goes or where it can name them: a version that is being made there may do so.
        var written = await WorkspacesNamedInAsync(db, userId, cancellationToken);
        var histories = going.Union(written).Order().ToList();
        foreach (var workspaceId in histories)
        {
            await WorkspaceHistoryLock.TryTakeAsync(db, workspaceId, cancellationToken);
        }

        var pages = await WorkspaceDeletion.DeletePagesAsync(db, going, cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM page_shares WHERE user_id = {userId} OR created_by_id = {userId} ORDER BY page_id, user_id FOR UPDATE", cancellationToken);
        var staying = plan.Where(w => w.Heir is not null).Select(w => w.Id).ToList();
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM workspace_members WHERE user_id = {userId} OR workspace_id = ANY({staying}) ORDER BY workspace_id, user_id FOR UPDATE", cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM users WHERE id = {userId} FOR UPDATE", cancellationToken);
        await WorkspaceDeletion.LockForGoodAsync(db, going, cancellationToken);

        // From here nothing new can refer to the account, or to a workspace that goes. What came in just before is seen now.
        if (!plan.SequenceEqual(await PlanAsync(db, userId, cancellationToken))
            || (await WorkspacesNamedInAsync(db, userId, cancellationToken)).Except(histories).Any())
        {
            throw new ChangedMeanwhileException();
        }

        if (await IsImportingAsync(db, userId, going, cancellationToken))
        {
            return new TreeError(StatusCodes.Status409Conflict, "import_in_progress");
        }

        var links = await db.LinkShares.Where(l => l.CreatedById == userId && l.RevokedAt == null).Select(l => l.Id).ToListAsync(cancellationToken);
        var recheck = await db.WorkspaceMembers.Where(m => m.UserId == userId).Select(m => m.WorkspaceId)
            .Union(db.PageShares.Where(s => s.CreatedById == userId).Select(s => s.Page!.WorkspaceId))
            .ToListAsync(cancellationToken);

        foreach (var workspaceId in recheck)
        {
            WorkspaceChanges.Note(db, workspaceId, WorkspaceParts.Sharing);
        }

        await MarkNamelessAsync(db, userId, cancellationToken);
        await db.Workspaces.Where(w => going.Contains(w.Id)).ExecuteDeleteAsync(cancellationToken);
        foreach (var (workspaceId, heir) in plan.Where(w => w.Heir is not null).Select(w => (w.Id, w.Heir!.Value)))
        {
            await db.WorkspaceMembers.Where(m => m.WorkspaceId == workspaceId && m.UserId == heir)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Owner), cancellationToken);
            await db.Workspaces.Where(w => w.Id == workspaceId).ExecuteUpdateAsync(set => set.SetProperty(w => w.OwnerId, heir), cancellationToken);
            db.AuditEvents.Add(audit(AuditEventTypes.WorkspaceOwnerChanged, heir, null, workspaceId));
        }

        // Everything else of the account goes, or loses its name, by its foreign key. The count of wrong passwords has none.
        await db.Users.Where(u => u.Id == userId).ExecuteDeleteAsync(cancellationToken);
        var throttleKey = LoginThrottling.KeyFor(user.Email);
        await db.LoginThrottles.Where(t => t.Key == throttleKey).ExecuteDeleteAsync(cancellationToken);
        db.AuditEvents.Add(audit(AuditEventTypes.AccountDeleted, null, user.Email, null));
        await db.SaveChangesAsync(cancellationToken);
        // Not cancelled from here: what is open has to close.
        await transaction.CommitAsync(CancellationToken.None);
        return new Deleted(pages, going.Count, staying.Count, links, [.. recheck.Except(going)]);
    }

    /// <summary>
    /// An import writes its person on every file and change it makes, so one that they started holds the account, wherever it is; and
    /// one of somebody else holds a workspace that goes.
    /// </summary>
    private Task<bool> IsImportingAsync(InkpactDbContext db, Guid userId, List<Guid> going, CancellationToken cancellationToken) =>
        workspaces.IsImportingAsync(db.Imports.Where(i => i.UserId == userId || going.Contains(i.WorkspaceId)), cancellationToken);

    private static IQueryable<WrittenUpdate> WrittenBy(InkpactDbContext db, Guid userId) =>
        db.PageUpdates.Where(u => u.UserId == userId).Select(u => new WrittenUpdate { PageId = u.PageId, Seq = u.Seq })
            .Concat(db.ArchivedPageUpdates.Where(u => u.UserId == userId && u.RefusedAt == null).Select(u => new WrittenUpdate { PageId = u.PageId, Seq = u.Seq }));

    /// <summary>
    /// The workspaces where the history takes their name from one row to another: from an update, from a new title that is in no
    /// version yet, or from a version that is removed to the next one.
    /// </summary>
    private static Task<List<Guid>> WorkspacesNamedInAsync(InkpactDbContext db, Guid userId, CancellationToken cancellationToken) =>
        WrittenBy(db, userId).Select(u => u.PageId)
            .Union(db.PageTitleChanges.Where(c => c.ChangedBy == userId).Select(c => c.PageId))
            .Union(db.PageVersionAuthors.Where(a => a.UserId == userId).Join(db.PageVersions, a => a.VersionId, v => v.Id, (a, v) => v.PageId))
            .Join(db.Pages, id => id, p => p.Id, (id, p) => p.WorkspaceId)
            .Distinct()
            .ToListAsync(cancellationToken);

    /// <summary>
    /// An update without a person is a guest's. The updates of this account that are in no version yet are about to be without one, so
    /// their pages remember how far that goes (<see cref="PageHistoryState.DeletedAuthorSeq"/>). Under the history's lock.
    /// </summary>
    internal static async Task MarkNamelessAsync(InkpactDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var uncaptured = await WrittenBy(db, userId)
            .GroupBy(u => u.PageId)
            .Select(g => new { PageId = g.Key, Seq = g.Max(u => u.Seq) })
            .Where(u => u.Seq > (db.PageHistoryStates.Where(s => s.PageId == u.PageId).Select(s => (long?)s.CapturedSeq).FirstOrDefault() ?? 0))
            .ToListAsync(cancellationToken);
        var pages = uncaptured.Select(u => u.PageId).ToList();
        var states = await db.PageHistoryStates.Where(s => pages.Contains(s.PageId)).ToDictionaryAsync(s => s.PageId, cancellationToken);
        foreach (var page in uncaptured)
        {
            if (!states.TryGetValue(page.PageId, out var state))
            {
                state = new PageHistoryState { PageId = page.PageId };
                db.PageHistoryStates.Add(state);
            }

            state.DeletedAuthorSeq = Math.Max(state.DeletedAuthorSeq ?? 0, page.Seq);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Those of these accounts that still exist, and keep existing until the transaction of <paramref name="db"/> ends. For whoever
    /// writes down who did something that was read earlier: an account that went since then is nobody.
    /// </summary>
    internal static async Task<HashSet<Guid>> HoldAsync(InkpactDbContext db, IEnumerable<Guid?> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.OfType<Guid>().Distinct().ToArray();
        return ids.Length == 0
            ? []
            : [.. await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users WHERE id = ANY({ids}) ORDER BY id FOR KEY SHARE").ToListAsync(cancellationToken)];
    }

    // A class with setters, so that both halves of the union are the same to Entity Framework.
    private sealed class WrittenUpdate
    {
        public Guid PageId { get; set; }

        public long Seq { get; set; }
    }
}
