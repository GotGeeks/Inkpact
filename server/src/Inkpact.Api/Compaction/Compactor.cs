using System.Data.Common;
using System.Diagnostics;
using Inkpact.Api.Account;
using Inkpact.Api.Attachments;
using Inkpact.Api.Crdt;
using Inkpact.Api.Links;
using Inkpact.Api.Metrics;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Compaction;

public enum CompactionResult
{
    Compacted,

    /// <summary>Another compaction of this page holds the lock; the worker picks the page up again later.</summary>
    Skipped,

    /// <summary>No live updates: the page is already compacted, so running again changes nothing.</summary>
    NothingToDo,

    /// <summary>The sidecar cannot answer right now. Nothing was changed.</summary>
    Unavailable,

    /// <summary>The page's updates do not decode, or the merge did not verify. Nothing was changed.</summary>
    Failed,

    /// <summary>
    /// One or more updates were not Yjs updates and were set aside in the archive (run 2.2b), and there was nothing left to fold. A call
    /// that set some aside and then folded the rest is <see cref="Compacted"/>.
    /// </summary>
    Refused,
}

/// <summary>The merged snapshot differs from an independent replay; nothing is committed.</summary>
public sealed class CompactionVerificationException(string message) : Exception(message);

/// <summary>
/// Folds a page's live updates into its snapshot, with every guarantee in the architecture's "Compaction guarantees":
/// one transaction, an advisory lock per page, a watermark, verified against a replay, and the merged updates archived
/// instead of deleted. Disposing the transaction without committing rolls everything back, so every early exit and
/// every crash leaves no trace.
/// An update that is not a Yjs update is the one thing it changes without folding: the row goes to the archive marked as refused,
/// with an audit row, in a transaction of its own, and the compaction starts again without it (run 2.2b).
/// </summary>
public sealed class Compactor(
    IDbContextFactory<InkpactDbContext> dbFactory,
    IYjsCodec codec,
    ICompactionHooks hooks,
    CompactionFailures failures,
    CompactionOptions options,
    TimeProvider time,
    ServerMetrics metrics,
    ILogger<Compactor> logger)
{
    /// <summary>
    /// The first key of the advisory lock; the second is <c>hashtext(page id)</c>. Fixed, so it never meets another use of the
    /// locks. Internal for the tests that hold a page as a running compaction does.
    /// </summary>
    internal const int LockClass = 0x434F4D50;

    /// <summary>The most passes of one call: one that sets the bad updates aside, and one that folds the rest, with one to spare.</summary>
    private const int MaxPasses = 3;

    /// <summary>
    /// Takes the page's compaction lock for the current transaction of <paramref name="db"/>, if nobody has it. Whoever writes
    /// what a compaction writes (the link index's job does) takes it too, so that the two never write one page at once.
    /// </summary>
    internal static Task<bool> TryLockPageAsync(InkpactDbContext db, Guid pageId, CancellationToken cancellationToken) =>
        db.Database
            .SqlQuery<bool>($"select pg_try_advisory_xact_lock({LockClass}, hashtext({pageId.ToString()})) as \"Value\"")
            .SingleAsync(cancellationToken);

    /// <summary>
    /// Keeps the page from being deleted for good (run 2.9b) until the current transaction of <paramref name="db"/> ends; false when
    /// it is gone. Before the first write of anything that belongs to the page: a deletion holds the page and then wants what
    /// belongs to it, so the other order would have the two wait for each other. It waits for a deletion that is under way, and for
    /// nothing else that lasts: a rename or a move does not take this from the page.
    /// </summary>
    internal static async Task<bool> HoldPageAsync(InkpactDbContext db, Guid pageId, CancellationToken cancellationToken) =>
        (await db.Database
            .SqlQuery<Guid>($"select id as \"Value\" from pages where id = {pageId} for key share")
            .ToListAsync(cancellationToken)).Count == 1;

    public async Task<CompactionResult> CompactAsync(Guid pageId, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await CompactOrSayWhyAsync(pageId, cancellationToken);
            metrics.Compaction(result, started);
            return result;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            metrics.Compaction(CompactionResult.Failed, started);
            throw;
        }
    }

    private async Task<CompactionResult> CompactOrSayWhyAsync(Guid pageId, CancellationToken cancellationToken)
    {
        try
        {
            var result = await CompactInPassesAsync(pageId, cancellationToken);
            if (result is CompactionResult.Compacted or CompactionResult.Refused or CompactionResult.NothingToDo)
            {
                failures.Cleared(pageId);
            }

            return result;
        }
        catch (YjsUnavailableException ex)
        {
            logger.LogDebug(ex, "Compaction of page {PageId} waits: the Yjs sidecar is not available", pageId);
            if (!ex.NotRunning)
            {
                failures.Failed(pageId, certain: false);
            }

            return CompactionResult.Unavailable;
        }
        catch (YjsRejectedException ex)
        {
            logger.LogError(ex, "Compaction of page {PageId} failed: Yjs cannot decode one of its updates", pageId);
            failures.Failed(pageId, certain: true);
            return CompactionResult.Failed;
        }
        catch (CompactionVerificationException ex)
        {
            logger.LogError(ex, "Compaction of page {PageId} aborted: the merged snapshot does not verify", pageId);
            failures.Failed(pageId, certain: true);
            return CompactionResult.Failed;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            failures.Failed(pageId, certain: !IsTransient(ex));
            throw;
        }
    }

    private async Task<CompactionResult> CompactInPassesAsync(Guid pageId, CancellationToken cancellationToken)
    {
        // The sidecar names every bad update at once, so one pass sets them all aside and the next folds the rest. A third pass
        // would mean the sidecar found a bad update that it did not name: the page is left for the next round.
        var refused = false;
        for (var pass = 0; pass < MaxPasses; pass++)
        {
            var result = await CompactCoreAsync(pageId, cancellationToken);
            if (result != CompactionResult.Refused)
            {
                // Setting updates aside was the work of this call when it found nothing more to do.
                return refused && (result is CompactionResult.NothingToDo or CompactionResult.Skipped)
                    ? CompactionResult.Refused
                    : result;
            }

            refused = true;
        }

        return CompactionResult.Refused;
    }

    /// <summary>A failure of the database that may be gone next time, however deep EF wrapped it: a lost connection, a timeout.</summary>
    internal static bool IsTransient(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is DbException { IsTransient: true })
            {
                return true;
            }
        }

        return false;
    }

    private async Task<CompactionResult> CompactCoreAsync(Guid pageId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await hooks.AfterStageAsync(pageId, CompactionStage.Begun, cancellationToken);

        // Held until this transaction ends. A second compaction of the page does not wait, it skips. Two pages whose ids
        // hash alike only cause a skip.
        if (!await TryLockPageAsync(db, pageId, cancellationToken))
        {
            return CompactionResult.Skipped;
        }

        if (!await HoldPageAsync(db, pageId, cancellationToken))
        {
            return CompactionResult.NothingToDo;
        }

        await hooks.AfterStageAsync(pageId, CompactionStage.Locked, cancellationToken);

        // For update: the purge changes this row too, so it waits for us and cannot shorten the archive between our
        // reading history_complete and reading the archive.
        var snapshot = (await db.PageSnapshots
            .FromSql($"select * from page_snapshots where page_id = {pageId} for update")
            .ToListAsync(cancellationToken)).SingleOrDefault();
        var batch = await db.PageUpdates.AsNoTracking()
            .Where(u => u.PageId == pageId)
            .OrderBy(u => u.Seq)
            .Take(options.MaxUpdatesPerCompaction)
            .ToListAsync(cancellationToken);
        await hooks.AfterStageAsync(pageId, CompactionStage.Read, cancellationToken);

        if (batch.Count == 0)
        {
            return CompactionResult.NothingToDo;
        }

        IReadOnlyList<byte[]> inputs = snapshot is null ? batch.Select(u => u.Data).ToList() : [snapshot.State, .. batch.Select(u => u.Data)];
        YjsCompaction merged;
        try
        {
            merged = await codec.CompactAsync(inputs, cancellationToken);
        }
        catch (YjsBadUpdateException ex) when (ex.Indexes.All(i => i >= (snapshot is null ? 0 : 1) && i - (snapshot is null ? 0 : 1) < batch.Count))
        {
            // Not Yjs updates. A snapshot that does not apply is not this: it is the server's own output, so it is a bug and falls
            // through to Failed below.
            var offset = snapshot is null ? 0 : 1;
            foreach (var index in ex.Indexes.Distinct())
            {
                await SetAsideAsync(db, pageId, batch[index - offset], cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return CompactionResult.Refused;
        }

        await hooks.AfterStageAsync(pageId, CompactionStage.Merged, cancellationToken);

        var version = (snapshot?.Version ?? 0) + 1;
        await VerifyAsync(db, pageId, snapshot, version, batch, merged, cancellationToken);
        await hooks.AfterStageAsync(pageId, CompactionStage.Verified, cancellationToken);

        // Exactly the rows that were read go. A row that was appended after the read stays live, and so does one with a
        // lower seq that commits late (seq is a sequence, so commit order can differ from seq order). Deleting
        // "seq <= watermark" would lose such a row. The watermark itself never moves back.
        var now = time.GetUtcNow();
        var watermark = Math.Max(snapshot?.Watermark ?? 0, batch[^1].Seq);
        if (snapshot is null)
        {
            snapshot = new PageSnapshot { PageId = pageId };
            db.PageSnapshots.Add(snapshot);
        }

        snapshot.State = merged.State;
        snapshot.StateVector = merged.StateVector;
        snapshot.Watermark = watermark;
        snapshot.Version = version;
        snapshot.UpdateCount += batch.Count;
        snapshot.UpdatedAt = now;
        snapshot.FilesRead = true;
        await db.SaveChangesAsync(cancellationToken);
        await hooks.AfterStageAsync(pageId, CompactionStage.SnapshotWritten, cancellationToken);

        // Read a while ago: an account that was deleted since (run 2.9c) is nobody.
        var existing = await AccountDeletion.HoldAsync(db, batch.Select(u => u.UserId), cancellationToken);
        db.ArchivedPageUpdates.AddRange(batch.Select(u => new ArchivedPageUpdate
        {
            Seq = u.Seq,
            PageId = u.PageId,
            Data = u.Data,
            UserId = u.UserId is { } id && existing.Contains(id) ? id : null,
            CreatedAt = u.CreatedAt,
            ArchivedAt = now,
        }));
        await db.SaveChangesAsync(cancellationToken);
        await hooks.AfterStageAsync(pageId, CompactionStage.Archived, cancellationToken);

        var seqs = batch.Select(u => u.Seq).ToList();
        await db.PageUpdates.Where(u => u.PageId == pageId && seqs.Contains(u.Seq)).ExecuteDeleteAsync(cancellationToken);
        await hooks.AfterStageAsync(pageId, CompactionStage.Deleted, cancellationToken);

        // The text only; the page's version and updated_at belong to its title and its place in the tree. Postgres text
        // cannot hold a NUL character, which a document can. Only when it changed: writing it makes Postgres build the page's
        // search vector again, which costs what the page is long.
        var text = merged.Text.Replace("\0", "");
        await db.Pages.Where(p => p.Id == pageId && p.ContentText != text)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.ContentText, text), cancellationToken);
        await hooks.AfterStageAsync(pageId, CompactionStage.TextWritten, cancellationToken);

        // The links of what was merged, in the same transaction: the index (run B.1) is never ahead of or behind the snapshot.
        // A page with more live updates than one batch folds in rounds, and is indexed as far as each round has got.
        await LinkIndex.ReplaceAsync(db, pageId, merged.Links, cancellationToken);
        await FilesInUse.ReplaceAsync(db, pageId, merged.State, batch.Select(u => u.Data), cancellationToken);
        await hooks.AfterStageAsync(pageId, CompactionStage.LinksWritten, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation(
            "Compacted page {PageId}: {Count} updates folded into snapshot v{Version} ({Bytes} bytes)",
            pageId, batch.Count, version, merged.State.Length);
        return CompactionResult.Compacted;
    }

    /// <summary>
    /// Takes an update that is not a Yjs update out of the log into the archive, marked as refused, and writes the audit row. In the
    /// transaction the caller holds, under the page's lock; the caller commits.
    /// </summary>
    private async Task SetAsideAsync(InkpactDbContext db, Guid pageId, PageUpdate update, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var workspaceId = await db.Pages.Where(p => p.Id == pageId).Select(p => (Guid?)p.WorkspaceId).SingleOrDefaultAsync(cancellationToken);
        Guid? userId = (await AccountDeletion.HoldAsync(db, [update.UserId], cancellationToken)).Count == 1 ? update.UserId : null;
        db.ArchivedPageUpdates.Add(new ArchivedPageUpdate
        {
            Seq = update.Seq,
            PageId = update.PageId,
            Data = update.Data,
            UserId = userId,
            CreatedAt = update.CreatedAt,
            ArchivedAt = now,
            RefusedAt = now,
        });
        db.AuditEvents.Add(new AuditEvent
        {
            OccurredAt = now,
            Type = AuditEventTypes.UpdateRefused,
            UserId = userId,
            WorkspaceId = workspaceId,
            PageId = pageId,
        });
        await db.SaveChangesAsync(cancellationToken);
        await db.PageUpdates.Where(u => u.PageId == pageId && u.Seq == update.Seq).ExecuteDeleteAsync(cancellationToken);

        logger.LogWarning(
            "Compaction of page {PageId} set update {Seq} aside ({Bytes} bytes, from user {UserId}): it is not a Yjs update",
            pageId, update.Seq, update.Data.Length, update.UserId);
    }

    /// <summary>The merged state must equal a replay of its inputs, and now and then of the page's whole history, or nothing is committed.</summary>
    private async Task VerifyAsync(
        InkpactDbContext db, Guid pageId, PageSnapshot? snapshot, int version, List<PageUpdate> batch, YjsCompaction merged,
        CancellationToken cancellationToken)
    {
        if (!merged.StateFingerprint.AsSpan().SequenceEqual(merged.ReplayFingerprint))
        {
            throw new CompactionVerificationException(
                $"The merged state of page {pageId} differs from a replay of its snapshot and updates "
                + $"({merged.StateFingerprint.Length} and {merged.ReplayFingerprint.Length} bytes of fingerprint)");
        }

        // A wrong earlier snapshot is only caught by replaying every update the page ever had, which costs more the
        // longer the page lives, so it is sampled. Not when the purge has taken part of the history.
        var due = snapshot is { HistoryComplete: true } && version % options.FullHistoryEvery == 0;
        if (!due)
        {
            return;
        }

        // What was refused is in no snapshot, so it is left out of the replay.
        var archived = await db.ArchivedPageUpdates.AsNoTracking()
            .Where(a => a.PageId == pageId && a.RefusedAt == null)
            .OrderBy(a => a.Seq)
            .Select(a => a.Data)
            .ToListAsync(cancellationToken);
        var history = await codec.FingerprintAsync([.. archived, .. batch.Select(u => u.Data)], cancellationToken);
        if (!merged.StateFingerprint.AsSpan().SequenceEqual(history))
        {
            throw new CompactionVerificationException(
                $"The merged state of page {pageId} differs from a replay of its whole history "
                + $"({merged.StateFingerprint.Length} and {history.Length} bytes of fingerprint)");
        }
    }
}
