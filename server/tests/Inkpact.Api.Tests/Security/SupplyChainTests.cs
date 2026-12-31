using System.Text.RegularExpressions;
using Inkpact.Api.Tests.Testing;

namespace Inkpact.Api.Tests.Security;

/// <summary>What the build takes from elsewhere is named by its content, not by a name that someone else can point to something new.</summary>
public partial class SupplyChainTests
{
    [Fact]
    public void Every_action_in_a_workflow_is_named_by_its_commit()
    {
        var used = RepositoryFiles.Below(".github", "*.yml")
            .SelectMany(file => Uses().Matches(RepositoryFiles.Read(file)).Select(m => (File: file, Action: m.Groups["action"].Value)))
            .Where(use => !use.Action.StartsWith("./", StringComparison.Ordinal))
            .ToList();

        used.Count.ShouldBeGreaterThan(10); // it really found them
        used.Where(use => !Commit().IsMatch(use.Action)).ShouldBeEmpty();
    }

    [Fact]
    public void Every_image_the_server_is_built_from_or_runs_beside_is_named_by_its_digest()
    {
        var from = From().Matches(RepositoryFiles.Read("Dockerfile")).Select(m => m.Groups["image"].Value).ToList();
        from.Count.ShouldBeGreaterThan(2);
        from.ShouldAllBe(image => Digest().IsMatch(image));

        // The app's own image is a setting: whoever runs it chooses the version.
        var beside = Image().Matches(RepositoryFiles.Read("deploy/docker-compose.yml")).Select(m => m.Groups["image"].Value)
            .Where(image => !image.StartsWith("${INKPACT_IMAGE", StringComparison.Ordinal)).ToList();
        beside.ShouldHaveSingleItem().ShouldMatch(Digest().ToString());
    }

    [Fact]
    public void No_npm_package_runs_a_script_when_it_is_installed_and_a_new_version_waits_a_day()
    {
        var workspace = RepositoryFiles.Read("pnpm-workspace.yaml");

        workspace.ShouldMatch(@"(?m)^onlyBuiltDependencies: \[\]$");
        int.Parse(Regex.Match(workspace, @"(?m)^minimumReleaseAge: (\d+)$").Groups[1].Value).ShouldBeGreaterThanOrEqualTo(24 * 60);
    }

    [Fact]
    public void The_Dockerfile_names_the_full_version_of_node()
    {
        // Dependabot does not propose a tag again once its pull request was closed. One that stays the same with every
        // release (26-bookworm-slim) then never moves any more, and the image misses Node's security releases.
        var node = From().Matches(RepositoryFiles.Read("Dockerfile")).Select(match => match.Groups["image"].Value)
            .Where(image => image.StartsWith("node:", StringComparison.Ordinal)).ToList();

        node.ShouldNotBeEmpty();
        node.ShouldAllBe(image => Regex.IsMatch(image, @"^node:\d+\.\d+\.\d+-"));
        node.Distinct().ShouldHaveSingleItem();
    }

    [GeneratedRegex(@"^\s*(?:- )?uses: (?<action>\S+)", RegexOptions.Multiline)]
    private static partial Regex Uses();

    [GeneratedRegex("@[0-9a-f]{40}$")]
    private static partial Regex Commit();

    [GeneratedRegex(@"^FROM (?<image>\S+)", RegexOptions.Multiline)]
    private static partial Regex From();

    [GeneratedRegex(@"^\s*image: (?<image>\S+)", RegexOptions.Multiline)]
    private static partial Regex Image();

    [GeneratedRegex("@sha256:[0-9a-f]{64}$")]
    private static partial Regex Digest();
}
