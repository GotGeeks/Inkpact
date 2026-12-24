using Inkpact.Api.History;
using Inkpact.Api.Pages;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Attachments;

/// <summary>
/// Takes a file away from a page that has not used it for a while (run 2.9b): a picture that was taken out, or an upload that never
/// got into the text. It goes when no page has named it for <see cref="AttachmentOptions.KeepUnusedDays"/>, on whatever page, and no
/// version that can still be restored does. The stored file is not touched here: when no other page has it, <see cref="StoredFiles"/>
/// finds that out and gives it the same time again.
/// </summary>
public sealed class UnusedAttachments(
    IDbContextFactory<InkpactDbContext> dbFactory, AttachmentOptions options, TimeProvider time, ILogger<UnusedAttachments> logger)
{
    /// <summary>One look: which files no page names, and which of them have waited long enough. Says how many went. Tests call it directly.</summary>
    public async Task<int> RunRoundAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await FilesInUse.ReadUnreadAsync(db, null, cancellationToken);

        // A compaction takes the mark away itself. One that commits while the marks are set can be missed, which the next look puts right.
        var now = time.GetUtcNow();
        await db.Attachments.Where(a => a.UnusedSince != null && db.PageFiles.Any(f => f.AttachmentId == a.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.UnusedSince, (DateTimeOffset?)null), cancellationToken);
        await db.Attachments.Where(a => a.UnusedSince == null && !db.PageFiles.Any(f => f.AttachmentId == a.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.UnusedSince, now), cancellationToken);
        if (options.KeepUnusedDays == 0)
        {
            return 0;
        }

        var before = now.AddDays(-options.KeepUnusedDays);
        var due = await db.Attachments
            .Where(a => a.UnusedSince <= before && !db.PageVersionFiles.Any(f => f.AttachmentId == a.Id))
            .Join(db.Pages, a => a.PageId, p => p.Id, (a, p) => new { a.Id, p.WorkspaceId })
            .ToListAsync(cancellationToken);
        var ids = due.Select(a => a.Id).ToHashSet();
        var seen = new HashSet<long>();
        ids.ExceptWith((await FilesInUse.InUpdatesAsync(db, ids, null, seen, cancellationToken)).Select(f => f.AttachmentId));
        var removed = 0;
        foreach (var (workspaceId, files) in due.Where(a => ids.Contains(a.Id)).GroupBy(a => a.WorkspaceId, a => a.Id).Select(g => (g.Key, g.ToHashSet())))
        {
            try
            {
                // Those named since are few, so the log is only read in full once, and never under a lock.
                removed += await RemoveAsync(workspaceId, files, ids, seen, before, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(ex, "The files that the pages of workspace {WorkspaceId} no longer use could not be removed; the next look tries again", workspaceId);
            }
        }

        if (removed > 0)
        {
            logger.LogInformation("Removed {Count} files from pages that no longer use them", removed);
        }

        return removed;
    }

    /// <summary>
    /// Under the workspace's locks, so that a restore, an import or a deletion of a page finds the files as they are before this, or as
    /// they are after it. A paste into a page takes the mark away (<see cref="AttachmentService.AdoptAsync"/>), which wins or loses as a whole.
    /// </summary>
    private async Task<int> RemoveAsync(
        Guid workspaceId, HashSet<Guid> due, HashSet<Guid> allDue, HashSet<long> seen, DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await TreeService.LockWorkspaceAsync(db, workspaceId, cancellationToken))
        {
            return 0;
        }

        await WorkspaceHistoryLock.TakeAsync(db, workspaceId, cancellationToken);
        // Looked for in what was written since: all that is due, as the next workspace does not read these again.
        allDue.ExceptWith((await FilesInUse.InUpdatesAsync(db, allDue, null, seen, cancellationToken)).Select(f => f.AttachmentId));
        due.IntersectWith(allDue);

        // The versions that were made since the look began.
        await FilesInUse.ReadUnreadAsync(db, workspaceId, cancellationToken);
        var removed = await db.Attachments
            .Where(a => due.Contains(a.Id) && a.UnusedSince <= before
                && !db.PageFiles.Any(f => f.AttachmentId == a.Id) && !db.PageVersionFiles.Any(f => f.AttachmentId == a.Id))
            .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return removed;
    }
}
