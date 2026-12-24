using System.Text.Json;
using Inkpact.Api.Import;

namespace Inkpact.Api.Tests.Testing;

/// <summary>
/// Pages nested as deep as the import makes them (<see cref="ContentRules.MaxBlockNesting"/>), made by the converter itself.
/// Each level is a few levels of JSON: more in all than the 64 that System.Text.Json reads and writes by default.
/// </summary>
internal static class DeepPages
{
    /// <summary>For a test that reads such a page as JSON itself.</summary>
    public static readonly JsonDocumentOptions Readable = new() { MaxDepth = 1000 };

    public static TheoryData<string> Names => ["lists", "task lists", "tables"];

    /// <summary>The document (ProseMirror JSON) of a page with one block in another to the limit, and "deepest" in the innermost.</summary>
    public static byte[] Document(string name)
    {
        var (open, close) = name switch
        {
            "lists" => ("<ul><li><p>item</p>", "</li></ul>"),
            "task lists" => ("<ul><li data-type=\"taskItem\"><p>item</p>", "</li></ul>"),
            "tables" => ("<table><tr><td><p>cell</p>", "</td></tr></table>"),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
        var html = $"{Times(open)}<p>deepest</p>{Times(close)}";

        var converted = JoplinContent.Convert(html, isHtml: true, NoResources.Instance);
        // Not one level less than was asked for, and really past the default.
        converted.Notes.ShouldBeEmpty();
        var json = converted.Document.ToUtf8Json();
        Should.Throw<JsonException>(() => JsonDocument.Parse(json));
        return json;
    }

    private static string Times(string piece) => string.Concat(Enumerable.Repeat(piece, ContentRules.MaxBlockNesting));
}
