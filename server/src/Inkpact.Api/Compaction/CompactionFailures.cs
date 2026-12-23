using System.Collections.Concurrent;

namespace Inkpact.Api.Compaction;

/// <summary>A page whose compaction fails: how many times in a row, and since when.</summary>
public sealed record FailingPage(Guid PageId, int Times, DateTimeOffset Since);

/// <summary>
/// The pages whose compaction keeps failing, for the administrator's page (run 2.9). Kept by the <see cref="Compactor"/>, so whoever
/// compacts a page takes it off: the worker, a restore or an import. In memory, as the worker's backoff is: after
/// a restart each is tried again soon, and is back here when it fails.
/// </summary>
public sealed class CompactionFailures(TimeProvider time)
{
    /// <summary>How often in a row a compaction may lose the sidecar or the database half way before that counts as the page's own.</summary>
    internal const int TimesBeforeSuspect = 3;

    private sealed record Entry(int Times, DateTimeOffset Since, bool Certain);

    private readonly ConcurrentDictionary<Guid, Entry> _pages = new();

    /// <summary>The compaction of this page failed.</summary>
    /// <param name="pageId">The page.</param>
    /// <param name="certain">
    /// Whether it is the page that is at fault. False when the sidecar or the database went away meanwhile: that says little about it,
    /// unless it happens every time, as with a page that is too much for the sidecar and takes it down.
    /// </param>
    internal void Failed(Guid pageId, bool certain) =>
        _pages.AddOrUpdate(
            pageId,
            _ => new Entry(1, time.GetUtcNow(), certain),
            (_, entry) => entry with { Times = entry.Times + 1, Certain = entry.Certain || certain });

    /// <summary>The page was compacted, or has nothing left to compact.</summary>
    internal void Cleared(Guid pageId) => _pages.TryRemove(pageId, out _);

    public IReadOnlyList<FailingPage> Current =>
        [.. _pages
            .Where(p => p.Value.Certain || p.Value.Times >= TimesBeforeSuspect)
            .Select(p => new FailingPage(p.Key, p.Value.Times, p.Value.Since))
            .OrderBy(p => p.Since).ThenBy(p => p.PageId)];
}
