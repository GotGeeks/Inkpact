using System.Collections.Concurrent;

namespace Inkpact.Api.Compaction;

/// <summary>
/// Pages that something wants compacted at the worker's next round, whether they are due or not and whatever their backoff
/// (run 2.2b): the sync hub asks for a page whose log it could not diff, so that a bad update is set aside within a round and
/// not after the idle wait. In memory, as the backoff is: a restart finds the page by its log anyway.
/// </summary>
public sealed class CompactionRequests
{
    private readonly ConcurrentDictionary<Guid, byte> _pages = new();

    public void Request(Guid pageId) => _pages[pageId] = 0;

    /// <summary>The requested pages, forgotten as they are given out.</summary>
    internal List<Guid> Take()
    {
        var taken = new List<Guid>();
        foreach (var pageId in _pages.Keys)
        {
            if (_pages.TryRemove(pageId, out _))
            {
                taken.Add(pageId);
            }
        }

        return taken;
    }
}
