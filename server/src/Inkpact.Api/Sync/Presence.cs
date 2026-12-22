using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;

namespace Inkpact.Api.Sync;

/// <summary>
/// Who a connection's presence belongs to (run 2.7), as the server knows it: never what the client says.
/// <paramref name="Principal"/> is the person's id, or the guest's session of a share link; two connections with the same one
/// are the same person or guest.
/// </summary>
/// <param name="Principal">Compared only on the server; a guest's is a secret handle and is never sent.</param>
/// <param name="UserId">The person; null for a guest.</param>
/// <param name="Name">The person's display name; null for a guest.</param>
public sealed record PresenceIdentity(string Principal, Guid? UserId, string? Name)
{
    public static PresenceIdentity Person(Guid userId, string name) => new(userId.ToString("D"), userId, name);

    public static PresenceIdentity Guest(string sessionHandle) => new("guest:" + sessionHandle, null, null);
}

/// <summary>A change to tell the others about, as awareness updates: one for members, and one without names for guests.</summary>
public sealed record PresenceChange(byte[] ForMembers, byte[] ForGuests);

/// <summary>
/// The awareness states the hub relays (run 2.7). Of what a client sends, only the caret is used, and only when it has the shape
/// of one: the hub writes it again from its numbers and adds who it is. So nobody can take another's name, and nothing else a
/// client puts in its state reaches the others: Yjs throws on a position that is not one, in the editors of everyone there.
/// </summary>
public static class PresenceState
{
    /// <summary>
    /// The longest state that is read, in characters. A caret, with what the editor's plugin adds to it, takes some 600.
    /// </summary>
    public const int MaxStateLength = 4096;

    /// <summary>The longest name of a shared type a position may point into; the editor's own is a short constant.</summary>
    private const int MaxTypeNameLength = 64;

    /// <summary>The largest integer JavaScript holds exactly.</summary>
    public const ulong MaxInteger = (1UL << 53) - 1;

    /// <summary>
    /// Reads the state a client sent. False when it is not a JSON object, or too long: such a state is dropped.
    /// <paramref name="cursor"/> is the caret as JSON, or null when there is none or it is not one: the client is there without it.
    /// </summary>
    public static bool TryRead(string state, out string? cursor)
    {
        cursor = null;
        if (state.Length > MaxStateLength)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(state);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (document.RootElement.TryGetProperty("cursor", out var sent)
                && TryReadPosition(sent, "anchor", out var anchor)
                && TryReadPosition(sent, "head", out var head))
            {
                cursor = Write(writer =>
                {
                    anchor.WriteTo(writer, "anchor");
                    head.WriteTo(writer, "head");
                });
            }

            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not JSON, or a string in it that is not text (half of a surrogate pair).
            return false;
        }
    }

    /// <summary>The state that is relayed: who it is and, when there is one, the caret.</summary>
    /// <param name="key">Tells people apart on the page, and joins one person's devices.</param>
    /// <param name="guest">Whether it is a guest of a share link.</param>
    /// <param name="name">The display name; null for a guest, and in everything sent to one.</param>
    /// <param name="cursor">From <see cref="TryRead"/>.</param>
    public static string Encode(string key, bool guest, string? name, string? cursor) => Write(writer =>
    {
        writer.WriteStartObject("who");
        writer.WriteString("key", key);
        writer.WriteString("kind", guest ? "guest" : "person");
        if (name is not null)
        {
            writer.WriteString("name", name);
        }

        writer.WriteEndObject();
        if (cursor is not null)
        {
            writer.WritePropertyName("cursor");
            writer.WriteRawValue(cursor);
        }
    });

    private static string Write(Action<Utf8JsonWriter> properties)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            properties(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>A Yjs relative position: beside an item, or at the end of a shared type that has an id or a name.</summary>
    private static bool TryReadPosition(JsonElement cursor, string name, [NotNullWhen(true)] out Position? position)
    {
        position = null;
        if (cursor.ValueKind != JsonValueKind.Object
            || !cursor.TryGetProperty(name, out var sent) || sent.ValueKind != JsonValueKind.Object
            || !TryReadId(sent, "item", out var item) || !TryReadId(sent, "type", out var type))
        {
            return false;
        }

        string? typeName = null;
        if (sent.TryGetProperty("tname", out var sentName) && sentName.ValueKind != JsonValueKind.Null)
        {
            if (sentName.ValueKind != JsonValueKind.String || sentName.GetString() is not { Length: > 0 and <= MaxTypeNameLength } text)
            {
                return false;
            }

            typeName = text;
        }

        var side = 0;
        if (sent.TryGetProperty("assoc", out var assoc) && assoc.ValueKind != JsonValueKind.Null
            && (assoc.ValueKind != JsonValueKind.Number || !assoc.TryGetInt32(out side)))
        {
            return false;
        }

        if (item is null && type is null && typeName is null)
        {
            return false;
        }

        position = new Position(item, type, typeName, side);
        return true;
    }

    /// <summary>The id of a Yjs item. True with a null id when there is none; false when what is there is not an id.</summary>
    private static bool TryReadId(JsonElement position, string name, out ItemId? id)
    {
        id = null;
        if (!position.TryGetProperty(name, out var sent) || sent.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (sent.ValueKind != JsonValueKind.Object || !TryReadInteger(sent, "client", out var client) || !TryReadInteger(sent, "clock", out var clock))
        {
            return false;
        }

        id = new ItemId(client, clock);
        return true;
    }

    private static bool TryReadInteger(JsonElement id, string name, out ulong value)
    {
        value = 0;
        return id.TryGetProperty(name, out var sent) && sent.ValueKind == JsonValueKind.Number && sent.TryGetUInt64(out value) && value <= MaxInteger;
    }

    private sealed record ItemId(ulong Client, ulong Clock);

    private sealed record Position(ItemId? Item, ItemId? Type, string? TypeName, int Side)
    {
        public void WriteTo(Utf8JsonWriter writer, string name)
        {
            writer.WriteStartObject(name);
            WriteId(writer, "item", Item);
            WriteId(writer, "type", Type);
            if (TypeName is not null)
            {
                writer.WriteString("tname", TypeName);
            }

            writer.WriteNumber("assoc", Side);
            writer.WriteEndObject();
        }

        private static void WriteId(Utf8JsonWriter writer, string name, ItemId? id)
        {
            if (id is null)
            {
                return;
            }

            writer.WriteStartObject(name);
            writer.WriteNumber("client", id.Client);
            writer.WriteNumber("clock", id.Clock);
            writer.WriteEndObject();
        }
    }
}
