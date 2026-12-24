using System.Globalization;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace Inkpact.Api.Tests.Testing;

/// <summary>One line with a number: <c>name{label="word"} value</c>.</summary>
public sealed record Sample(string Name, IReadOnlyDictionary<string, string> Labels, double Value);

/// <summary>One name with its type and its lines.</summary>
public sealed record MetricFamily(string Name, string Type, string Help, List<Sample> Samples);

/// <summary>
/// Reads Prometheus' text format, as strictly as its description is written
/// (https://prometheus.io/docs/instrumenting/exposition_formats/): any line that is not right fails the test.
/// </summary>
public sealed partial class MetricsText
{
    public const string Token = "a-token-of-the-tests";

    private readonly Dictionary<string, MetricFamily> _families = [];

    public IReadOnlyCollection<MetricFamily> Families => _families.Values;

    public static async Task<HttpResponseMessage> AskAsync(HttpClient client, string? authorization = $"Bearer {Token}")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/metrics");
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization).ShouldBeTrue();
        }

        return await client.SendAsync(request);
    }

    public static async Task<MetricsText> ReadAsync(HttpClient client, string token = Token)
    {
        using var response = await AskAsync(client, $"Bearer {token}");
        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK);
        response.Content.Headers.ContentType.ShouldBe(MediaTypeHeaderValue.Parse("text/plain; version=0.0.4; charset=utf-8"));
        return Parse(await response.Content.ReadAsStringAsync());
    }

    public static MetricsText Parse(string text)
    {
        var result = new MetricsText();
        text.ShouldEndWith("\n");
        text.ShouldNotContain("\r");
        MetricFamily? family = null;
        var lines = text[..^1].Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (Help().Match(lines[i]) is { Success: true } help)
            {
                var type = Type().Match(lines[++i]);
                type.Success.ShouldBeTrue(lines[i]);
                type.Groups[1].Value.ShouldBe(help.Groups[1].Value);
                family = new MetricFamily(help.Groups[1].Value, type.Groups[2].Value, help.Groups[2].Value, []);
                result._families.TryAdd(family.Name, family).ShouldBeTrue($"{family.Name} is there twice");
                continue;
            }

            var line = Line().Match(lines[i]);
            line.Success.ShouldBeTrue($"not a line of the format: {lines[i]}");
            family.ShouldNotBeNull();
            var name = line.Groups[1].Value;
            (family.Type == "histogram" ? new[] { "_bucket", "_sum", "_count" }.Select(s => family.Name + s) : [family.Name]).ShouldContain(name);
            var labels = Label().Matches(line.Groups[2].Value).ToDictionary(
                m => m.Groups[1].Value, m => m.Groups[2].Value.Replace("\\\"", "\"").Replace("\\n", "\n").Replace(@"\\", "\\"));
            // Not ShouldNotContain: it compiles its expression for every line, which made one reading take seconds in CI.
            family.Samples.Any(s => s.Name == name && s.Labels.SequenceEqual(labels)).ShouldBeFalse($"twice: {lines[i]}");
            family.Samples.Add(new Sample(name, labels, line.Groups[3].Value == "+Inf" ? double.PositiveInfinity : double.Parse(line.Groups[3].Value, CultureInfo.InvariantCulture)));
        }

        foreach (var each in result.Families)
        {
            each.Samples.ShouldNotBeEmpty(each.Name);
            Check(each);
        }

        return result;
    }

    /// <summary>The one line with this name and these words, in the order of the labels.</summary>
    public double this[string name, params string[] words] =>
        _families.Values.SelectMany(f => f.Samples)
            .Where(s => s.Name == name && s.Labels.Values.SequenceEqual(words))
            .ShouldHaveSingleItem($"{name} {string.Join(' ', words)}").Value;

    public bool Has(string name) => _families.ContainsKey(name);

    private static void Check(MetricFamily family)
    {
        if (family.Type == "counter")
        {
            family.Name.ShouldEndWith("_total");
            family.Samples.ShouldAllBe(s => s.Value >= 0);
        }

        if (family.Type != "histogram")
        {
            return;
        }

        foreach (var series in family.Samples.GroupBy(s => string.Join(',', s.Labels.Where(l => l.Key != "le").Select(l => $"{l.Key}={l.Value}"))))
        {
            var buckets = series.Where(s => s.Name.EndsWith("_bucket", StringComparison.Ordinal)).ToList();
            var bounds = buckets.Select(b => b.Labels["le"] == "+Inf" ? double.PositiveInfinity : double.Parse(b.Labels["le"], CultureInfo.InvariantCulture)).ToList();
            bounds.ShouldBe(bounds.Distinct().Order());
            bounds[^1].ShouldBe(double.PositiveInfinity);
            buckets.Select(b => b.Value).ShouldBe(buckets.Select(b => b.Value).Order(), "a bucket holds what the smaller ones hold");
            series.Single(s => s.Name.EndsWith("_count", StringComparison.Ordinal)).Value.ShouldBe(buckets[^1].Value);
            series.Count(s => s.Name.EndsWith("_sum", StringComparison.Ordinal)).ShouldBe(1);
        }
    }

    [GeneratedRegex(@"^# HELP ([a-zA-Z_:][a-zA-Z0-9_:]*) (\S.*)$")]
    private static partial Regex Help();

    [GeneratedRegex("^# TYPE ([a-zA-Z_:][a-zA-Z0-9_:]*) (counter|gauge|histogram)$")]
    private static partial Regex Type();

    [GeneratedRegex(@"^([a-zA-Z_:][a-zA-Z0-9_:]*)(?:\{((?:[a-zA-Z_][a-zA-Z0-9_]*=""(?:[^""\\\n]|\\[\\""n])*"",?)+)(?<!,)\})? (\+Inf|-?[0-9]+(?:\.[0-9]+)?(?:E[+-][0-9]+)?)$")]
    private static partial Regex Line();

    [GeneratedRegex(@"([a-zA-Z_][a-zA-Z0-9_]*)=""((?:[^""\\\n]|\\[\\""n])*)""")]
    private static partial Regex Label();
}
