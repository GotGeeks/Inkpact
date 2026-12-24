using System.Text.Json;

namespace Inkpact.Api.Crdt;

/// <summary>
/// Reads a page's document as the sidecar writes it (<see cref="YjsRead.Json"/>). Everything that parses page content goes
/// through here: with the default depth of System.Text.Json (64) a page with lists 15 deep cannot be read.
/// </summary>
internal static class DocumentJson
{
    /// <summary>
    /// More than the sidecar writes: it follows a page 200 nodes deep (<c>read.ts</c>), and a node is two levels of JSON (the
    /// node and its <c>content</c>), with a few more for the attributes and marks of the innermost one.
    /// </summary>
    public const int MaxDepth = 1000;

    private static readonly JsonDocumentOptions Options = new() { MaxDepth = MaxDepth };

    /// <exception cref="JsonException">It is not JSON, or nested deeper than <see cref="MaxDepth"/>.</exception>
    public static JsonDocument Parse(ReadOnlyMemory<byte> json) => JsonDocument.Parse(json, Options);
}
