using System.Text.Json.Serialization;

namespace Inkpact.Api.Import;

/// <summary>
/// What the other app had of an item when it was last imported, field by field (<c>import_items.base</c>): the third value
/// of a three-way comparison, next to the other app's value now and ours. Only the fields of the item's kind are set. A
/// field moves to the other app's value as soon as that value has been seen, also when the value here is kept (so it is
/// reported once); only a move that was refused leaves the notebook as it was, so the next import tries it again.
/// </summary>
public sealed record ImportBase
{
    /// <summary>The title as it became here (cleaned, and cut to the length of a title).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    /// <summary>The Joplin id of the notebook it was in; empty at the top level.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ParentId { get; init; }

    /// <summary>
    /// SHA-256, as lower-case hex, of what makes the note's content: its body, whether it is HTML, and the version of each
    /// file it uses. What tells a change of the content from the file's bookkeeping.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentKey { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsTodo { get; init; }

    /// <summary>The due date, in milliseconds since 1970 as Joplin writes it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? TodoDue { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? TodoCompleted { get; init; }

    /// <summary>The Joplin ids of the tags on the note that exist here, sorted; null on an item whose tags were never compared (run 1.15).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? TagIds { get; init; }

    /// <summary>
    /// A notebook's icon as <see cref="JexIcon.Read"/> gives it: an emoji, empty for none, or <see cref="JexIcon.Other"/>. Null on a
    /// notebook from before icons were read, whose page had none then.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Icon { get; init; }

    public string ToJson() => ImportJson.Write(this);

    public static ImportBase? FromJson(string? json) => json is null ? null : ImportJson.Read<ImportBase>(json);
}
