using System.Text.Json;
using Inkpact.Api.Sync;

namespace Inkpact.Api.Tests.Testing;

/// <summary>What a client is told about someone on a page (run 2.7), read from the state the hub relayed.</summary>
public sealed record SeenPresence(ulong ClientId, ulong Clock, string? Key, string? Kind, string? Name, bool HasCursor)
{
    public static SeenPresence Of(AwarenessEntry entry)
    {
        using var state = JsonDocument.Parse(entry.State);
        if (state.RootElement.ValueKind == JsonValueKind.Null)
        {
            return new SeenPresence(entry.ClientId, entry.Clock, null, null, null, false);
        }

        // Nothing else a client put in its state may come through.
        state.RootElement.EnumerateObject().Select(p => p.Name).ShouldBeSubsetOf(["who", "cursor"]);
        var who = state.RootElement.GetProperty("who");
        who.EnumerateObject().Select(p => p.Name).ShouldBeSubsetOf(["key", "kind", "name"]);
        return new SeenPresence(
            entry.ClientId, entry.Clock, who.GetProperty("key").GetString(), who.GetProperty("kind").GetString(),
            who.TryGetProperty("name", out var name) ? name.GetString() : null, state.RootElement.TryGetProperty("cursor", out _));
    }

    public static IReadOnlyList<SeenPresence> Read(ReadOnlyMemory<byte> update) => [.. AwarenessEntry.Parse(update).Select(Of)];

    public static IReadOnlyList<SeenPresence> Read(Received received)
    {
        received.Type.ShouldBe(MessageType.Awareness, received.ToString());
        return Read(received.Payload);
    }

    /// <summary>A client's state with a caret from these two positions, as JSON.</summary>
    public static string StateWithCaret(string anchor, string head) => "{\"cursor\":" + Caret(anchor, head) + "}";

    public static string Caret(string anchor, string head) => "{\"anchor\":" + anchor + ",\"head\":" + head + "}";

    /// <summary>A caret as the editor's plugin sends it.</summary>
    public const string Cursor = """{"anchor":{"type":null,"tname":null,"item":{"client":7,"clock":3},"assoc":0},"head":{"type":null,"tname":null,"item":{"client":7,"clock":9},"assoc":-1}}""";
}
