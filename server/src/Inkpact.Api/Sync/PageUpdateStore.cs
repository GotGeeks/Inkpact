using System.Data;
using Inkpact.Api.Pages;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Sync;

/// <summary>The page an update is for was deleted for good (run 2.9b), or the account it is from, and the update is not stored.</summary>
public sealed class PageGoneException() : Exception("The page no longer exists.");

/// <summary>The append-only log of a page's Yjs updates. The bytes are stored and returned as they came.</summary>
public sealed class PageUpdateStore(IDbContextFactory<InkpactDbContext> dbFactory, TimeProvider time)
{
    /// <summary>
    /// Appends one update and returns its sequence number. No user: it came from a guest of a share link (run 2.4). It waits for
    /// a deletion of the page, or of the person's account (run 2.9c), that is under way, and then throws <see cref="PageGoneException"/>. In one statement that looks for the
    /// page, and not an insert that fails on the foreign key: that is an error in the log, and here nothing went wrong.
    /// </summary>
    public async Task<long> AppendAsync(Guid pageId, Guid? userId, byte[] data, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        // The page before the person, as a deletion of the account takes them.
        var seqs = await db.Database.SqlQuery<long>($"""
            WITH page AS (SELECT id FROM pages WHERE id = {pageId} FOR KEY SHARE),
            person AS (SELECT id FROM users WHERE id = {userId}::uuid AND EXISTS (SELECT 1 FROM page) FOR KEY SHARE)
            INSERT INTO page_updates (page_id, user_id, data, created_at)
            SELECT id, {userId}::uuid, {data}, {time.GetUtcNow()} FROM page WHERE {userId}::uuid IS NULL OR EXISTS (SELECT 1 FROM person)
            RETURNING seq AS "Value"
            """).ToListAsync(cancellationToken);
        return seqs.Count == 1 ? seqs[0] : throw new PageGoneException();
    }

    /// <summary>Whether this is a folder (run 2.10c), which has no document.</summary>
    public async Task<bool> IsFolderAsync(Guid pageId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await PageKinds.IsFolderAsync(db, pageId, cancellationToken);
    }

    /// <summary>
    /// The page's stored bytes now (its snapshot and its live updates), read in one statement, so a compaction that moves
    /// updates into the snapshot meanwhile cannot make them count twice or not at all.
    /// </summary>
    public async Task<long> StoredBytesAsync(Guid pageId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        // Both sums in one statement, on the page's row: no page (a page removed meanwhile) is 0.
        var bytes = await db.Pages.AsNoTracking()
            .Where(p => p.Id == pageId)
            .Select(p =>
                (db.PageSnapshots.Where(s => s.PageId == pageId).Select(s => (long?)s.State.Length).FirstOrDefault() ?? 0)
                + (db.PageUpdates.Where(u => u.PageId == pageId).Sum(u => (long?)u.Data.Length) ?? 0))
            .SingleOrDefaultAsync(cancellationToken);
        return bytes;
    }

    /// <summary>
    /// The page as stored: its snapshot (if a compaction has made one) and the updates still live. Read in one
    /// repeatable-read transaction, because a compaction moves updates out of the log and into the snapshot in one
    /// transaction, and reading the two separately can miss them in between.
    /// </summary>
    public async Task<PageContent> LoadAsync(Guid pageId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var content = await LoadInTransactionAsync(db, pageId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return content;
    }

    /// <summary>
    /// The same, or null when there is no such page. A page that was never written in has no rows either, so for whoever keeps what
    /// is read here the two must not look alike.
    /// </summary>
    public async Task<PageContent?> FindAsync(Guid pageId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var content = await db.Pages.AnyAsync(p => p.Id == pageId, cancellationToken)
            ? await LoadInTransactionAsync(db, pageId, cancellationToken)
            : null;
        await transaction.CommitAsync(cancellationToken);
        return content;
    }

    /// <summary>Reads all live inputs using the caller's transaction, so related metadata can share the same observation.</summary>
    internal static async Task<PageContent> LoadInTransactionAsync(InkpactDbContext db, Guid pageId, CancellationToken cancellationToken)
    {
        var snapshot = await db.PageSnapshots.AsNoTracking()
            .Where(s => s.PageId == pageId)
            .Select(s => new { s.State, s.Watermark, s.UpdateCount })
            .SingleOrDefaultAsync(cancellationToken);
        // All live rows, not those above the watermark: a row still in the log has not been merged, and rows can commit
        // out of sequence order (see the compactor).
        var rows = await db.PageUpdates.AsNoTracking()
            .Where(u => u.PageId == pageId)
            .OrderBy(u => u.Seq)
            .Select(u => new { u.Seq, u.Data })
            .ToListAsync(cancellationToken);
        var lastSeq = Math.Max(snapshot?.Watermark ?? 0, rows.Count == 0 ? 0 : rows[^1].Seq);
        return new PageContent(snapshot?.State, [.. rows.Select(r => r.Data)], lastSeq) { StoredUpdates = (snapshot?.UpdateCount ?? 0) + rows.Count };
    }
}

/// <summary>
/// A page's snapshot and the live updates after it. <see cref="LastSeq"/> is the sequence number of the last update in
/// either (the snapshot's watermark, or the last live update; 0 when there is neither): an update stored later has a higher
/// one, whether it is still in the log or the compactor has folded it into the snapshot since.
/// </summary>
public sealed record PageContent(byte[]? Snapshot, IReadOnlyList<byte[]> Updates, long LastSeq)
{
    /// <summary>What to hand the codec, or to send a client in log mode: the snapshot first, then the updates.</summary>
    public IReadOnlyList<byte[]> Inputs => Snapshot is null ? Updates : [Snapshot, .. Updates];

    /// <summary>The page's stored bytes: the snapshot and the live updates, what a client in log mode is sent.</summary>
    public long Bytes => (Snapshot?.Length ?? 0) + Updates.Sum(update => (long)update.Length);

    /// <summary>
    /// How many updates the page was ever given: those the snapshot holds and those still live. A compaction leaves it as
    /// it is, and every update stored later raises it, also one whose sequence number is below <see cref="LastSeq"/>
    /// because it committed late. The history's capture tells by it whether a page has something that is in no version.
    /// </summary>
    public long StoredUpdates { get; init; }
}
