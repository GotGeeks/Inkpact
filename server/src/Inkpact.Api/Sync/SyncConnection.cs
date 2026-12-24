using System.Net.WebSockets;
using System.Threading.Channels;

namespace Inkpact.Api.Sync;

/// <summary>Close codes and reasons the hub uses. The reasons are codes too, for the client to act on.</summary>
public static class SyncClose
{
    /// <summary>The session was logged out or expired. The client goes to the login page instead of reconnecting.</summary>
    public const WebSocketCloseStatus SessionEnded = (WebSocketCloseStatus)4401;

    public const string SessionEndedReason = "session_ended";
    public const string ProtocolErrorReason = "protocol_error";
    public const string RateLimitedReason = "rate_limited";
    public const string MessageTooBigReason = "message_too_big";
    public const string ServerErrorReason = "server_error";
    public const string ServerStoppingReason = "server_stopping";
}

/// <summary>
/// Who a socket belongs to: a signed-in person (and the id of their session in the table), or a guest of a share link (run 2.4;
/// the handle of the guest's link session). A guest is not a user: they have no id of their own and no account.
/// </summary>
public readonly record struct SyncPrincipal(Guid? UserId, Guid? LinkId, string SessionKey)
{
    public static SyncPrincipal User(Guid userId, string sessionKey) => new(userId, null, sessionKey);

    public static SyncPrincipal Guest(Guid linkId, string sessionHandle) => new(null, linkId, sessionHandle);
}

/// <summary>
/// One client socket: who it belongs to, the pages it receives, and its outgoing queue. A WebSocket allows one send at a
/// time, so everything going out passes through the queue and one send loop. The queue is bounded: a client that falls
/// too far behind is dropped, and resyncs when it reconnects.
/// </summary>
public sealed class SyncConnection(WebSocket socket, SyncPrincipal principal, SyncOptions options, CancellationToken requestAborted)
    : IDisposable
{
    private readonly Channel<Outgoing> _outgoing = Channel.CreateUnbounded<Outgoing>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _abort = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
    private int _queuedMessages;
    private long _queuedBytes;
    private int _closeRequested;

    public WebSocket Socket => socket;

    public SyncPrincipal Principal => principal;

    /// <summary>The signed-in person; null for a guest of a share link (<see cref="LinkId"/>).</summary>
    public Guid? UserId => principal.UserId;

    /// <summary>The share link whose guest this is (run 2.4); null for a signed-in person.</summary>
    public Guid? LinkId => principal.LinkId;

    /// <summary>The id of a person's session in the table (the SHA-256 of their cookie's key), or a guest's session's handle (the SHA-256 of its cookie's key, base64url).</summary>
    public string SessionKey => principal.SessionKey;

    /// <summary>Cancelled when the socket must go now: the client is too slow, or did not answer a close in time.</summary>
    public CancellationToken Aborted => _abort.Token;

    /// <summary>The pages this connection receives. Only its own receive loop touches this.</summary>
    internal Dictionary<Guid, Subscription> Pages { get; } = [];

    /// <summary>Queues a message. Returns false, and drops the connection, when the client is too far behind.</summary>
    public bool Enqueue(byte[] message)
    {
        var count = Interlocked.Increment(ref _queuedMessages);
        var bytes = Interlocked.Add(ref _queuedBytes, message.Length);
        if (count > options.MaxQueuedMessages || bytes > options.MaxQueuedBytes)
        {
            Abort();
            return false;
        }

        return _outgoing.Writer.TryWrite(new Outgoing(message, null, null));
    }

    /// <summary>
    /// Sends a close frame after what is already queued, and stops sending. The client answers it and the receive loop
    /// ends; a client that does not answer within <see cref="SyncOptions.CloseTimeout"/> is dropped. Only the first
    /// request counts.
    /// </summary>
    public void RequestClose(WebSocketCloseStatus status, string reason)
    {
        if (Interlocked.Exchange(ref _closeRequested, 1) == 1)
        {
            return;
        }

        _outgoing.Writer.TryWrite(new Outgoing(null, status, reason));
        _outgoing.Writer.TryComplete();
    }

    /// <summary>Drops the socket without a close frame.</summary>
    public void Abort()
    {
        _outgoing.Writer.TryComplete();
        try
        {
            _abort.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }
    }

    public async Task RunSendLoopAsync()
    {
        try
        {
            await foreach (var item in _outgoing.Reader.ReadAllAsync(Aborted))
            {
                if (item.Message is { } message)
                {
                    Interlocked.Decrement(ref _queuedMessages);
                    Interlocked.Add(ref _queuedBytes, -message.Length);
                    await socket.SendAsync(message, WebSocketMessageType.Binary, true, Aborted);
                    continue;
                }

                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await socket.CloseOutputAsync(item.Status!.Value, item.Reason, Aborted);
                }

                _abort.CancelAfter(options.CloseTimeout);
                return;
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // The receive loop notices the broken socket and cleans up.
        }
    }

    public void Dispose() => _abort.Dispose();

    private sealed record Outgoing(byte[]? Message, WebSocketCloseStatus? Status, string? Reason);
}

/// <summary>
/// A page a connection receives, and whether it may change it. The hub changes <see cref="CanEdit"/> and sets
/// <see cref="Ended"/> when the person's membership changes (run 2.1), under the page's lock; the connection's receive loop
/// reads them under the same lock before it stores anything.
/// </summary>
internal sealed class Subscription(PageRoom room, bool canEdit)
{
    private volatile bool _canEdit = canEdit;
    private volatile bool _ended;

    public PageRoom Room => room;

    /// <summary>Who the others on the page see (run 2.7), read when the client first says it is there. Only its receive loop touches this.</summary>
    public PresenceIdentity? Identity { get; set; }

    public bool CanEdit
    {
        get => _canEdit;
        set => _canEdit = value;
    }

    /// <summary>
    /// The person lost access to the page's workspace: they were told <c>page_not_found</c> and left the room. The receive
    /// loop drops what the client still sends for it, and forgets it at the next subscribe or unsubscribe.
    /// </summary>
    public bool Ended
    {
        get => _ended;
        set => _ended = value;
    }

    /// <summary>
    /// An update of this subscription was refused for the page's size (run B.10). Every later one is dropped unstored: it
    /// may build on the refused one, and the log must never hold an update that points at something it does not have. An
    /// unsubscribe and a new subscribe start a new subscription; a subscribe for a page the connection already receives
    /// changes nothing.
    /// </summary>
    public bool Refused { get; set; }
}
