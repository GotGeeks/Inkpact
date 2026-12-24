using System.Text.Json;
using System.Text.RegularExpressions;

namespace Inkpact.Api.Texts;

/// <summary>
/// The few texts the server writes itself, as nobody's browser can: the README of an export and the mails (run 2.10). The words are
/// the client's own (<c>en.json</c> and <c>nl.json</c>, built into the server), so the server writes no language of its own.
/// English is the fallback.
/// </summary>
internal static partial class ServerTexts
{
    public const string Fallback = "en";

    internal static readonly string[] Languages = ["en", "nl"];

    private static readonly Lazy<IReadOnlyDictionary<string, JsonElement>> Texts = new(() =>
        Languages.ToDictionary(language => language, Load));

    /// <summary>The language to write in: the one asked for when there is a text in it, otherwise English.</summary>
    public static string LanguageOf(string? requested) =>
        Languages.FirstOrDefault(l => string.Equals(l, requested, StringComparison.OrdinalIgnoreCase)) ?? Fallback;

    /// <param name="language">As <see cref="LanguageOf"/> gives it.</param>
    /// <param name="key">The key in the client's files, such as <c>export.readme.title</c>.</param>
    /// <param name="values">What goes in the places between braces.</param>
    public static string Get(string language, string key, params ReadOnlySpan<(string Name, string Value)> values)
    {
        var text = Find(language, key) ?? Find(Fallback, key) ?? key;
        var given = values.ToArray();
        // One pass, so that a value with a placeholder in it (a workspace called "{date}") is not filled in again.
        return Placeholder().Replace(text, m => given.FirstOrDefault(v => v.Name == m.Groups[1].Value) is { Name: not null } found ? found.Value : m.Value);
    }

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Placeholder();

    internal static string? Find(string language, string key)
    {
        var element = Texts.Value[language];
        foreach (var part in key.Split('.'))
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(part, out element))
            {
                return null;
            }
        }

        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }

    private static JsonElement Load(string language)
    {
        using var stream = typeof(ServerTexts).Assembly.GetManifestResourceStream($"Inkpact.Api.Texts.{language}.json")
            ?? throw new InvalidOperationException($"The text file for '{language}' is not built into the server.");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }
}
