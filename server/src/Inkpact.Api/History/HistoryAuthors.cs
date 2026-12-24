using Inkpact.Api.Account;
using Inkpact.Api.Crdt;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.History;

/// <summary>An update that was in no version when the page was observed: its number, who sent it (nobody: a guest), what it did.</summary>
internal readonly record struct UncapturedUpdate(long Seq, Guid? UserId, YjsEffect Effect);

/// <summary>
/// The updates that were in no version, in order. <paramref name="Known"/> is false when what they did could not be worked out.
/// <paramref name="Waited"/>: before these updates or after them, the page held something that shows nothing until another
/// update comes.
/// </summary>
internal sealed record UncapturedUpdates(IReadOnlyList<UncapturedUpdate> Updates, bool Known, bool Waited);

/// <summary>
/// The updates after a page's cursor, in order, and what the page was made of before them. That is null when it cannot be
/// told, or when there is too much to look into.
/// </summary>
internal sealed record StoredUncaptured(IReadOnlyList<byte[]>? Before, IReadOnlyList<(long Seq, Guid? UserId, byte[] Data)> Updates);

/// <summary>
/// Who wrote what a version holds (run 2.7): worked out from the stored updates when a version is written, and handed on
/// when one is removed. A name is only given for an update that was found; when some were not, the version says that there
/// may be others. Every call is made under the workspace's history lock (<see cref="WorkspaceHistoryLock"/>).
/// </summary>
internal static class HistoryAuthors
{
    /// <summary>
    /// The most bytes of updates that are looked into for one version. More than that is in no version only after the
    /// history was off for long; the version then names nobody and says so.
    /// </summary>
    internal const long MaxBytes = 32 * 1024 * 1024;

    /// <summary>The same for their number.</summary>
    internal const int MaxUpdates = 20_000;

    /// <summary>
    /// The page's updates after its history's cursor, live or archived, and the page before them. Read in the transaction
    /// that read <paramref name="content"/>, so they are the ones that content holds. What the compactor refused is in no content.
    /// </summary>
    internal static async Task<StoredUncaptured> ReadAsync(
        InkpactDbContext db, Guid pageId, PageContent content, CancellationToken cancellationToken)
    {
        var cursor = await db.PageHistoryStates.AsNoTracking()
            .Where(s => s.PageId == pageId)
            .Select(s => new { s.CapturedSeq, s.AuthorsMissing })
            .SingleOrDefaultAsync(cancellationToken) ?? new { CapturedSeq = 0L, AuthorsMissing = false };
        var live = db.PageUpdates.AsNoTracking()
            .Where(u => u.PageId == pageId && u.Seq > cursor.CapturedSeq);
        var archived = db.ArchivedPageUpdates.AsNoTracking()
            .Where(u => u.PageId == pageId && u.Seq > cursor.CapturedSeq && u.RefusedAt == null);
        var bytes = (await live.SumAsync(u => (long?)u.Data.Length, cancellationToken) ?? 0)
            + (await archived.SumAsync(u => (long?)u.Data.Length, cancellationToken) ?? 0);
        if (bytes > MaxBytes || await live.CountAsync(cancellationToken) + await archived.CountAsync(cancellationToken) > MaxUpdates)
        {
            return new(null, []);
        }

        var updates = (await live.Select(u => new { u.Seq, u.UserId, u.Data }).ToListAsync(cancellationToken))
            .Concat(await archived.Select(u => new { u.Seq, u.UserId, u.Data }).ToListAsync(cancellationToken))
            .OrderBy(u => u.Seq)
            .Select(u => (u.Seq, u.UserId, u.Data))
            .ToList();

        // The page itself as it was at the cursor, as long as the compactor has not folded anything later into its snapshot.
        // Better than the version made there: that one may be removed, or miss an update that committed late.
        if (content.Snapshot is null
            || await db.PageSnapshots.AnyAsync(s => s.PageId == pageId && s.Watermark <= cursor.CapturedSeq, cancellationToken))
        {
            var before = await db.PageUpdates.AsNoTracking()
                .Where(u => u.PageId == pageId && u.Seq <= cursor.CapturedSeq)
                .OrderBy(u => u.Seq)
                .Select(u => u.Data)
                .ToListAsync(cancellationToken);
            return new(content.Snapshot is null ? before : [content.Snapshot, .. before], updates);
        }

        if (cursor.AuthorsMissing)
        {
            // The newest version there is may be an older one than the cursor's, or lack what a capture passed over.
            return new(null, []);
        }

        var newest = await db.PageVersions.AsNoTracking()
            .Where(v => v.PageId == pageId)
            .OrderByDescending(v => v.CreatedAt)
            .ThenByDescending(v => v.Id)
            .Select(v => v.State)
            .FirstOrDefaultAsync(cancellationToken);
        return new(newest is null ? [] : [newest], updates);
    }

