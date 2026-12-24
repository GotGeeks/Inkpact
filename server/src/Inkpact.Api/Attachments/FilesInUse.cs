using System.Buffers.Text;
using Inkpact.Api.History;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Attachments;

/// <summary>
/// Which files the content of the pages names (run 2.9b): <c>page_files</c> for what is compacted, <c>page_version_files</c> for the
/// versions, and the updates that wait for a compaction are looked at when it matters.
/// <para>
/// The ids are found in the stored bytes, and the content is not decoded. An id is always written out in full there, and Yjs leaves
/// deleted content out of a compacted state. What this finds too much (an id that someone typed as text, content that waits for an
/// update the page does not have) only keeps a file longer. It cannot find too little, and it needs neither the sidecar nor
/// content that can be read: for something that decides what is deleted, that is the side to be wrong on.
/// </para>
/// </summary>
internal static class FilesInUse
{
    private const int IdLength = 36;

    private const int UpdatesAtOnce = 100;

    internal const int StatesAtOnce = 200;

    internal const long BytesAtOnce = 32 * 1024 * 1024;

    /// <summary>Where the first dash of an id is.</summary>
    private const int FirstDash = 8;

    /// <summary>Every id that is written out in the bytes: of a file, of a page that is linked to, or in the text.</summary>
    internal static HashSet<Guid> IdsIn(ReadOnlySpan<byte> content)
    {
        var ids = new HashSet<Guid>();
        for (var from = FirstDash; from < content.Length;)
        {
            var dash = content[from..].IndexOf((byte)'-');
            if (dash < 0)
            {
                break;
            }

            var start = from + dash - FirstDash;
            if (start + IdLength <= content.Length && Utf8Parser.TryParse(content.Slice(start, IdLength), out Guid id, out var read, 'D') && read == IdLength)
            {
                ids.Add(id);
            }

            from += dash + 1;
        }

        return ids;
    }

