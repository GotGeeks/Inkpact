using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Threading.RateLimiting;
using Inkpact.Api.Auth;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.Metrics;
using Inkpact.Api.Permissions;
using Inkpact.Api.ShareLinks;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Sync;

/// <summary>
/// The pages that have subscribers right now. Everything that changes a page's subscribers, or stores and relays one of
/// its updates, happens under its lock; a page without subscribers is forgotten.
/// </summary>
internal sealed class PageRoom
{
    public SemaphoreSlim Lock { get; } = new(1, 1);

    /// <summary>The connections that receive the page, each with its subscription, which the hub can end or change.</summary>
    public Dictionary<SyncConnection, Subscription> Subscribers { get; } = [];

    public AwarenessCache Awareness { get; } = new();

    /// <summary>Set when the last subscriber left and the room was removed. A subscriber that finds it set starts over.</summary>
    public bool Closed { get; set; }

    /// <summary>
    /// The page's stored bytes as far as the room knows (run B.10): read by a subscribe, grown by every update stored here,
    /// and unknown (null) after a replacement or a store that failed. It is never too low: stored bytes only grow under this
    /// room's lock, and only shrink outside it (a compaction). So it is read again only when it says an update would not fit.
    /// </summary>
    public long? StoredBytes { get; set; }

    public void Broadcast(byte[] message, SyncConnection? except)
    {
        foreach (var subscriber in Subscribers.Keys)
        {
            if (subscriber != except)
            {
                subscriber.Enqueue(message);
            }
        }
    }

    /// <summary>Tells the others that someone came or moved: a guest of a share link gets no names (run 2.7).</summary>
    public void BroadcastPresence(Guid pageId, PresenceChange change, SyncConnection except)
    {
        var forMembers = Frame.Encode(MessageType.Awareness, pageId, change.ForMembers);
        var forGuests = Frame.Encode(MessageType.Awareness, pageId, change.ForGuests);
        foreach (var subscriber in Subscribers.Keys)
        {
            if (subscriber != except)
            {
                subscriber.Enqueue(subscriber.LinkId is null ? forMembers : forGuests);
            }
        }
    }
}

