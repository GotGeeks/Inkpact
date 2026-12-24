using Inkpact.Api.Attachments;
using Inkpact.Api.Compaction;
using Inkpact.Api.History;
using Inkpact.Api.Import;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inkpact.Api.Pages;

/// <summary>
/// Deletes pages in the trash for good (run 2.9b), for the workspace's owner and for the daily job (<see cref="TrashWorker"/>).
/// Everything below a page goes with it, and everything that belongs to those pages: nothing brings it back.
/// <para>
/// It is one transaction. The tree's lock comes first, as for every tree operation, and only then is it decided what is in the
/// trash: a restore at the same moment wins or loses as a whole. Then the history's lock, and then the pages, whose rows the
/// delete holds before it comes to what belongs to them. Whoever writes something of a page holds that row first too (a compaction
/// through <see cref="Compactor.HoldPageAsync"/>, an update through its insert), so this waits for them, and they find the page gone
/// when they waited for this.
/// </para>
/// <para>
/// A file that was added to one of these pages and that another page names too goes to that page instead (<see cref="KeepUsedFilesAsync"/>).
/// </para>
/// </summary>
public sealed class PageDeletion(
    IDbContextFactory<InkpactDbContext> dbFactory, SyncHub hub, CompactionFailures failures, ILogger<PageDeletion> logger)
{
    /// <summary>
    /// How long one statement may take. A notebook of thousands of pages goes in one: half a notebook is worse than a slow request.
    /// It includes the wait for a compaction that is reading a large page.
    /// </summary>
    internal static readonly TimeSpan StatementTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How often it is tried when the database ends it for a deadlock: a job that works through rows of many pages (the purge of
    /// the archive, a tag that is renamed) can hold one row of these pages and want the next.
    /// </summary>
    internal const int MaxAttempts = 4;

    /// <summary>The pages that are in the trash themselves since before a moment, or since the update that began to empty it.</summary>
    internal static IQueryable<Page> TrashedBefore(InkpactDbContext db, DateTimeOffset before) =>
        db.Pages.AsNoTracking().Where(p => p.DeletedAt <= before && (p.TrashCountsFrom == null || p.TrashCountsFrom <= before));

    /// <summary>
    /// Deletes a page that is in the trash, itself or through what is above it, with everything below it, and says how many pages
    /// went. What <paramref name="audit"/> makes for the workspace is stored with it.
    /// </summary>
    public async Task<TreeResult<int>> DeletePageAsync(Guid pageId, Func<Guid, AuditEvent> audit, CancellationToken cancellationToken)
    {
        Guid? workspaceId;
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            workspaceId = await db.Pages.AsNoTracking().Where(p => p.Id == pageId).Select(p => (Guid?)p.WorkspaceId).SingleOrDefaultAsync(cancellationToken);
        }

        if (workspaceId is not { } workspace)
        {
            return new TreeError(StatusCodes.Status404NotFound, "not_found");
        }

        TreeError? refused = null;
        var deleted = await DeleteAsync(
            workspace,
            async (db, token) =>
            {
                // Both under the lock: it may have been restored, or deleted, since it was looked up.
                refused = !await db.Pages.AnyAsync(p => p.Id == pageId, token) ? new TreeError(StatusCodes.Status404NotFound, "not_found")
                    : !await TreeService.IsInTrashAsync(db, pageId, token) ? new TreeError(StatusCodes.Status409Conflict, "page_not_in_trash")
                    : null;
                return refused is null ? [pageId] : [];
            },
            () => audit(workspace),
            cancellationToken);
        return refused is { } error ? error : deleted;
    }

    /// <summary>Deletes everything in the workspace's trash and says how many pages went. What <paramref name="audit"/> makes is stored with it, unless there was nothing.</summary>
    public Task<int> EmptyTrashAsync(Guid workspaceId, Func<AuditEvent> audit, CancellationToken cancellationToken) =>
        DeleteAsync(
            workspaceId,
            (db, token) => db.Pages.Where(p => p.WorkspaceId == workspaceId && p.DeletedAt != null).Select(p => p.Id).ToListAsync(token),
            audit,
            cancellationToken);

    /// <summary>
    /// Deletes the pages of the workspace that went to the trash before a moment. Each page that was trashed on its own goes on its
    /// own day, also when something above it was trashed later.
    /// </summary>
    internal Task<int> DeleteExpiredAsync(Guid workspaceId, DateTimeOffset before, CancellationToken cancellationToken) =>
        DeleteAsync(
            workspaceId,
            (db, token) => TrashedBefore(db, before).Where(p => p.WorkspaceId == workspaceId).Select(p => p.Id).ToListAsync(token),
            audit: null,
            cancellationToken);

    /// <param name="workspaceId">The workspace.</param>
    /// <param name="choose">The pages to delete with everything below them. Called under the tree's lock; it answers only with pages in the trash.</param>
    /// <param name="audit">Makes a row for the security log, once per attempt.</param>
    /// <param name="cancellationToken">Stops it while nothing is deleted yet.</param>
    private async Task<int> DeleteAsync(
        Guid workspaceId, Func<InkpactDbContext, CancellationToken, Task<List<Guid>>> choose, Func<AuditEvent>? audit, CancellationToken cancellationToken)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            // Before the locks: right after the update this is every page and version of the workspace, and later next to nothing.
            await FilesInUse.ReadUnreadAsync(db, workspaceId, cancellationToken);
        }

        List<Guid> pages;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                pages = await DeleteOnceAsync(workspaceId, choose, audit, cancellationToken);
                break;
            }
            catch (Exception ex) when (attempt < MaxAttempts && IsDeadlock(ex))
            {
                logger.LogInformation("Deleting pages of workspace {WorkspaceId} met another job on the same pages; trying again", workspaceId);
            }
        }

        if (pages.Count == 0)
        {
            return 0;
        }

        logger.LogInformation("Deleted {Count} pages of workspace {WorkspaceId} for good", pages.Count, workspaceId);
        foreach (var pageId in pages)
        {
            failures.Cleared(pageId);
        }

        await hub.RecheckDeletedAsync(pages);
        return pages.Count;
    }

    private async Task<List<Guid>> DeleteOnceAsync(
        Guid workspaceId, Func<InkpactDbContext, CancellationToken, Task<List<Guid>>> choose, Func<AuditEvent>? audit, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(StatementTimeout);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await TreeService.LockWorkspaceAsync(db, workspaceId, cancellationToken))
        {
            return [];
        }

        var chosen = await choose(db, cancellationToken);
        if (chosen.Count == 0)
        {
            // Nothing changed, so the tree's version does not either.
            return [];
        }

        await WorkspaceHistoryLock.TakeAsync(db, workspaceId, cancellationToken);
        var pages = await db.Database.SqlQuery<Guid>($"""
            WITH RECURSIVE below AS (
                SELECT id FROM pages WHERE id = ANY({chosen})
              UNION
                SELECT c.id FROM pages c JOIN below b ON c.parent_id = b.id
            )
            SELECT id AS "Value" FROM below
            """).ToListAsync(cancellationToken);

        // The pages before what belongs to them, as everyone takes them: what follows changes rows of their files.
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM pages WHERE id = ANY({pages}) ORDER BY id FOR UPDATE", cancellationToken);
        await KeepUsedFilesAsync(db, workspaceId, pages, cancellationToken);
        await db.Pages.Where(p => pages.Contains(p.Id)).ExecuteDeleteAsync(cancellationToken);
        await ForgetTitlesAsync(db, workspaceId, pages, cancellationToken);
        if (audit is not null)
        {
            db.AuditEvents.Add(audit());
            await db.SaveChangesAsync(cancellationToken);
        }

        // Not cancelled from here: whoever has one of these pages open has to hear it.
        await transaction.CommitAsync(CancellationToken.None);
        return pages;
    }

    /// <summary>
    /// Content names a file by the id of its row, and that row goes with the page the file was added to. When a page of the workspace
    /// that stays names it as well (copied before run 2.3, or while offline), or a version of one, the row becomes that page's. A
    /// page of another workspace does not get it: that would show the file to people who could not read it.
    /// </summary>
    private static async Task KeepUsedFilesAsync(InkpactDbContext db, Guid workspaceId, List<Guid> pages, CancellationToken cancellationToken)
    {
        var files = await db.Attachments.Where(a => pages.Contains(a.PageId)).Select(a => a.Id).ToHashSetAsync(cancellationToken);
        if (files.Count == 0)
        {
            return;
        }

        var waiting = await FilesInUse.InUpdatesAsync(db, files, workspaceId, [], cancellationToken);
        await FilesInUse.ReadUnreadAsync(db, workspaceId, cancellationToken);
        var stays = db.Pages.Where(p => p.WorkspaceId == workspaceId && !pages.Contains(p.Id)).Select(p => p.Id);
        var inContent = await db.PageFiles.AsNoTracking()
            .Where(f => files.Contains(f.AttachmentId) && stays.Contains(f.PageId))
            .ToListAsync(cancellationToken);
        var inVersions = await db.PageVersionFiles
            .Where(f => files.Contains(f.AttachmentId))
            .Join(db.PageVersions, f => f.VersionId, v => v.Id, (f, v) => new { v.PageId, f.AttachmentId })
            .Where(f => stays.Contains(f.PageId))
            .Distinct()
            .Select(f => new PageFile { PageId = f.PageId, AttachmentId = f.AttachmentId })
            .ToListAsync(cancellationToken);
        var now = inContent.Concat(waiting.Where(f => !pages.Contains(f.PageId))).OrderBy(f => f.PageId);
        var uses = now.Concat(inVersions.OrderBy(f => f.PageId)).ToList();
        if (uses.Count == 0)
        {
            return;
        }

        // One page gets it, as the id is one row: a page that people can open before one in the trash, what a page shows now before what
        // a version of it had, and then the oldest page. The others show it to whoever may read that page, as they did until now.
        var live = await db.Database.SqlQuery<Guid>($"""SELECT page_id AS "Value" FROM live_pages({workspaceId})""").ToHashSetAsync(cancellationToken);
        var heirs = uses.OrderBy(f => live.Contains(f.PageId) ? 0 : 1).DistinctBy(f => f.AttachmentId).GroupBy(f => f.PageId, f => f.AttachmentId);
        foreach (var heir in heirs)
        {
            var kept = heir.ToList();
            // Neither the file of an import nor a copy any more: a page has each of those once.
            await db.Attachments.Where(a => kept.Contains(a.Id)).ExecuteUpdateAsync(
                set => set.SetProperty(a => a.PageId, heir.Key)
                    .SetProperty(a => a.ExternalSourceType, (string?)null)
                    .SetProperty(a => a.ExternalId, (string?)null)
                    .SetProperty(a => a.AdoptedFromId, (Guid?)null),
                cancellationToken);
        }
    }

    /// <summary>
    /// The record of an imported page outlives it, so that the next import knows it was here, but not what it was called: that is in
    /// what the other app had of it, and in the reports of the imports. The report of an import that is running is written by that
    /// import, and is left to it.
    /// </summary>
    private static async Task ForgetTitlesAsync(InkpactDbContext db, Guid workspaceId, List<Guid> pages, CancellationToken cancellationToken)
    {
        var items = db.ImportItems.Where(i => i.WorkspaceId == workspaceId && pages.Contains(i.InkpactId));
        var names = (await items.Select(i => i.ExternalId).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        if (names.Count == 0)
        {
            return;
        }

        await items.ExecuteUpdateAsync(
            set => set.SetProperty(i => i.Base, (string?)null)
                .SetProperty(i => i.StateVector, (byte[]?)null)
                .SetProperty(i => i.PageFingerprint, (byte[]?)null)
                .SetProperty(i => i.PageSeq, (long?)null),
            cancellationToken);
        var ended = db.Imports.Where(i => i.WorkspaceId == workspaceId && (i.State == ImportStates.Completed || i.State == ImportStates.Failed));
        foreach (var id in await ended.Select(i => i.Id).ToListAsync(cancellationToken))
        {
            var report = ImportJson.Read<List<ReportEntry>>(await ended.Where(i => i.Id == id).Select(i => i.Report).SingleAsync(cancellationToken));
            if (!report.Any(e => names.Contains(e.ExternalId)))
            {
                continue;
            }

            // The detail of a reason can be the name of a file.
            var without = ImportJson.Write(report.Select(e =>
                names.Contains(e.ExternalId) ? e with { Title = "", Reasons = [.. e.Reasons.Select(r => r with { Detail = null })] } : e));
            await db.Imports.Where(i => i.Id == id).ExecuteUpdateAsync(set => set.SetProperty(i => i.Report, without), cancellationToken);
        }
    }

    internal static bool IsDeadlock(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected })
            {
                return true;
            }
        }

        return false;
    }
}