    /// <summary>
    /// What each update did to the page. An update is not an edit by itself: a client that opens a page sends all of the
    /// page's deletions again, and one that lost its connection can send an edit twice. <paramref name="page"/> is the state
    /// of the page as it was observed.
    /// </summary>
    internal static async Task<UncapturedUpdates> WorkOutAsync(
        IYjsCodec codec, StoredUncaptured stored, byte[] firstParagraph, byte[] page, CancellationToken cancellationToken)
    {
        // Asked of the page itself: what an update waits for can also be missing from what it is compared with.
        var waiting = (await codec.EffectsAsync([page], [], cancellationToken)).Waiting;
        if (stored.Before is null)
        {
            return new([], Known: false, waiting);
        }

        try
        {
            var effects = await codec.EffectsAsync(
                [firstParagraph, .. stored.Before], [.. stored.Updates.Select(u => u.Data)], cancellationToken);
            return new([.. stored.Updates.Select((u, i) => new UncapturedUpdate(u.Seq, u.UserId, effects.Updates[i]))], Known: true, effects.WaitedBefore || waiting);
        }
        catch (YjsRejectedException)
        {
            // The page itself was read, so it is the version before it that cannot be, or too much of the page waits: no
            // reason to keep no more versions.
            return new([], Known: false, waiting);
        }
    }

    /// <summary>
    /// Gives the new versions of one page, oldest first and all of the same content, their authors. The first holds what
    /// changed since the page's newest version until now; the others differ from it in their title only, and who renamed is
    /// <see cref="PageVersion.CreatedBy"/>. Without a new version, <paramref name="cursor"/> remembers what is passed over.
    /// </summary>
    /// <param name="cursor">
    /// The page's cursor as it is under the lock, before it moves. It can be past the one the snapshot was read with, when
    /// another capture committed meanwhile: what that one took is not counted again.
    /// </param>
    /// <param name="db">With the transaction that writes the versions.</param>
    /// <param name="versions">The new versions.</param>
    /// <param name="snapshot">What was observed.</param>
    /// <param name="cancellationToken">Stops it.</param>
    internal static async Task AssignAsync(
        InkpactDbContext db, IReadOnlyList<PageVersion> versions, HistorySnapshot snapshot, PageHistoryState cursor, CancellationToken cancellationToken)
    {
        var uncaptured = snapshot.Uncaptured;
        var found = uncaptured.Updates.Where(u => u.Seq > cursor.CapturedSeq).ToList();
        // Fewer than were added: one committed late, with a number below the cursor, or the archive was purged while the
        // workspace's history was off.
        var allFound = uncaptured.Known && found.Count == snapshot.StoredUpdates - cursor.CapturedUpdates;
        if (versions.Count == 0)
        {
            // Something that shows nothing (yet) and is in no version. The next one holds it too.
            cursor.AuthorsMissing |= !allFound || found.Any(u => u.Effect != YjsEffect.Nothing);
            return;
        }

        foreach (var version in versions)
        {
            version.AuthorsComplete = true;
        }

        // When something is not accounted for, a deletion says nothing about who sent it: it can be someone else's that a
        // client sent along when it opened the page. So can content that waited for another update.
        var accounted = allFound && !cursor.AuthorsMissing;
        // An account was deleted (run 2.9c): up to here nobody can say whether an update without a person was theirs or a guest's.
        bool IsNameless(UncapturedUpdate u) => u.UserId is null && u.Seq <= cursor.DeletedAuthorSeq;
        // What waited before is shown by this version without its sender, and what waits now by a later one.
        versions[0].AuthorsComplete = accounted && !uncaptured.Waited && !found.Any(u => IsNameless(u) && u.Effect != YjsEffect.Nothing);
        cursor.AuthorsMissing = false;
        var authors = found
            .Where(u => u.Effect == YjsEffect.Added || (accounted && u.Effect is YjsEffect.AddedLater or YjsEffect.OnlyDeleted))
            .Where(u => !IsNameless(u))
            .Select(u => u.UserId)
            .Distinct()
            .ToList();
        // One that was deleted since the page was read: a deleted account, and certainly not a guest.
        var existing = await AccountDeletion.HoldAsync(db, authors, cancellationToken);
        db.PageVersionAuthors.AddRange(authors
            .Select(userId => (UserId: userId is { } id && existing.Contains(id) ? userId : null, IsGuest: userId is null))
            .Distinct()
            .Select(author => new PageVersionAuthor { VersionId = versions[0].Id, UserId = author.UserId, IsGuest = author.IsGuest }));
    }

