namespace Inkpact.Api.Export;

/// <summary>From the <c>Export</c> configuration section.</summary>
public sealed class ExportOptions
{
    public const string SectionName = "Export";

    /// <summary>How many exports may run at the same time on the whole server; at least 1.</summary>
    public int MaxAtOnce { get; set; } = 3;
}

/// <summary>
/// The exports that run (run 2.9c). Each reads every page through the Yjs sidecar, which compaction and the history need too, so there
/// are only so many at once, and one for each person. Nobody waits in a line: whoever finds no place tries again. In memory, as only
/// this process makes them.
/// </summary>
public sealed class ExportSlots(ExportOptions options)
{
    private readonly Lock _lock = new();
    /// <summary>The workspace that each person is exporting.</summary>
    private readonly Dictionary<Guid, Guid> _running = [];

    public bool IsFree(Guid userId)
    {
        lock (_lock)
        {
            return HasRoomFor(userId);
        }
    }

    /// <summary>
    /// Whether an export of this person is being made, of this workspace or of any. Deleting what it reads would cut it off, and it is
    /// often made because of that.
    /// </summary>
    public bool IsExporting(Guid userId, Guid? workspaceId = null)
    {
        lock (_lock)
        {
            return _running.TryGetValue(userId, out var running) && (workspaceId is null || workspaceId == running);
        }
    }

    /// <summary>A place for this person's export, free again when it is disposed; null when there is none.</summary>
    public IDisposable? TryTake(Guid userId, Guid workspaceId)
    {
        lock (_lock)
        {
            if (!HasRoomFor(userId))
            {
                return null;
            }

            _running.Add(userId, workspaceId);
            return new Slot(this, userId);
        }
    }

    private bool HasRoomFor(Guid userId) => _running.Count < options.MaxAtOnce && !_running.ContainsKey(userId);

    private sealed class Slot(ExportSlots slots, Guid userId) : IDisposable
    {
        private bool _free;

        public void Dispose()
        {
            lock (slots._lock)
            {
                if (!_free)
                {
                    _free = true;
                    slots._running.Remove(userId);
                }
            }
        }
    }
}