    /// <summary>
    /// Makes the files of the page in the index those that its new state names, in the transaction that stores the state. A file that
    /// the state or one of the updates in it names was in use just now, also when it was taken out again since: its time without use
    /// starts over.
    /// </summary>
    internal static async Task ReplaceAsync(
        InkpactDbContext db, Guid pageId, byte[] state, IEnumerable<byte[]> updates, CancellationToken cancellationToken)
    {
        var named = IdsIn(state);
        var files = await db.Attachments.Where(a => named.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken);
        var known = await db.PageFiles.Where(f => f.PageId == pageId).Select(f => f.AttachmentId).ToListAsync(cancellationToken);
        var gone = known.Except(files).ToList();
        if (gone.Count > 0)
        {
            await db.PageFiles.Where(f => f.PageId == pageId && gone.Contains(f.AttachmentId)).ExecuteDeleteAsync(cancellationToken);
        }

        var added = files.Except(known).ToList();
        if (added.Count > 0)
        {
            db.PageFiles.AddRange(added.Select(id => new PageFile { PageId = pageId, AttachmentId = id }));
            await db.SaveChangesAsync(cancellationToken);
        }

        foreach (var update in updates)
        {
            named.UnionWith(IdsIn(update));
        }

        await db.Attachments.Where(a => named.Contains(a.Id) && a.UnusedSince != null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.UnusedSince, (DateTimeOffset?)null), cancellationToken);
    }

    /// <summary>
    /// Puts the files of the states that nobody looked at yet into the index: the snapshots from before run 2.9b, and each new
    /// version. Whoever goes by the index calls this first. In the caller's transaction, or else in one for every batch. Many at
    /// once: right after the update it is everything, and the first person who deletes a page waits for it.
    /// </summary>
    /// <param name="db">The database.</param>
    /// <param name="workspaceId">Only of this workspace, or of all when null. A caller with a transaction has its history lock.</param>
    /// <param name="cancellationToken">Stops it; what was read stays read.</param>
    internal static async Task ReadUnreadAsync(InkpactDbContext db, Guid? workspaceId, CancellationToken cancellationToken)
    {
        var snapshots = await db.PageSnapshots
            .Where(s => !s.FilesRead)
            .Join(db.Pages, s => s.PageId, p => p.Id, (s, p) => new { s.PageId, p.WorkspaceId, Bytes = (long)s.State.Length })
            .Where(s => workspaceId == null || s.WorkspaceId == workspaceId)
            .OrderBy(s => s.PageId)
            .ToListAsync(cancellationToken);
        foreach (var batch in InBatches(snapshots.Select(s => (s.PageId, s.Bytes))))
        {
            await InTransactionAsync(db, () => ReadSnapshotsAsync(db, batch, cancellationToken), cancellationToken);
        }

        var versions = await db.PageVersions
            .Where(v => !v.FilesRead)
            .Join(db.Pages, v => v.PageId, p => p.Id, (v, p) => new { v.Id, p.WorkspaceId, v.PayloadBytes })
            .Where(v => workspaceId == null || v.WorkspaceId == workspaceId)
            .ToListAsync(cancellationToken);
        foreach (var workspace in versions.GroupBy(v => v.WorkspaceId))
        {
            foreach (var batch in InBatches(workspace.Select(v => (v.Id, v.PayloadBytes))))
            {
                await InTransactionAsync(db, () => ReadVersionsAsync(db, workspace.Key, batch, cancellationToken), cancellationToken);
            }
        }
    }

    /// <summary>
    /// The files among <paramref name="ids"/> that an update names which is not compacted yet, with the page of that update, live or
    /// not. Ask this before the index: a compaction in between takes them from here to there.
    /// </summary>
    /// <param name="db">The database.</param>
    /// <param name="ids">The files to look for.</param>
    /// <param name="workspaceId">Only in the pages of this workspace, or of all when null.</param>
    /// <param name="seen">
    /// The updates that were read already for the same files, which are not read again; this adds what it reads. After an import the
    /// log can be hundreds of megabytes, so whoever needs a lock reads it once without. By their numbers and not from the highest
    /// one on: an update can be committed after one with a higher number.
    /// </param>
    /// <param name="cancellationToken">Stops it.</param>
    internal static async Task<List<PageFile>> InUpdatesAsync(
        InkpactDbContext db, IReadOnlySet<Guid> ids, Guid? workspaceId, HashSet<long> seen, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var found = new HashSet<(Guid PageId, Guid AttachmentId)>();
        var waiting = await db.PageUpdates
            .Where(u => workspaceId == null || db.Pages.Any(p => p.Id == u.PageId && p.WorkspaceId == workspaceId))
            .Select(u => u.Seq)
            .ToListAsync(cancellationToken);
        foreach (var seqs in waiting.Where(seq => !seen.Contains(seq)).Chunk(UpdatesAtOnce))
        {
            foreach (var update in await db.PageUpdates.Where(u => seqs.Contains(u.Seq)).Select(u => new { u.PageId, u.Data }).ToListAsync(cancellationToken))
            {
                found.UnionWith(IdsIn(update.Data).Where(ids.Contains).Select(id => (update.PageId, id)));
            }
        }

        // Not before the caller gets the answer: a read that fails halfway has seen nothing.
        seen.UnionWith(waiting);
        return [.. found.Select(f => new PageFile { PageId = f.PageId, AttachmentId = f.AttachmentId })];
    }

    private static async Task InTransactionAsync(InkpactDbContext db, Func<Task> read, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            await read();
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await read();
        await transaction.CommitAsync(cancellationToken);

        // The first time there can be tens of thousands of files, and every save goes through all that is still tracked.
        db.ChangeTracker.Clear();
    }

    /// <summary>So many at once that it is quick, and so few that they fit in memory: one state can be several megabytes.</summary>
    internal static IEnumerable<Guid[]> InBatches(IEnumerable<(Guid Id, long Bytes)> states)
    {
        var batch = new List<Guid>();
        var bytes = 0L;
        foreach (var state in states)
        {
            if (batch.Count > 0 && (batch.Count == StatesAtOnce || bytes + state.Bytes > BytesAtOnce))
            {
                yield return [.. batch];
                batch.Clear();
                bytes = 0;
            }

            batch.Add(state.Id);
            bytes += state.Bytes;
        }

        if (batch.Count > 0)
        {
            yield return [.. batch];
        }
    }

    /// <summary>
    /// The rows of the pages first, in the order a deletion takes them, and then those of the snapshots, as a compaction does. One may
    /// have written a newer state meanwhile, with its files.
    /// </summary>
    private static async Task ReadSnapshotsAsync(InkpactDbContext db, Guid[] pages, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM pages WHERE id = ANY({pages}) ORDER BY id FOR KEY SHARE", cancellationToken);
        var unread = await db.PageSnapshots.Where(s => pages.Contains(s.PageId) && !s.FilesRead).Select(s => s.PageId).ToListAsync(cancellationToken);
        await db.PageSnapshots.Where(s => unread.Contains(s.PageId))
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.FilesRead, true), cancellationToken);
        var states = await db.PageSnapshots.Where(s => unread.Contains(s.PageId)).Select(s => new { s.PageId, s.State }).ToListAsync(cancellationToken);
        var named = states.ToDictionary(s => s.PageId, s => IdsIn(s.State));
        var files = await ExistingAsync(db, named.Values, cancellationToken);
        await db.PageFiles.Where(f => unread.Contains(f.PageId)).ExecuteDeleteAsync(cancellationToken);
        db.PageFiles.AddRange(named.SelectMany(s => s.Value.Where(files.Contains).Select(id => new PageFile { PageId = s.Key, AttachmentId = id })));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Under the history's lock, as everything that makes, changes or removes a version holds it.</summary>
    private static async Task ReadVersionsAsync(InkpactDbContext db, Guid workspaceId, Guid[] versions, CancellationToken cancellationToken)
    {
        await WorkspaceHistoryLock.TryTakeAsync(db, workspaceId, cancellationToken);

        // Those that are still there: the retention or a deletion can have come first.
        var states = await db.PageVersions.Where(v => versions.Contains(v.Id) && !v.FilesRead).Select(v => new { v.Id, v.State }).ToListAsync(cancellationToken);
        var named = states.ToDictionary(v => v.Id, v => IdsIn(v.State));
        var files = await ExistingAsync(db, named.Values, cancellationToken);
        await db.PageVersions.Where(v => named.Keys.Contains(v.Id)).ExecuteUpdateAsync(set => set.SetProperty(v => v.FilesRead, true), cancellationToken);
        db.PageVersionFiles.AddRange(
            named.SelectMany(v => v.Value.Where(files.Contains).Select(id => new PageVersionFile { VersionId = v.Key, AttachmentId = id })));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Which of the ids are files: a page that is linked to is not one.</summary>
    private static async Task<HashSet<Guid>> ExistingAsync(InkpactDbContext db, IEnumerable<HashSet<Guid>> named, CancellationToken cancellationToken)
    {
        var ids = named.SelectMany(n => n).ToHashSet();
        return ids.Count == 0 ? [] : await db.Attachments.Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToHashSetAsync(cancellationToken);
    }
}
