using System.Collections.Concurrent;
using System.Threading.Channels;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Sync;

/// <summary>
/// Tells every open socket that a page tree its person can see has changed (<see cref="MessageType.TreeChanged"/>): a to-do that
/// was ticked, a page made, renamed, moved or trashed. The tree itself goes over the REST API; the message only says which
/// version there is now, and a client with an older one reads the tree again.
/// <para>
/// A new socket is told the versions of all its person's trees, so that a change made while it was away, or between the
/// client's read of the tree and the opening of the socket, is not missed.
/// </para>
/// <para>
/// One loop does all of it. Changes that come while it is busy are taken together, so an import, which commits hundreds of
/// times, does not ask the database who may see the workspace for each of them.
/// </para>
/// </summary>
public sealed class TreeAnnouncements : BackgroundService
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly TreeChanges _changes;
    private readonly ILogger<TreeAnnouncements> _logger;

    /// <summary>
    /// The open sockets of signed-in people, each with the workspaces it was told about. Only the loop touches the sets. Who
    /// loses sight of a tree by a change (a shared page that is deleted) is in the set, and is told of that change too.
    /// </summary>
    private readonly ConcurrentDictionary<SyncConnection, HashSet<Guid>> _connections = new();

    private readonly ConcurrentDictionary<SyncConnection, byte> _new = new();
    private readonly ConcurrentDictionary<Guid, byte> _changed = new();
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public TreeAnnouncements(IServiceScopeFactory scopes, TreeChanges changes, ILogger<TreeAnnouncements> logger)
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

    private void OnCommitted(Guid workspaceId)
    {
        _changed.TryAdd(workspaceId, 0);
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
                var workspaces = Take(_changed);
                try
                {
                    await AnnounceAsync(connections, workspaces, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Nearly always the database. Nobody else says it, so it is not given up.
                    _logger.LogWarning(ex, "Announcing {Count} changed page trees failed; trying again", workspaces.Count);
                    foreach (var connection in connections.Where(_connections.ContainsKey))
                    {
                        _new.TryAdd(connection, 0);
                    }

                    foreach (var workspaceId in workspaces)
                    {
                        _changed.TryAdd(workspaceId, 0);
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

    private async Task AnnounceAsync(List<SyncConnection> added, List<Guid> changed, CancellationToken cancellationToken)
    {
        if (added.Count > 0)
        {
            var seen = (await ReadAsync(added, null, cancellationToken)).ToLookup(tree => tree.UserId);
            foreach (var connection in added)
            {
                foreach (var tree in seen[connection.UserId!.Value])
                {
                    Tell(connection, tree.WorkspaceId, tree.Version);
                }
            }
        }

        if (changed.Count == 0 || _connections.IsEmpty)
        {
            return;
        }

        var connections = _connections.ToArray();
        var trees = await ReadAsync(connections.Select(c => c.Key), changed, cancellationToken);
        var versions = trees.ToDictionary(tree => (tree.UserId, tree.WorkspaceId), tree => tree.Version);
        foreach (var (connection, told) in connections)
        {
            foreach (var workspaceId in changed)
            {
                if (versions.TryGetValue((connection.UserId!.Value, workspaceId), out var version))
                {
                    Tell(connection, workspaceId, version);
                }
                else if (told.Remove(workspaceId))
                {
                    // No longer theirs to see: they read it once more and find that out. Without the version, which is no
                    // longer theirs to know either.
                    connection.Enqueue(Frame.EncodeTreeChanged(workspaceId, 0));
                }
            }
        }
    }

    private void Tell(SyncConnection connection, Guid workspaceId, long version)
    {
        if (_connections.TryGetValue(connection, out var told))
        {
            told.Add(workspaceId);
            connection.Enqueue(Frame.EncodeTreeChanged(workspaceId, version));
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
