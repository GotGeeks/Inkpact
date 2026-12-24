using Inkpact.Api.Backup;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Attachments;

/// <summary>What one look at the stored files did.</summary>
/// <param name="Removed">How many files are gone.</param>
/// <param name="Bytes">How large they were.</param>
/// <param name="Failed">How many could not be removed.</param>
public sealed record StoredFilesRound(int Removed, long Bytes, int Failed);

/// <summary>
/// The list of the stored files (run 2.9b): the only way to add one, and the only thing that removes one.
/// <para>
/// A file goes when no page has had a row for it for <see cref="AttachmentOptions.KeepUnusedDays"/>. An upload of content that is
/// there already does not write it again, so without a lock it could count on a file that is being removed. Both hold the file's row
/// in the list from before they look at the store until they are done with it. Whoever adds a file takes away the mark that says it
/// is unused, so a file with a mark is on no page: a page only gets a file by adding it, or from another page that has it.
/// </para>
/// </summary>
public sealed class StoredFiles(
    IDbContextFactory<InkpactDbContext> dbFactory,
    IAttachmentStore store,
    AttachmentOptions options,
    DumpFolder dumps,
    TimeProvider time,
    ILogger<StoredFiles> logger)
{
    /// <summary>
    /// A file is not marked in the first day after it was added: an import stores the files of a note some time before it writes
    /// the rows that say which page has them.
    /// </summary>
    internal static readonly TimeSpan JustAdded = TimeSpan.FromDays(1);

    /// <summary>
    /// A mark has the time just before the look for unused files began, and a page can lose a file while that runs. So a dump that
    /// was made shortly after the mark may still name the file.
    /// </summary>
    internal static readonly TimeSpan LookTakes = TimeSpan.FromHours(1);

    private const int BatchSize = 1000;

    /// <summary>
    /// Stores the content, unless it is there already. The caller gives a page a row for it soon after. Throws
    /// <see cref="FileTooLargeException"/> when it is over <paramref name="maxSize"/>; an empty file is not stored. What
    /// <paramref name="refuse"/> throws, once the content is known, leaves nothing in the store.
    /// </summary>
    public async Task<StoredFile> AddAsync(Stream content, long maxSize, CancellationToken cancellationToken = default, Func<StoredFile, Task>? refuse = null)
    {
        // Before the lock: an upload can take minutes.
        using var received = await store.ReceiveAsync(content, maxSize, cancellationToken);
        var file = received.File;
        if (file.Size == 0)
        {
            return file;
        }

        if (refuse is not null)
        {
            await refuse(file);
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO stored_files (sha256, size, added_at) VALUES ({file.Sha256}, {file.Size}, {time.GetUtcNow()})
             ON CONFLICT (sha256) DO UPDATE SET added_at = excluded.added_at, unused_since = NULL
             """,
            cancellationToken);
        await store.KeepAsync(received, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return file;
    }

    /// <summary>One look: what is in the store, what of it no page has, and what of that has waited long enough. Tests call it directly.</summary>
    public async Task<StoredFilesRound> RunRoundAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await ListAsync(db, cancellationToken);
        await MarkAsync(db, cancellationToken);
        if (options.KeepUnusedDays == 0)
        {
            return new StoredFilesRound(0, 0, 0);
        }

        var now = time.GetUtcNow();
        if (Dumps() is not { } made)
        {
            logger.LogWarning("No stored files are removed: the folder of the dumps cannot be read, and one of them could need them");
            return new StoredFilesRound(0, 0, 0);
        }

        var before = now.AddDays(-options.KeepUnusedDays);
        if (OldestThatNeedsFiles(made, now) is { } dump && NeedsSince(dump, now) < before)
        {
            before = NeedsSince(dump, now);
        }

        return await RemoveAsync(db, before, cancellationToken);
    }

    /// <summary>
    /// The dump that keeps the most files: the oldest of those the app makes every day or when it is asked, as each may name what
    /// was in use when it was made. The dumps from before a migration do not count, as they are never removed, and nothing would ever go.
    /// </summary>
    internal static DumpFile? OldestThatNeedsFiles(IReadOnlyList<DumpFile> dumps, DateTimeOffset now) =>
        dumps.Where(d => d.Kind is DumpKinds.Daily or DumpKinds.Manual).MinBy(d => NeedsSince(d, now));

    /// <summary>What became unused after this moment can be in the dump. One from the future was made while the clock was wrong: at any time.</summary>
    internal static DateTimeOffset NeedsSince(DumpFile dump, DateTimeOffset now) => dump.At > now ? DateTimeOffset.MinValue : dump.At - LookTakes;

    /// <summary>
    /// The dumps, or null when they cannot be known. A folder that is not there is made first: that works when there were never any,
    /// and not when the disk it is on is away.
    /// </summary>
    private IReadOnlyList<DumpFile>? Dumps()
    {
        try
        {
            Directory.CreateDirectory(dumps.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return dumps.TryList();
    }

    /// <summary>
    /// Puts what is in the store and not in the list into it: what was there before this run, and what an upload left that was cut
    /// off. A file that was added after the list says it became unused is not unused: the database was put back from a dump, and what
    /// has the file is in a newer one.
    /// </summary>
    private async Task ListAsync(InkpactDbContext db, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        foreach (var files in store.List().Chunk(BatchSize))
        {
            var (hashes, sizes, added) = (files.Select(f => f.Sha256).ToArray(), files.Select(f => f.Size).ToArray(), files.Select(f => f.AddedAt).ToArray());
            await db.Database.ExecuteSqlAsync(
                $"""
                 INSERT INTO stored_files (sha256, size, added_at)
                 SELECT f.sha256, f.size, {now} FROM unnest({hashes}, {sizes}) AS f(sha256, size)
                 ON CONFLICT (sha256) DO NOTHING
                 """,
                cancellationToken);
            await db.Database.ExecuteSqlAsync(
                $"""
                 UPDATE stored_files s SET added_at = {now}, unused_since = NULL
                 FROM unnest({hashes}, {added}) AS f(sha256, added_at)
                 WHERE s.sha256 = f.sha256 AND s.unused_since < f.added_at AND f.added_at <= {now}
                 """,
                cancellationToken);
        }
    }

    private async Task MarkAsync(InkpactDbContext db, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var addedBefore = now - JustAdded;
        await db.StoredFiles.Where(f => f.UnusedSince != null && db.Attachments.Any(a => a.Sha256 == f.Sha256))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.UnusedSince, (DateTimeOffset?)null), cancellationToken);
        await db.StoredFiles.Where(f => f.UnusedSince == null && f.AddedAt <= addedBefore && !db.Attachments.Any(a => a.Sha256 == f.Sha256))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.UnusedSince, now), cancellationToken);
    }

    private async Task<StoredFilesRound> RemoveAsync(InkpactDbContext db, DateTimeOffset before, CancellationToken cancellationToken)
    {
        var (removed, bytes, failed) = (0, 0L, 0);
        var last = "";
        while (true)
        {
            var batch = await db.StoredFiles.AsNoTracking()
                .Where(f => f.UnusedSince <= before && string.Compare(f.Sha256, last) > 0)
                .OrderBy(f => f.Sha256)
                .Select(f => new { f.Sha256, f.Size })
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                break;
            }

            foreach (var file in batch)
            {
                try
                {
                    if (await RemoveOneAsync(db, file.Sha256, before, cancellationToken))
                    {
                        removed++;
                        bytes += file.Size;
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    failed++;
                    logger.LogError(ex, "The stored file {Sha256} could not be removed; the next look tries again", file.Sha256);
                }
            }

            last = batch[^1].Sha256;
        }

        if (removed > 0)
        {
            logger.LogInformation("Removed {Count} stored files that no page has any more, {Bytes} bytes", removed, bytes);
        }

        return new StoredFilesRound(removed, bytes, failed);
    }

    /// <summary>The file goes before its row does: after a crash in between the row is still there, and the next look goes on with it.</summary>
    private async Task<bool> RemoveOneAsync(InkpactDbContext db, string sha256, DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var gone = await db.StoredFiles
            .Where(f => f.Sha256 == sha256 && f.UnusedSince <= before && !db.Attachments.Any(a => a.Sha256 == f.Sha256))
            .ExecuteDeleteAsync(cancellationToken);
        if (gone == 0)
        {
            // Added again since the list was read.
            return false;
        }

        await store.RemoveAsync(sha256, cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
        return true;
    }
}
