using System.Text;
using Inkpact.Api.Texts;

namespace Inkpact.Api.Export;

/// <summary>
/// The <c>README.md</c> at the top of an export: what it is, when it was made and how it is laid out, in the language of the
/// person who asked (<c>export.readme.*</c>, see <see cref="ServerTexts"/>).
/// </summary>
internal static class ExportReadme
{
    /// <param name="language">As <see cref="ServerTexts.LanguageOf"/> gives it.</param>
    /// <param name="workspace">The workspace's name.</param>
    /// <param name="date">The day of the export, as <c>yyyy-MM-dd</c>.</param>
    /// <param name="pages">How many pages are in it.</param>
    /// <param name="files">How many files are in it.</param>
    /// <param name="missingFiles">Files a page uses whose bytes the store did not have, by the path they should have had.</param>
    /// <param name="unreadablePages">Pages whose content could not be read, by their path: they are there with their title and dates only.</param>
    public static string Write(
        string language,
        string workspace,
        string date,
        int pages,
        int files,
        IReadOnlyList<string> missingFiles,
        IReadOnlyList<string> unreadablePages)
    {
        string T(string key, params ReadOnlySpan<(string Name, string Value)> values) => ServerTexts.Get(language, $"export.readme.{key}", values);

        var markdown = new StringBuilder();
        markdown.Append("# ").Append(T("title")).Append("\n\n");
        // The workspace's name is someone's text: escaped, so that its Markdown or HTML shows as it is written.
        markdown.Append(T("intro", ("workspace", MarkdownInline.Plain(workspace)), ("date", date))).Append("\n\n");
        markdown.Append(T("counts", ("pages", pages.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("files", files.ToString(System.Globalization.CultureInfo.InvariantCulture)))).Append("\n\n");
        markdown.Append("- ").Append(T("pages")).Append('\n');
        markdown.Append("- ").Append(T("files")).Append('\n');
        markdown.Append("- ").Append(T("links")).Append('\n');
        markdown.Append("- ").Append(T("left")).Append('\n');

        Section(markdown, T("missingFiles"), missingFiles);
        Section(markdown, T("unreadablePages"), unreadablePages);
        return markdown.ToString();
    }

    private static void Section(StringBuilder markdown, string heading, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        markdown.Append('\n').Append(heading).Append("\n\n");
        foreach (var path in paths)
        {
            // In a code span, so that a name with Markdown in it is shown as it is: the fence longer than any run of backticks in
            // it, and a space inside the fence when the name starts or ends with one (CommonMark takes one such space off).
            var fence = new string('`', MarkdownInline.LongestBacktickRun(path) + 1);
            var pad = path.StartsWith('`') || path.EndsWith('`') ? " " : "";
            markdown.Append("- ").Append(fence).Append(pad).Append(path).Append(pad).Append(fence).Append('\n');
        }
    }
}
