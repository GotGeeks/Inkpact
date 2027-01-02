using Inkpact.Api.Pages;
using Inkpact.Data;

namespace Inkpact.Api.Sync;

public enum MessageType : byte
{
    /// <summary>Client: start receiving a page. The payload is the client's Yjs state vector, which may be empty.</summary>
    Subscribe = 0,

    /// <summary>Client: stop receiving a page. No payload.</summary>
    Unsubscribe = 1,

    /// <summary>Both ways: one Yjs update, opaque to the server.</summary>
    Update = 2,

    /// <summary>
    /// Server: the answer to a subscribe. In diff mode the server's Yjs state vector and one update, the diff the client
    /// is missing. In log mode (the Yjs sidecar is unavailable) an empty state vector and the stored updates in order,
    /// and the client works out what the server lacks.
    /// </summary>
    Sync = 3,

    /// <summary>
    /// Both ways: a y-protocols awareness update (who is there, carets). The hub adds who it is (<see cref="PresenceState"/>)
    /// and relays it; it is never stored.
    /// </summary>
    Awareness = 4,

    /// <summary>Client, a single byte without page id: is the connection alive?</summary>
    Ping = 5,

    /// <summary>Server, a single byte without page id: the answer to <see cref="Ping"/>.</summary>
    Pong = 6,

    /// <summary>Server: something about one page was refused. The payload is an error code for the client to translate.</summary>
    Error = 7,

    /// <summary>
    /// Server, no payload: the <see cref="Sync"/> that follows replaces the page's whole content (a Joplin re-import, a
    /// restored version). A client that has any change the server has not confirmed keeps the page as it was as a copy,
    /// whatever the Sync deletes. A client that does not know this type ignores it and still checks the Sync for text it
    /// would lose (run B.5b).
    /// </summary>
    Replaced = 8,

    /// <summary>
    /// Server, with a workspace's id where the others have a page's: its page tree has this version now (a number; 0 when the
    /// person can no longer see it). A client that shows an older one reads the tree again over the REST API. Sent for every
    /// tree the person can see when the socket opens, and after each change (<see cref="ChangeAnnouncements"/>). A client that
    /// does not know this type ignores it.
    /// </summary>
    TreeChanged = 9,

    /// <summary>
    /// Server to client, with a workspace's id where the others have a page's, or the empty id for every workspace: some of its
    /// lists changed, as the sum of <see cref="WorkspaceParts"/> (tags 1, favorites 2, sharing 4). A client that shows one of
    /// them reads it again over the REST API. Sent after each change, and when a socket opens for what changed in the last minute
    /// (<see cref="ChangeAnnouncements"/>). A client that does not know this type ignores it.
    /// </summary>
    ListsChanged = 10,
}

/// <summary>Error codes in <see cref="MessageType.Error"/> frames.</summary>
public static class SyncErrors
{
    /// <summary>No such page, or no access to it; the two are not told apart, as in the REST API.</summary>
    public const string PageNotFound = "page_not_found";

    /// <summary>The page is a folder (run 2.10c), which has no document. The client is not subscribed.</summary>
    public const string PageIsFolder = PageKinds.IsFolder;

    /// <summary>The user may read the page but not change it. The update was not stored.</summary>
    public const string ReadOnly = "read_only";

    /// <summary>
    /// The user's role in the page's workspace changed (run 2.1). The subscription goes on with the new role; the client
    /// checks the page again to learn it. Sent once per page the user has open.
    /// </summary>
    public const string AccessChanged = "access_changed";

    /// <summary>The connection already receives as many pages as it may.</summary>
    public const string TooManyPages = "too_many_pages";

    /// <summary>
    /// The update would take the page past what a client that opens it can be sent (<see cref="SyncOptions.MaxStoredBytes"/>).
    /// It was not stored, and nothing more from this subscription is, until the client unsubscribes and subscribes again
    /// (run B.10).
    /// </summary>
    public const string PageTooLarge = "page_too_large";
}

/// <summary>
/// One message from a client on the multiplexed socket: <c>[varuint type][varstring pageId][payload]</c>, where the
/// payload of Subscribe, Update and Awareness is one lib0 byte array and Unsubscribe has none. Ping is the single type
/// byte and is handled before parsing.
/// </summary>
public sealed record Frame(MessageType Type, Guid PageId, ReadOnlyMemory<byte> Payload)
{
    public static Frame Parse(ReadOnlyMemory<byte> message)
    {
        var reader = new Lib0Reader(message);
        var type = reader.ReadVarUint() switch
        {
            (ulong)MessageType.Subscribe => MessageType.Subscribe,
            (ulong)MessageType.Unsubscribe => MessageType.Unsubscribe,
            (ulong)MessageType.Update => MessageType.Update,
            (ulong)MessageType.Awareness => MessageType.Awareness,
            var other => throw new ProtocolException($"Clients may not send message type {other}"),
        };

        // Only the canonical form, so that one page never shows up under two names.
        var rawId = reader.ReadVarString();
        if (!Guid.TryParseExact(rawId, "D", out var pageId) || rawId != pageId.ToString("D"))
        {
            throw new ProtocolException("Invalid page id");
        }

        var payload = type == MessageType.Unsubscribe ? ReadOnlyMemory<byte>.Empty : reader.ReadVarUint8Array();
        if (reader.HasMore)
        {
            throw new ProtocolException("Trailing bytes after frame");
        }

        return new Frame(type, pageId, payload);
    }

    public static byte[] Encode(MessageType type, Guid pageId, ReadOnlySpan<byte> payload)
    {
        var writer = Start(type, pageId);
        writer.WriteVarUint8Array(payload);
        return writer.ToArray();
    }

    /// <summary>
    /// <c>[type][pageId][varUint8Array stateVector][varuint count][count × varUint8Array update]</c>. The state vector is
    /// what lets a client that got only a diff send the server what it is missing; it is empty in log mode.
    /// </summary>
    public static byte[] EncodeSync(Guid pageId, ReadOnlySpan<byte> stateVector, IReadOnlyList<byte[]> updates)
    {
        var writer = Start(MessageType.Sync, pageId);
        writer.WriteVarUint8Array(stateVector);
        writer.WriteVarUint((ulong)updates.Count);
        foreach (var update in updates)
        {
            writer.WriteVarUint8Array(update);
        }

        return writer.ToArray();
    }

    /// <summary><c>[type][pageId]</c>, no payload.</summary>
    public static byte[] EncodeReplaced(Guid pageId) => Start(MessageType.Replaced, pageId).ToArray();

    /// <summary><c>[type][workspaceId][varuint version]</c>.</summary>
    public static byte[] EncodeTreeChanged(Guid workspaceId, long version)
    {
        var writer = Start(MessageType.TreeChanged, workspaceId);
        writer.WriteVarUint((ulong)version);
        return writer.ToArray();
    }

    /// <summary><c>[type][workspaceId][varuint lists]</c>.</summary>
    public static byte[] EncodeListsChanged(Guid workspaceId, WorkspaceParts lists)
    {
        var writer = Start(MessageType.ListsChanged, workspaceId);
        writer.WriteVarUint((ulong)lists);
        return writer.ToArray();
    }

    public static byte[] EncodeError(Guid pageId, string code)
    {
        var writer = Start(MessageType.Error, pageId);
        writer.WriteVarString(code);
        return writer.ToArray();
    }

    private static Lib0Writer Start(MessageType type, Guid id)
    {
        var writer = new Lib0Writer();
        writer.WriteVarUint((ulong)type);
        writer.WriteVarString(id.ToString("D"));
        return writer;
    }
}
