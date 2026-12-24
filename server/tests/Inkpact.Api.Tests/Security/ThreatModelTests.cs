using System.Text.RegularExpressions;
using Inkpact.Api.Tests.Testing;

namespace Inkpact.Api.Tests.Security;

/// <summary>
/// The threat model says for each point where the code is and which test notices when it breaks. This keeps that true: a test that is
/// renamed or removed, or a point without either, fails here.
/// </summary>
public partial class ThreatModelTests
{
    private const string Document = "docs/threat-model.md";

    private static readonly string Text = RepositoryFiles.Read(Document);

    private static readonly IReadOnlyList<Row> Rows =
        [.. TableRow().Matches(Text).Select(m => new Row(m.Groups["id"].Value, m.Groups["code"].Value, m.Groups["tests"].Value))];

    [Fact]
    public void Every_point_has_one_row_in_the_table_and_every_row_a_point()
    {
        var points = Point().Matches(Text).Select(m => m.Groups["id"].Value).ToList();

        points.ShouldNotBeEmpty();
        points.ShouldBeUnique();
        Rows.Select(r => r.Id).ShouldBe(points);
    }

    [Fact]
    public void Every_row_names_code_that_exists()
    {
        foreach (var row in Rows)
        {
            var files = Link().Matches(row.Code).Select(m => m.Groups["path"].Value).ToList();
            files.ShouldNotBeEmpty(row.Id);
            files.ShouldAllBe(file => File.Exists(RepositoryFiles.PathOf(file)), row.Id);
        }
    }

    [Fact]
    public void Every_row_names_tests_that_exist()
    {
        foreach (var row in Rows)
        {
            var tests = row.Tests.Split("<br>");
            foreach (var test in tests)
            {
                IsATest(test).ShouldBeTrue($"{row.Id}: {test}");
            }
        }
    }

    [Theory]
    [InlineData("[ThreatModelTests](../server/tests/Inkpact.Api.Tests/Security/ThreatModelTests.cs): `Every_row_names_code_that_exists`", true)]
    [InlineData("[ThreatModelTests](../server/tests/Inkpact.Api.Tests/Security/ThreatModelTests.cs): `Every_row_names_code`", false)]
    [InlineData("[ThreatModelTests](../server/tests/Inkpact.Api.Tests/Security/ThreatModelTests.cs): `IsATest`", false)]
    [InlineData("[OtherTests](../server/tests/Inkpact.Api.Tests/Security/ThreatModelTests.cs): `Every_row_names_code_that_exists`", false)]
    [InlineData("[ThreatModelTests](../server/tests/Inkpact.Api.Tests/Gone/ThreatModelTests.cs): `Every_row_names_code_that_exists`", false)]
    [InlineData("[router.test.ts](../web/src/router.test.ts): \"never follows a redirect to another site\"", true)]
    [InlineData("[router.test.ts](../web/src/router.test.ts): \"never follows a redirect\"", false)]
    [InlineData("a test somewhere", false)]
    public void A_test_that_is_not_there_is_noticed(string test, bool exists) => IsATest(test).ShouldBe(exists);

    private static bool IsATest(string test)
    {
        var match = NamedTest().Match(test);
        if (!match.Success || !File.Exists(RepositoryFiles.PathOf(match.Groups["path"].Value)))
        {
            return false;
        }

        var source = RepositoryFiles.Read(match.Groups["path"].Value);
        if (match.Groups["title"].Success)
        {
            return Regex.IsMatch(source, $@"\b(it|test)(\.each\(.*\))?\(\s*(['""`]){Regex.Escape(match.Groups["title"].Value)}\3");
        }

        return Regex.IsMatch(source, $@"\bclass {match.Groups["name"].Value}\b")
            && Regex.IsMatch(source, $@"^    public (async Task|void|Task|Property) {match.Groups["method"].Value}\(", RegexOptions.Multiline);
    }

    private sealed record Row(string Id, string Code, string Tests);

    [GeneratedRegex(@"^- \*\*(?<id>[A-Z]\d+)\. ", RegexOptions.Multiline)]
    private static partial Regex Point();

    [GeneratedRegex(@"^\| (?<id>[A-Z]\d+) \| (?<code>[^|]*) \| (?<tests>[^|]*) \|$", RegexOptions.Multiline)]
    private static partial Regex TableRow();

    [GeneratedRegex(@"\]\(\.\./(?<path>[^)]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"^\[(?<name>[^\]]+)\]\(\.\./(?<path>[^)]+)\): (`(?<method>\w+)`|""(?<title>.+)"")$")]
    private static partial Regex NamedTest();
}
