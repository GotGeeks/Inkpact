using System.Collections.Concurrent;
using System.Threading.Channels;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Sync;

/// <summary>
/// Tells every open socket of what changed in the workspaces its person can see. A page tree
/// (<see cref="MessageType.TreeChanged"/>): a to-do that was ticked, a page made, renamed, moved or trashed. Or the lists beside
/// it (<see cref="MessageType.ListsChanged"/>): tags, the person's own favorites, and who it is shared with. What changed goes
/// over the REST API, which decides what a person may see; the message only says that there is something to read.
/// <para>
/// A new socket is told the versions of all its person's trees, and which lists changed in the last minute, so that a change
/// made between the client's read and the opening of the socket is not missed. A client whose connection was away reads its
/// lists again by itself.
/// </para>
/// <para>
/// One loop does all of it. Changes that come while it is busy are taken together, so an import, which commits hundreds of
/// times, does not ask the database who may see the workspace for each of them.
/// </para>
/// </summary>
public sealed class ChangeAnnouncements : BackgroundService
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(1);

    /// <summary>How long a change of a list is told to sockets that open after it: far longer than an app takes to start.</summary>
    private static readonly TimeSpan Recent = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly WorkspaceChanges _changes;
    private readonly ILogger<ChangeAnnouncements> _logger;

    /// <summary>
    /// The open sockets of signed-in people, each with the workspaces it was told about. Only the loop touches the sets. Who
    /// loses sight of a tree by a change (a shared page that is deleted) is in the set, and is told of that change too.
    /// </summary>
    private readonly ConcurrentDictionary<SyncConnection, HashSet<Guid>> _connections = new();

    private readonly ConcurrentDictionary<SyncConnection, byte> _new = new();
    private readonly ConcurrentDictionary<WorkspaceChange, byte> _changed = new();

    /// <summary>The last change of each list that was changed lately, by <see cref="Environment.TickCount64"/>. Only the loop touches it.</summary>
    private readonly Dictionary<WorkspaceChange, long> _recent = [];

    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public ChangeAnnouncements(IServiceScopeFactory scopes, WorkspaceChanges changes, ILogger<ChangeAnnouncements> logger)
    {
        _scopes = scopes;
        _changes = changes;
        _logger = logger;
        _changes.Committed += OnCommitted;
    }

    /// <summary>A socket opened. A guest of a share link is not told: they see the link's pages, not a workspace.</summary>
    internal void Add(SyncConnection connection)
    {
        if (connection.UserId is null)
        {
            return;
        }

        _connections.TryAdd(connection, []);
        _new.TryAdd(connection, 0);
        _wake.Writer.TryWrite(true);
    }

    internal void Remove(SyncConnection connection)
    {
        _new.TryRemove(connection, out _);
        _connections.TryRemove(connection, out _);
    }

    private void OnCommitted(WorkspaceChange change)
    {
        _changed.TryAdd(change, 0);
        _wake.Writer.TryWrite(true);
    }

    public override void Dispose()
    {
        _changes.Committed -= OnCommitted;
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await _wake.Reader.WaitToReadAsync(stoppingToken))
            {
                // The wake-up first, then what it is for: what comes after this wakes the loop again.
                _wake.Reader.TryRead(out _);
                var connections = Take(_new);
                var changes = Take(_changed);
                try
                {
                    await AnnounceAsync(connections, changes, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Nearly always the database. Nobody else says it, so it is not given up.
                    _logger.LogWarning(ex, "Announcing {Count} changes of workspaces failed; trying again", changes.Count);
                    foreach (var connection in connections.Where(_connections.ContainsKey))
                    {
                        _new.TryAdd(connection, 0);
                    }

                    foreach (var change in changes)
                    {
                        _changed.TryAdd(change, 0);
                    }

                    await Task.Delay(RetryAfter, stoppingToken);
                    _wake.Writer.TryWrite(true);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The app stops.
        }
    }

    private static List<T> Take<T>(ConcurrentDictionary<T, byte> from) where T : notnull =>
        [.. from.Keys.Where(key => from.TryRemove(key, out _))];

    private async Task AnnounceAsync(List<SyncConnection> added, List<WorkspaceChange> changes, CancellationToken cancellationToken)
    {
        // First, and also when nobody is connected: a socket that opens next may belong to a client that read just before this.
        Remember(changes);
        if (added.Count > 0)
        {
            var seen = (await ReadAsync(added, null, cancellationToken)).ToLookup(tree => tree.UserId);
            foreach (var connection in added)
            {
                foreach (var tree in seen[connection.UserId!.Value])
                {
                    // A tree that never changed has version 0, which would say that it is out of sight.
                    Tell(connection, tree.WorkspaceId, RecentLists(tree.WorkspaceId, tree.UserId) | (tree.Version > 0 ? WorkspaceParts.Tree : 0), tree.Version);
                }

                // A share that was just taken away was perhaps theirs, and its workspace is not among those they see now.
                var sees = seen[connection.UserId!.Value].Select(tree => tree.WorkspaceId).ToHashSet();
                if (_recent.Keys.Any(change => change.Part == WorkspaceParts.Sharing && !sees.Contains(change.WorkspaceId)))
                {
                    connection.Enqueue(Frame.EncodeListsChanged(Guid.Empty, WorkspaceParts.Sharing));
                }
            }
        }

        if (changes.Count == 0 || _connections.IsEmpty)
        {
            return;
        }

        var connections = _connections.ToArray();
        var changed = changes.ToLookup(change => change.WorkspaceId);
        var trees = await ReadAsync(connections.Select(c => c.Key), [.. changed.Select(c => c.Key)], cancellationToken);
        var versions = trees.ToDictionary(tree => (tree.UserId, tree.WorkspaceId), tree => tree.Version);
        foreach (var (connection, told) in connections)
        {
            var person = connection.UserId!.Value;
            foreach (var workspace in changed)
            {
                var forEveryone = Sum(workspace.Where(change => change.UserId is null));
                if (versions.TryGetValue((person, workspace.Key), out var version))
                {
                    Tell(connection, workspace.Key, forEveryone | Sum(workspace.Where(change => change.UserId == person)), version);
                }
                else if (forEveryone != 0 && told.Remove(workspace.Key))
                {
                    // No longer theirs to see: they read it once more and find that out. Without the version, which is no
                    // longer theirs to know either.
                    Send(connection, workspace.Key, forEveryone, 0);
                }
            }
        }
    }

    private const WorkspaceParts Lists = WorkspaceParts.Tags | WorkspaceParts.Favorites | WorkspaceParts.Sharing;

    private void Remember(List<WorkspaceChange> changes)
    {
        var now = Environment.TickCount64;
        foreach (var old in _recent.Where(entry => now - entry.Value > Recent.TotalMilliseconds).Select(entry => entry.Key).ToList())
        {
            _recent.Remove(old);
        }

        foreach (var change in changes.Where(change => change.Part != WorkspaceParts.Tree))
        {
            _recent[change] = now;
        }
    }

    private WorkspaceParts RecentLists(Guid workspaceId, Guid person) =>
        Sum(_recent.Keys.Where(change => change.WorkspaceId == workspaceId && (change.UserId is null || change.UserId == person)));

    private static WorkspaceParts Sum(IEnumerable<WorkspaceChange> changes) =>
        changes.Aggregate(default(WorkspaceParts), (sum, change) => sum | change.Part);

    private void Tell(SyncConnection connection, Guid workspaceId, WorkspaceParts parts, long version)
    {
        if (_connections.TryGetValue(connection, out var told))
        {
            // Also when there is nothing to say: when this goes out of their sight, they are told.
            told.Add(workspaceId);
            Send(connection, workspaceId, parts, version);
        }
    }

    private static void Send(SyncConnection connection, Guid workspaceId, WorkspaceParts parts, long version)
    {
        if (parts.HasFlag(WorkspaceParts.Tree))
        {
            connection.Enqueue(Frame.EncodeTreeChanged(workspaceId, version));
        }

        if ((parts & Lists) is var lists and not 0)
        {
            connection.Enqueue(Frame.EncodeListsChanged(workspaceId, lists));
        }
    }

    /// <summary>
    /// The trees that these people can see something of, as a member or through a share that counts, with their versions: all
    /// of them, or only those of the named workspaces.
    /// </summary>
    private async Task<List<SeenTree>> ReadAsync(
        IEnumerable<SyncConnection> connections, List<Guid>? workspaces, CancellationToken cancellationToken)
    {
        var people = connections.Select(c => c.UserId!.Value).Distinct().ToArray();
        var named = workspaces?.ToArray() ?? [];
        var all = workspaces is null;
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        return await db.Database.SqlQuery<SeenTree>($"""
            SELECT seen.user_id AS "UserId", w.id AS "WorkspaceId", w.tree_version AS "Version"
            FROM (
                SELECT m.user_id, m.workspace_id FROM workspace_members m WHERE m.user_id = ANY({people})
              UNION
                SELECT person, c.workspace_id FROM unnest({people}) AS person CROSS JOIN LATERAL counting_shares(person) c
            ) seen
            JOIN workspaces w ON w.id = seen.workspace_id
            WHERE {all} OR w.id = ANY({named})
            """).ToListAsync(cancellationToken);
    }

    private sealed class SeenTree
    {
        public Guid UserId { get; set; }

        public Guid WorkspaceId { get; set; }

        public long Version { get; set; }
    }
}