    /// <summary>
    /// Removes versions, and hands their authors to the next newer version of their page that stays. The same rule for
    /// thinning, expiry and the cap: an older version can stay behind because it is protected, so the next newer one is
    /// always the one whose difference grows. Returns how many were removed.
    /// </summary>
    internal static async Task<int> RemoveVersionsAsync(
        InkpactDbContext db, IQueryable<PageVersion> versions, CancellationToken cancellationToken)
    {
        var going = await versions.AsNoTracking()
            .Select(v => new { v.Id, v.PageId, v.CreatedAt, v.AuthorsComplete })
            .ToListAsync(cancellationToken);
        if (going.Count == 0)
        {
            return 0;
        }

        var ids = going.Select(v => v.Id).ToList();
        var heirs = await db.PageVersions.AsNoTracking()
            .Where(v => ids.Contains(v.Id))
            .Select(v => new
            {
                v.Id,
                Heir = db.PageVersions
                    .Where(n => n.PageId == v.PageId && !ids.Contains(n.Id)
                        && (n.CreatedAt > v.CreatedAt || (n.CreatedAt == v.CreatedAt && n.Id.CompareTo(v.Id) > 0)))
                    .OrderBy(n => n.CreatedAt)
                    .ThenBy(n => n.Id)
                    .Select(n => (Guid?)n.Id)
                    .FirstOrDefault(),
            })
            .ToDictionaryAsync(v => v.Id, v => v.Heir, cancellationToken);
        var heirIds = heirs.Values.OfType<Guid>().Distinct().ToList();
        var authors = await db.PageVersionAuthors.AsNoTracking()
            .Where(a => ids.Contains(a.VersionId) || heirIds.Contains(a.VersionId))
            .Select(a => new { a.VersionId, a.UserId, a.IsGuest })
            .ToListAsync(cancellationToken);

        var removed = await versions.Where(v => ids.Contains(v.Id)).ExecuteDeleteAsync(cancellationToken);
        if (removed != going.Count)
        {
            // Their authors would be named on a version that does not hold their edits. The caller's transaction goes back.
            throw new InvalidOperationException("The versions to remove changed under the history lock.");
        }

        var named = authors.Where(a => heirIds.Contains(a.VersionId)).Select(a => (a.VersionId, a.UserId, a.IsGuest)).ToHashSet();
        var authorsOf = authors.ToLookup(a => a.VersionId);
        var incomplete = new HashSet<Guid>();
        var lost = new HashSet<Guid>();
        foreach (var version in going)
        {
            if (heirs[version.Id] is not { } heir)
            {
                if (!version.AuthorsComplete || authorsOf[version.Id].Any())
                {
                    lost.Add(version.PageId);
                }

                continue;
            }

            if (!version.AuthorsComplete)
            {
                incomplete.Add(heir);
            }

            foreach (var author in authorsOf[version.Id])
            {
                if (named.Add((heir, author.UserId, author.IsGuest)))
                {
                    db.PageVersionAuthors.Add(new PageVersionAuthor { VersionId = heir, UserId = author.UserId, IsGuest = author.IsGuest });
                }
            }
        }

        if (incomplete.Count > 0)
        {
            await db.PageVersions
                .Where(v => incomplete.Contains(v.Id))
                .ExecuteUpdateAsync(set => set.SetProperty(v => v.AuthorsComplete, false), cancellationToken);
        }

        if (lost.Count > 0)
        {
            var states = await db.PageHistoryStates.Where(s => lost.Contains(s.PageId)).ToDictionaryAsync(s => s.PageId, cancellationToken);
            foreach (var pageId in lost)
            {
                if (!states.TryGetValue(pageId, out var state))
                {
                    state = new PageHistoryState { PageId = pageId };
                    db.PageHistoryStates.Add(state);
                }

                state.AuthorsMissing = true;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return removed;
    }
}