/// <summary>
/// The sync hub: one multiplexed socket per client session, and every frame carries its page id. Yjs updates are
/// opaque: stored in order and relayed, never decoded here. Only the Yjs sidecar decodes them, to answer a subscribe
/// with the diff the client is missing; when it cannot, the subscriber gets the stored log and works out itself what
/// the server lacks. Appending an update never depends on the sidecar.
/// </summary>
public sealed class SyncHub(
    PageUpdateStore store,
    IServiceScopeFactory scopes,
    PostgresTicketStore tickets,
    SessionEvents sessionEvents,
    SyncOptions options,
    ChangeAnnouncements announcements,
    IYjsCodec codec,
    CompactionRequests compactionRequests,
    SidecarOptions sidecarOptions,
    TimeProvider time,
    IHostApplicationLifetime lifetime,
    ServerMetrics metrics,
    ILogger<SyncHub> logger)
{
    private readonly ConcurrentDictionary<Guid, PageRoom> _rooms = new();
    private readonly ConcurrentDictionary<Guid, int> _connectionsPerUser = new();
    private readonly ConcurrentDictionary<SyncConnection, byte> _connections = new();

    /// <summary>Pages that have at least one subscriber.</summary>
    public int OpenPages => _rooms.Count;

    public int OpenConnections => _connections.Count;

    /// <summary>
    /// The connection slots a user holds. A slot is freed after its socket has left <see cref="OpenConnections"/>, once
    /// the endpoint's request is done, so a reconnect waits for this number, not for that one.
    /// </summary>
    public int ConnectionsOf(Guid userId) => _connectionsPerUser.GetValueOrDefault(userId);

    /// <summary>
    /// Stores an update that the server itself made to replace a page's content (the Joplin import replacing a note, a
    /// restored version) and relays it to everyone who has the page open. <paramref name="commit"/> does the storing, in
    /// the caller's own transaction, so that the update and whatever else belongs with it are written together. It runs
    /// under the page's lock, so no client's update is stored meanwhile: what <paramref name="commit"/> reads of the page's
    /// log is the whole log until it returns. It returns false when it decided not to store the update after all; nothing is
    /// relayed then, nor when it throws. A page nobody has open is stored just the same. Returns whether it was published.
    /// <para>
    /// It is relayed as a Sync, not as an Update: <paramref name="stateVector"/> is the page's state vector right after the
    /// replacement, and a client checks every Sync for changes of its own that the server does not have and that the Sync
    /// deletes, keeping them as a copy. An ordinary Update is applied without that look, so text someone typed into a block
    /// at that moment (stored after the replacement, into a block it deleted) would be gone without a word. The Replaced
    /// message before it widens the check, on clients that know it, to changes that are no text (run B.5b).
    /// </para>
    /// </summary>
    public async Task<bool> PublishAsync(
        Guid pageId, byte[] update, byte[] stateVector, Func<CancellationToken, Task<bool>> commit, CancellationToken cancellationToken)
    {
        var room = await EnterRoomAsync(pageId, cancellationToken);
        try
        {
            // The replacement writes the log itself, and may have stored it even when it throws (an answer lost after the
            // commit): from here the room does not know the page's size, whatever happens below.
            room.StoredBytes = null;
            if (!await commit(cancellationToken))
            {
                return false;
            }

            // In this order, under the page's lock: a socket is read and written in order, so nothing a client sends
            // later is answered before these two.
            room.Broadcast(Frame.EncodeReplaced(pageId), except: null);
            room.Broadcast(Frame.EncodeSync(pageId, stateVector, [update]), except: null);
            return true;
        }
        finally
        {
            ExitRoom(pageId, room);
        }
    }

    /// <summary>Takes one of the user's connection slots. False when they have all their sockets open already.</summary>
    public bool TryReserveConnection(Guid userId) => TryReserve(userId, options.MaxConnectionsPerUser);

    /// <summary>
    /// Takes one of the guest session's connection slots and one of its share link's (run 2.4). False when either has all its
    /// sockets open already. Free them with <see cref="ReleaseGuestConnection"/>.
    /// </summary>
    public bool TryReserveGuestConnection(Guid linkId, string sessionHandle)
    {
        var session = LinkCookies.SlotOfHandle(sessionHandle);
        if (!TryReserve(session, options.MaxConnectionsPerLinkSession))
        {
            return false;
        }

        if (TryReserve(linkId, options.MaxConnectionsPerLink))
        {
            return true;
        }

        ReleaseConnection(session);
        return false;
    }

    public void ReleaseGuestConnection(Guid linkId, string sessionHandle)
    {
        ReleaseConnection(linkId);
        ReleaseConnection(LinkCookies.SlotOfHandle(sessionHandle));
    }

    // One table for all: a user's id, a link's id and a session's slot are random, and never the same.
    private bool TryReserve(Guid key, int max)
    {
        while (true)
        {
            var current = _connectionsPerUser.GetOrAdd(key, 0);
            if (current >= max)
            {
                return false;
            }

            if (_connectionsPerUser.TryUpdate(key, current + 1, current))
            {
                return true;
            }
        }
    }

    /// <summary>Frees a slot taken with <see cref="TryReserveConnection"/>.</summary>
    public void ReleaseConnection(Guid userId)
    {
        while (true)
        {
            var current = _connectionsPerUser.GetOrAdd(userId, 0);
            if (current <= 1)
            {
                if (_connectionsPerUser.TryRemove(new KeyValuePair<Guid, int>(userId, current)))
                {
                    return;
                }
            }
            else if (_connectionsPerUser.TryUpdate(userId, current - 1, current))
            {
                return;
            }
        }
    }

    public async Task RunAsync(WebSocket socket, SyncPrincipal principal, CancellationToken requestAborted)
    {
        using var connection = new SyncConnection(socket, principal, options, requestAborted);
        _connections.TryAdd(connection, 0);
        announcements.Add(connection);
        using var sessionListener = sessionEvents.Listen(
            principal, () => connection.RequestClose(SyncClose.SessionEnded, SyncClose.SessionEndedReason));
        using var stopping = lifetime.ApplicationStopping.Register(
            () => connection.RequestClose(WebSocketCloseStatus.EndpointUnavailable, SyncClose.ServerStoppingReason));
        using var limiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = options.MessageBurst,
            TokensPerPeriod = options.MessagesPerSecond,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        });

        var sendLoop = connection.RunSendLoopAsync();
        var sessionCheck = connection.LinkId is null ? CheckSessionAsync(connection) : CheckGuestSessionAsync(connection);
        var closeStatus = WebSocketCloseStatus.NormalClosure;
        var closeReason = "";

        try
        {
            await ReceiveLoopAsync(connection, limiter);
        }
        catch (ProtocolException ex)
        {
            logger.LogInformation("Closing a sync connection after a protocol error: {Message}", ex.Message);
            (closeStatus, closeReason) = (WebSocketCloseStatus.PolicyViolation, SyncClose.ProtocolErrorReason);
        }
        catch (RateLimitedException)
        {
            logger.LogInformation("Closing a sync connection that sent too many messages");
            (closeStatus, closeReason) = (WebSocketCloseStatus.PolicyViolation, SyncClose.RateLimitedReason);
        }
        catch (MessageTooBigException)
        {
            (closeStatus, closeReason) = (WebSocketCloseStatus.MessageTooBig, SyncClose.MessageTooBigReason);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            logger.LogDebug(ex, "A sync connection dropped");
        }
        catch (Exception ex)
        {
            // Any other failure, nearly always the database's, which EF wraps in types of its own (DbUpdateException, or
            // InvalidOperationException for a transient one). The update was neither stored nor relayed; the client sends it
            // again after it reconnects.
            logger.LogError(ex, "Storing or loading a page's updates failed; closing the sync connection");
            (closeStatus, closeReason) = (WebSocketCloseStatus.InternalServerError, SyncClose.ServerErrorReason);
        }
        finally
        {
            foreach (var pageId in connection.Pages.Keys.ToArray())
            {
                await LeaveAsync(connection, pageId);
            }

            announcements.Remove(connection);
            _connections.TryRemove(connection, out _);
            connection.RequestClose(closeStatus, closeReason);
            await sendLoop;
            connection.Abort();
            await sessionCheck;
        }
    }

    private async Task ReceiveLoopAsync(SyncConnection connection, RateLimiter limiter)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();

        while (true)
        {
            var result = await connection.Socket.ReceiveAsync(buffer.AsMemory(), connection.Aborted);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            message.Write(buffer, 0, result.Count);
            if (message.Length > options.MaxMessageBytes)
            {
                throw new MessageTooBigException();
            }

            if (!result.EndOfMessage)
            {
                continue;
            }

            using (var lease = limiter.AttemptAcquire())
            {
                if (!lease.IsAcquired)
                {
                    throw new RateLimitedException();
                }
            }

            // Text frames are not part of the protocol.
            if (result.MessageType != WebSocketMessageType.Binary)
            {
                throw new ProtocolException("Text message");
            }

            await HandleAsync(connection, message.ToArray());
            message.SetLength(0);
        }
    }

    private async Task HandleAsync(SyncConnection connection, byte[] message)
    {
        var arrived = Stopwatch.GetTimestamp();
        // A phone that loses its network never closes its socket, so clients ping and give up on silence.
        if (message is [(byte)MessageType.Ping])
        {
            connection.Enqueue([(byte)MessageType.Pong]);
            return;
        }

        var frame = Frame.Parse(message);
        switch (frame.Type)
        {
            case MessageType.Subscribe:
                await SubscribeAsync(connection, frame.PageId, frame.Payload, arrived);
                break;

            case MessageType.Unsubscribe:
                await LeaveAsync(connection, frame.PageId);
                break;

            case MessageType.Update:
                var subscription = RequireSubscribed(connection, frame);
                // After a refusal nothing more of this subscription is stored, and it was told once. Nor after the hub ended
                // it (run 2.1): the client was told page_not_found, and what it sent before it heard is dropped.
                if (subscription.Refused || subscription.Ended)
                {
                    break;
                }

                await WithLockAsync(subscription.Room, async room =>
                {
                    // Under the page's lock, where a change of the person's membership is made too (run 2.1): an update
                    // either comes before it, with the old role, or after it, with the new one.
                    if (subscription.Ended)
                    {
                        return;
                    }

                    if (!subscription.CanEdit)
                    {
                        connection.Enqueue(Frame.EncodeError(frame.PageId, SyncErrors.ReadOnly));
                        return;
                    }

                    var length = frame.Payload.Length;
                    if (!await FitsAsync(room, frame.PageId, length, connection.Aborted))
                    {
                        subscription.Refused = true;
                        logger.LogInformation(
                            "Refused an update of {UpdateBytes} bytes to page {PageId}, which holds {StoredBytes} bytes",
                            length, frame.PageId, room.StoredBytes);
                        connection.Enqueue(Frame.EncodeError(frame.PageId, SyncErrors.PageTooLarge));
                        return;
                    }

                    // Stored before it is relayed: a peer never sees an update the log does not have.
                    try
                    {
                        await store.AppendAsync(frame.PageId, connection.UserId, frame.Payload.ToArray(), connection.Aborted);
                    }
                    catch (PageGoneException)
                    {
                        // Deleted for good (run 2.9b) since the page was opened, and the deletion has not come by here yet.
                        End(room, frame.PageId, connection, subscription);
                        return;
                    }
                    catch
                    {
                        // The row may have been stored after all (the answer was lost): the room no longer knows the size.
                        room.StoredBytes = null;
                        throw;
                    }

                    room.StoredBytes += length;
                    room.Broadcast(message, except: connection);
                    metrics.UpdateStored(arrived);
                }, connection.Aborted);
                break;

            case MessageType.Awareness:
                var entries = AwarenessEntry.Parse(frame.Payload);
                var watching = RequireSubscribed(connection, frame);
                if (watching.Ended)
                {
                    break;
                }

                // Read once per opened page, before the lock: a caret moves with every key.
                if ((watching.Identity ??= await GetIdentityAsync(connection)) is not { } identity)
                {
                    break;
                }

                await WithLockAsync(watching.Room, room =>
                {
                    if (watching.Ended)
                    {
                        return Task.CompletedTask;
                    }

                    if (room.Awareness.Apply(entries, connection, identity) is { } change)
                    {
                        room.BroadcastPresence(frame.PageId, change, except: connection);
                    }

                    return Task.CompletedTask;
                }, connection.Aborted);
                break;
        }
    }

    /// <summary>
    /// Registering, loading and queueing the sync happen under the page lock, and so does every store-and-relay. A new
    /// subscriber therefore gets each update exactly once: in the sync if it was stored before, live if after. The wait
    /// for the sidecar is under the lock on purpose, and bounded by its diff timeout.
    /// </summary>
    private async Task SubscribeAsync(SyncConnection connection, Guid pageId, ReadOnlyMemory<byte> clientStateVector, long arrived)
    {
        // Subscriptions the hub ended (run 2.1) are forgotten here, so that they do not count against the limit, and a page
        // subscribed to again reads the role anew.
        ForgetEnded(connection);
        if (connection.Pages.ContainsKey(pageId))
        {
            return;
        }

        if (connection.Pages.Count >= options.MaxPagesPerConnection)
        {
            connection.Enqueue(Frame.EncodeError(pageId, SyncErrors.TooManyPages));
            return;
        }

        var room = await EnterRoomAsync(pageId, connection.Aborted);
        try
        {
            // Read under the page's lock (run 2.1): a change of membership committed before this read is seen here, and one
            // committed after it finds this subscription in the room, as the hub takes the same lock to change it.
            var role = await GetRoleAsync(connection, pageId, connection.Aborted);
            if (role == WorkspaceRole.None)
            {
                connection.Enqueue(Frame.EncodeError(pageId, SyncErrors.PageNotFound));
                return;
            }

            // Only after the role, so that this says nothing about a page the caller may not see. Without a subscription no
            // update is taken either.
            if (await store.IsFolderAsync(pageId, connection.Aborted))
            {
                connection.Enqueue(Frame.EncodeError(pageId, SyncErrors.PageIsFolder));
                return;
            }

            var subscription = new Subscription(room, role >= WorkspaceRole.Editor);
            room.Subscribers[connection] = subscription;
            connection.Pages[pageId] = subscription;

            var content = await store.LoadAsync(pageId, connection.Aborted);
            // Read under the lock, so it is the page's size right now.
            room.StoredBytes = content.Bytes;
            connection.Enqueue(await EncodeSyncAsync(pageId, clientStateVector, content, connection.Aborted));
            metrics.PageOpened(arrived);
            if (room.Awareness.EncodeAll(forGuest: connection.LinkId is not null) is { } presence)
            {
                connection.Enqueue(Frame.Encode(MessageType.Awareness, pageId, presence));
            }
        }
        finally
        {
            ExitRoom(pageId, room);
        }
    }

    /// <summary>
    /// Whether an update of <paramref name="length"/> bytes may be stored on the page (run B.10): the page's stored bytes and
    /// the update must stay within <see cref="SyncOptions.MaxStoredBytes"/>, or within
    /// <see cref="SyncOptions.MaxStoredBytesForSmallUpdates"/> for a small one. What the room knows is never too low, so it
    /// is enough when it says yes. When it says no, or knows nothing, the database is asked: a refusal ends what the
    /// subscription may store, so it never rests on a figure a compaction may have made too high. That is one read per
    /// refusal, and so at most one per subscription. Under the room's lock.
    /// </summary>
    private async Task<bool> FitsAsync(PageRoom room, Guid pageId, long length, CancellationToken cancellationToken)
    {
        var limit = length <= options.SmallUpdateBytes ? options.MaxStoredBytesForSmallUpdates : options.MaxStoredBytes;
        if (room.StoredBytes is { } known && known + length <= limit)
        {
            return true;
        }

        room.StoredBytes = await store.StoredBytesAsync(pageId, cancellationToken);
        return room.StoredBytes + length <= limit;
    }

    /// <summary>The answer to a subscribe: the diff and the server's state vector, or the stored log when there is no diff.</summary>
    private async Task<byte[]> EncodeSyncAsync(
        Guid pageId, ReadOnlyMemory<byte> clientStateVector, PageContent content, CancellationToken cancellationToken)
    {
        var log = content.Inputs;
        // A page nobody has written to has nothing to diff. A large one is sent as stored (see SyncOptions.MaxDiffBytes).
        if (log.Count == 0 || content.Bytes > options.MaxDiffBytes)
        {
            return Frame.EncodeSync(pageId, [], log);
        }

        try
        {
            // The codec enforces the diff timeout itself, and kills a sidecar that hangs. This is for a codec that does
            // not, so that the page lock is never held for long.
            using var backstop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            backstop.CancelAfter(sidecarOptions.DiffTimeout * 2);
            var diff = await codec.DiffAsync(clientStateVector, log, backstop.Token);
            return Frame.EncodeSync(pageId, diff.StateVector, [diff.Update]);
        }
        catch (YjsUnavailableException ex)
        {
            // Expected while the sidecar restarts, or when there is no Node.
            logger.LogDebug(ex, "No Yjs diff for page {PageId}; sending the stored updates", pageId);
        }
        catch (YjsBadUpdateException ex) when (ex.Indexes.Any(i => i >= (content.Snapshot is null ? 0 : 1)))
        {
            // The log holds bytes that are not an update. Compaction sets them aside; asking for it now means a minute, not the idle
            // wait and perhaps a backoff. The client is sent the log as it is and copes with it (run 2.2b). A snapshot that does not
            // apply is not this (compaction would only fail on it again, and the request would lift its backoff), so it takes the
            // catch below.
            logger.LogWarning(ex, "Page {PageId} has an update Yjs cannot apply; sending the stored updates and asking for its compaction", pageId);
            compactionRequests.Request(pageId);
        }
        catch (YjsRejectedException ex)
        {
            // Either the log holds something Yjs cannot decode (compaction will run into the same), or the client sent a
            // state vector that is not one. Either way the client can still sync from the stored updates.
            logger.LogWarning(ex, "Yjs refused to diff page {PageId}, because of a stored update or the client's state vector; sending the stored updates", pageId);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("The Yjs codec did not answer a diff for page {PageId} in time; sending the stored updates", pageId);
        }

        return Frame.EncodeSync(pageId, [], log);
    }

    /// <summary>
    /// Someone's membership of the workspace changed: a role changed, a member was removed or left (run 2.1). Everyone who
    /// has one of its pages open has their access read again (<see cref="RecheckAsync"/>): the member, and the people they
    /// shared pages with, whose shares may have stopped counting with it (run 2.2). Call it after the change is committed.
    /// </summary>
    public Task RecheckWorkspaceAsync(Guid workspaceId) => RecheckAsync(open => OpenPagesOfAsync(open, workspaceId), $"workspace {workspaceId}");

    /// <summary>A share on the page was made, changed or removed (run 2.2): the page and everything below it are read again.</summary>
    public Task RecheckSubtreeAsync(Guid pageId) => RecheckAsync(open => OpenPagesBelowAsync(open, pageId, RecheckGate.Always), $"page {pageId}");

    /// <summary>
    /// The page moved (run 2.2): it and everything below it no longer get what a share on its old ancestors gave, and get
    /// what one on the new ones gives. Nothing to read again in a workspace without shares, where a move changes no role.
    /// </summary>
    public Task RecheckMovedAsync(Guid pageId) => RecheckAsync(open => OpenPagesBelowAsync(open, pageId, RecheckGate.SharesOrLinks), $"page {pageId}");

    /// <summary>
    /// The page went to the trash (run 2.4): a guest of a share link never sees the trash, so a link's page, or a page below
    /// it, that is trashed leaves them with nothing. A person's role does not change with the trash, so a workspace
    /// without links has nothing to read again.
    /// </summary>
    public Task RecheckTrashedAsync(Guid pageId) => RecheckAsync(open => OpenPagesBelowAsync(open, pageId, RecheckGate.Links), $"page {pageId}");

    /// <summary>
    /// These pages were deleted for good (run 2.9b), all of them named, as the database no longer knows what was below what. Nobody
    /// has a role on a page that is gone, so whoever has one open is told that it is not there.
    /// </summary>
    public Task RecheckDeletedAsync(IReadOnlyCollection<Guid> pageIds)
    {
        var deleted = pageIds.ToHashSet();
        return RecheckAsync(open => Task.FromResult(open.Where(deleted.Contains).ToList()), $"{deleted.Count} deleted pages");
    }

    /// <summary>
    /// Reads again the role of everyone who has one of the pages open that <paramref name="find"/> picks from the open ones. Each page under its lock, in turn: no role ends the subscription (<c>page_not_found</c>,
    /// out of the room with the person's presence), a change between viewer and editor sets it in place and says
    /// <c>access_changed</c>, and an unchanged role says nothing. The role is read under the lock after the change was
    /// committed, never handed in, so it is the committed one whatever order two changes arrive in.
    /// <para>
    /// Never throws, and is not cancelled with the request that made the change: the change is committed, and a client
    /// that went away meanwhile must not leave the others half done.
    /// </para>
    /// </summary>
    private async Task RecheckAsync(Func<Guid[], Task<List<Guid>>> find, string what)
    {
        var open = _rooms.Keys.ToArray();
        if (open.Length == 0)
        {
            return;
        }

        List<Guid>? pages = null;
        try
        {
            pages = await find(open);

            // A page opened after the list above was read got the committed role when it subscribed (it reads it under the
            // page's lock). One that was subscribing meanwhile holds that lock already, so its room is in the list, and this
            // waits for it.
            foreach (var pageId in pages)
            {
                await RecheckPageAsync(pageId);
            }
        }
        catch (Exception ex)
        {
            // Not knowing whose access is right, the sockets that have one of those pages open go: their clients reconnect,
            // and each page they subscribe to again reads the committed role.
            logger.LogError(ex, "Reading the access to open pages again failed ({What}); closing their sync connections", what);
            await CloseSubscribersAsync((IEnumerable<Guid>?)pages ?? open);
        }
    }

    /// <summary>Closes every socket that has one of these pages open. Reads each room's subscribers under its lock.</summary>
    private async Task CloseSubscribersAsync(IEnumerable<Guid> pages)
    {
        foreach (var pageId in pages)
        {
            if (!_rooms.ContainsKey(pageId))
            {
                continue;
            }

            var room = await EnterRoomAsync(pageId, CancellationToken.None);
            try
            {
                foreach (var connection in room.Subscribers.Keys)
                {
                    connection.RequestClose(WebSocketCloseStatus.InternalServerError, SyncClose.ServerErrorReason);
                }
            }
            finally
            {
                ExitRoom(pageId, room);
            }
        }
    }

    /// <summary>When a change of the tree can change nobody's access: the workspace needs shares, links, or either, for it to matter.</summary>
    private enum RecheckGate
    {
        Always,
        SharesOrLinks,
        Links,
    }

    private async Task<List<Guid>> OpenPagesOfAsync(Guid[] open, Guid workspaceId)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        return await db.Pages.AsNoTracking()
            .Where(p => open.Contains(p.Id) && p.WorkspaceId == workspaceId)
            .Select(p => p.Id)
            .ToListAsync();
    }

    private async Task<List<Guid>> OpenPagesBelowAsync(Guid[] open, Guid root, RecheckGate gate)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        if (gate != RecheckGate.Always)
        {
            var rootWorkspace = await db.Pages.AsNoTracking().Where(p => p.Id == root).Select(p => (Guid?)p.WorkspaceId).SingleOrDefaultAsync();
            if (rootWorkspace is null
                || !(await db.LinkShares.AsNoTracking().AnyAsync(l => l.RevokedAt == null && l.Page!.WorkspaceId == rootWorkspace)
                    || (gate == RecheckGate.SharesOrLinks
                        && await db.PageShares.AsNoTracking().AnyAsync(s => s.Page!.WorkspaceId == rootWorkspace))))
            {
                return [];
            }
        }

        return await db.Database.SqlQuery<Guid>($"""
            WITH RECURSIVE below AS (
                SELECT id FROM pages WHERE id = {root}
              UNION
                SELECT c.id FROM pages c JOIN below b ON c.parent_id = b.id
            )
            SELECT id AS "Value" FROM below WHERE id = ANY({open})
            """).ToListAsync();
    }

    private async Task RecheckPageAsync(Guid pageId)
    {
        if (!_rooms.ContainsKey(pageId))
        {
            return;
        }

        var room = await EnterRoomAsync(pageId, CancellationToken.None);
        try
        {
            var people = room.Subscribers.Keys.Where(c => c.UserId is not null).Select(c => c.UserId!.Value).Distinct().ToArray();
            var links = room.Subscribers.Keys.Where(c => c.LinkId is not null).Select(c => c.LinkId!.Value).Distinct().ToArray();
            if (people.Length == 0 && links.Length == 0)
            {
                return;
            }

            var roles = await GetRolesAsync(people, pageId);
            var linkRoles = await GetLinkRolesAsync(links, pageId);
            foreach (var (connection, subscription) in room.Subscribers.ToArray())
            {
                var role = connection.LinkId is { } linkId
                    ? linkRoles.GetValueOrDefault(linkId)
                    : roles.GetValueOrDefault(connection.UserId!.Value);
                if (role == WorkspaceRole.None)
                {
                    End(room, pageId, connection, subscription);
                }
                else if (subscription.CanEdit != role >= WorkspaceRole.Editor)
                {
                    subscription.CanEdit = role >= WorkspaceRole.Editor;
                    connection.Enqueue(Frame.EncodeError(pageId, SyncErrors.AccessChanged));
                }
            }
        }
        finally
        {
            ExitRoom(pageId, room);
        }
    }

    /// <summary>Ends a subscription to a page that the person has no access to, or that is gone, with their presence. Under the room's lock.</summary>
    private static void End(PageRoom room, Guid pageId, SyncConnection connection, Subscription subscription)
    {
        // Told before the subscription is marked: the receive loop drops an update of an ended subscription without the lock,
        // and the pong it may queue after that must come after this, or the client would take its dropped update for stored.
        connection.Enqueue(Frame.EncodeError(pageId, SyncErrors.PageNotFound));
        subscription.Ended = true;
        room.Subscribers.Remove(connection);
        if (room.Awareness.RemoveOwner(connection) is { } removal)
        {
            room.Broadcast(Frame.Encode(MessageType.Awareness, pageId, removal), except: connection);
        }
    }

    /// <summary>The role of each of these people on the page, in one query (the SQL function <c>page_role</c>).</summary>
    private async Task<Dictionary<Guid, WorkspaceRole>> GetRolesAsync(Guid[] people, Guid pageId)
    {
        if (people.Length == 0)
        {
            return [];
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        var rows = await db.Database.SqlQuery<PersonRole>($"""
            SELECT person AS "UserId", page_role(person, {pageId}) AS "Role" FROM unnest({people}) AS person
            """).ToListAsync();
        return rows.ToDictionary(r => r.UserId, r => (WorkspaceRole)r.Role);
    }

    /// <summary>The role each of these share links gives on the page right now, asked of <see cref="ILinkPermissions"/> in one query.</summary>
    private async Task<IReadOnlyDictionary<Guid, WorkspaceRole>> GetLinkRolesAsync(Guid[] links, Guid pageId)
    {
        if (links.Length == 0)
        {
            return new Dictionary<Guid, WorkspaceRole>();
        }

        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ILinkPermissions>().GetPageRolesAsync(links, pageId);
    }

    private sealed class PersonRole
    {
        public Guid UserId { get; set; }

        public int Role { get; set; }
    }

    /// <summary>
    /// Subscriptions the hub ended are forgotten by the receive loop that owns them, the only one that changes its pages.
    /// Until then the frames the client sent for them before it heard of the end are dropped, without closing the socket.
    /// </summary>
    private static void ForgetEnded(SyncConnection connection)
    {
        foreach (var (pageId, subscription) in connection.Pages.ToArray())
        {
            if (subscription.Ended)
            {
                connection.Pages.Remove(pageId);
            }
        }
    }

    private async Task LeaveAsync(SyncConnection connection, Guid pageId)
    {
        // An ended subscription has left its room already.
        if (!connection.Pages.Remove(pageId, out var subscription) || subscription.Ended)
        {
            return;
        }

        // Not cancellable: the cleanup must run even when the connection was dropped.
        var room = subscription.Room;
        await room.Lock.WaitAsync(CancellationToken.None);
        try
        {
            room.Subscribers.Remove(connection);
            if (room.Awareness.RemoveOwner(connection) is { } removal)
            {
                room.Broadcast(Frame.Encode(MessageType.Awareness, pageId, removal), except: connection);
            }
        }
        finally
        {
            ExitRoom(pageId, room);
        }
    }

    /// <summary>
    /// Takes the lock of the page's room, making the room when the page has none. A room that was closed while this waited
    /// is left for a fresh one. Leave it with <see cref="ExitRoom"/>.
    /// </summary>
    private async Task<PageRoom> EnterRoomAsync(Guid pageId, CancellationToken cancellationToken)
    {
        while (true)
        {
            var room = _rooms.GetOrAdd(pageId, _ => new PageRoom());
            try
            {
                await room.Lock.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // The room may have been made for this wait alone: it is forgotten, if empty, once its lock is free.
                _ = ForgetIfEmptyAsync(pageId, room);
                throw;
            }

            if (!room.Closed)
            {
                return room;
            }

            // The last subscriber left while this waited; the next GetOrAdd makes a fresh room.
            room.Lock.Release();
        }
    }

    /// <summary>Releases the room's lock, and forgets the room when nobody is in it: a page without subscribers has none.</summary>
    private void ExitRoom(Guid pageId, PageRoom room)
    {
        if (!room.Closed && room.Subscribers.Count == 0)
        {
            room.Closed = true;
            _rooms.TryRemove(new KeyValuePair<Guid, PageRoom>(pageId, room));
        }

        room.Lock.Release();
    }

    private async Task ForgetIfEmptyAsync(Guid pageId, PageRoom room)
    {
        await room.Lock.WaitAsync(CancellationToken.None);
        ExitRoom(pageId, room);
    }

    private async Task<WorkspaceRole> GetRoleAsync(SyncConnection connection, Guid pageId, CancellationToken cancellationToken)
    {
        // A fresh scope per question: the permission services remember their answers, and a socket lives for hours.
        await using var scope = scopes.CreateAsyncScope();
        if (connection.LinkId is { } linkId)
        {
            // A guest of a share link (run 2.4): the link's rules, never a user's.
            return await scope.ServiceProvider.GetRequiredService<ILinkPermissions>().GetPageRoleAsync(linkId, pageId, cancellationToken);
        }

        var permissions = scope.ServiceProvider.GetRequiredService<IPermissionService>();
        return await permissions.GetPageRoleAsync(connection.UserId!.Value, pageId, cancellationToken);
    }

    /// <summary>
    /// Who the others see this connection as (run 2.7): the person's display name as it is now, or a guest without one. Null
    /// when the account is gone, whose socket is about to be closed.
    /// </summary>
    private async Task<PresenceIdentity?> GetIdentityAsync(SyncConnection connection)
    {
        if (connection.UserId is not { } userId)
        {
            return PresenceIdentity.Guest(connection.SessionKey);
        }

        await using var scope = scopes.CreateAsyncScope();
        var name = await scope.ServiceProvider.GetRequiredService<InkpactDbContext>().Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.DisplayName)
            .SingleOrDefaultAsync(connection.Aborted);
        return name is null ? null : PresenceIdentity.Person(userId, name);
    }

    /// <summary>
    /// Closes the socket when its session is gone in some other way than a logout (which closes it at once). The first look is
    /// at once: a session that ended after the request was let in, and before this socket listened for it, is found here and
    /// not an interval later. A check that fails is no reason to drop the socket: the next one, an interval later, asks again.
    /// </summary>
    private async Task CheckSessionAsync(SyncConnection connection)
    {
        try
        {
            using var timer = new PeriodicTimer(options.SessionCheckInterval, time);
            do
            {
                try
                {
                    if (!await tickets.IsActiveAsync(connection.SessionKey, connection.Aborted))
                    {
                        connection.RequestClose(SyncClose.SessionEnded, SyncClose.SessionEndedReason);
                        return;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Checking the session of a sync connection failed; trying again at the next check");
                }
            }
            while (await timer.WaitForNextTickAsync(connection.Aborted));
        }
        catch (OperationCanceledException)
        {
            // The connection ended.
        }
    }

    /// <summary>
    /// Closes a guest's socket when its link session or its link is gone in some other way than a revocation (which closes it
    /// at once): the session ran out or was pushed out, the link expired, its creator lost the role, or its page went to the
    /// trash. It looks again when the interval has passed, or when the session or the link ends, whichever comes first, so a
    /// link that expires does not stay open until the next tick; each look renews the session, as a request would.
    /// <para>
    /// A look that fails is tried again soon, and the socket goes on meanwhile; but once the end it last saw has passed it is
    /// closed, since no event announces an expiry and the socket would otherwise outlive the link.
    /// </para>
    /// </summary>
    private async Task CheckGuestSessionAsync(SyncConnection connection)
    {
        var linkId = connection.LinkId!.Value;
        var keyHash = LinkCookies.KeyHashOfHandle(connection.SessionKey);
        DateTimeOffset? knownEnd = null;
        try
        {
            while (true)
            {
                var wait = options.SessionCheckInterval;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    knownEnd = await scope.ServiceProvider.GetRequiredService<ILinkPermissions>()
                        .HoldSessionAsync(linkId, keyHash, options.SessionCheckInterval, connection.Aborted);
                    if (knownEnd is null)
                    {
                        connection.RequestClose(SyncClose.SessionEnded, SyncClose.SessionEndedReason);
                        return;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (knownEnd is { } end && time.GetUtcNow() >= end)
                    {
                        logger.LogWarning(ex, "Checking the link session of a sync connection failed after it should have ended; closing it");
                        connection.RequestClose(WebSocketCloseStatus.InternalServerError, SyncClose.ServerErrorReason);
                        return;
                    }

                    logger.LogWarning(ex, "Checking the link session of a sync connection failed; trying again");
                    wait = Shorter(wait, GuestCheckRetry);
                }

                if (knownEnd is { } ends)
                {
                    wait = Shorter(wait, ends - time.GetUtcNow());
                }

                await Task.Delay(wait < MinimumGuestCheckWait ? MinimumGuestCheckWait : wait, time, connection.Aborted);
            }
        }
        catch (OperationCanceledException)
        {
            // The connection ended.
        }
    }

    private static TimeSpan Shorter(TimeSpan a, TimeSpan b) => a < b ? a : b;

    // A floor, so a clock a little ahead of the database's does not make the check spin.
    private static readonly TimeSpan MinimumGuestCheckWait = TimeSpan.FromMilliseconds(100);

    private static readonly TimeSpan GuestCheckRetry = TimeSpan.FromSeconds(5);

    private static Subscription RequireSubscribed(SyncConnection connection, Frame frame) =>
        connection.Pages.TryGetValue(frame.PageId, out var subscription)
            ? subscription
            : throw new ProtocolException($"{frame.Type} for a page the connection does not receive");

    private static async Task WithLockAsync(PageRoom room, Func<PageRoom, Task> action, CancellationToken cancellationToken)
    {
        await room.Lock.WaitAsync(cancellationToken);
        try
        {
            await action(room);
        }
        finally
        {
            room.Lock.Release();
        }
    }

    private sealed class RateLimitedException : Exception;

    private sealed class MessageTooBigException : Exception;
}
