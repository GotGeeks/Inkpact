using System.Text.Json;
using Inkpact.Api.Pages;

namespace Inkpact.Api.Import;

/// <summary>
/// The icon of a Joplin notebook: JSON with an emoji, or with a picture in <c>dataUrl</c>. A page here has an emoji or nothing, so a
/// picture is not kept, and the report says so (issue 54). Read as one of three: the emoji, <see cref="None"/>, or <see cref="Other"/>,
/// which the item's base keeps too, so that a picture is reported once.
/// </summary>
internal static class JexIcon
{
    public const string None = "";

    /// <summary>An icon that a page cannot have: a picture, or something that is not one emoji.</summary>
    public const string Other = "other";

    // Joplin's FolderIconType: 1 is an emoji, 2 a picture. An older export has no type.
    private const int EmojiType = 1;

    public static string Read(string json)
    {
        if (json.Length == 0)
        {
            return None;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Other;
            }

            var emoji = Text(root, "emoji");
            var type = root.TryGetProperty("type", out var given) && given.ValueKind == JsonValueKind.Number && given.TryGetInt32(out var number)
                ? number
                : EmojiType;
            if (type == EmojiType && emoji.Length > 0)
            {
                return PageIcon.Clean(emoji) ?? Other;
            }

            return emoji.Length == 0 && Text(root, "dataUrl").Length == 0 && Text(root, "name").Length == 0 ? None : Other;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Not JSON, or text that is no text (half a character).
            return Other;
        }
    }

    /// <summary>The icon a page gets for what <see cref="Read"/> gave; nothing for an item from before icons were read (null).</summary>
    public static string? ForPage(string? icon) => icon is null or None or Other ? null : icon;

    private static string Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
}
