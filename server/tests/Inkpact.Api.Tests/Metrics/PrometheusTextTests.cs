using System.Globalization;
using System.Reflection;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Inkpact.Api.Mail;
using Inkpact.Api.Metrics;
using Inkpact.Api.Tests.Testing;

namespace Inkpact.Api.Tests.Metrics;

/// <summary>Counting, and the text it becomes (run 2.10).</summary>
public class PrometheusTextTests
{
    [Fact]
    public void The_text_is_as_prometheus_describes_it()
    {
        var waits = new Family<Histogram>("waits_seconds", "How long.", "kind", ["a"]);
        waits.Of("a")!.Observe(0.2);
        waits.Of("a")!.Observe(0.3);
        waits.Of("a")!.Observe(99);
        var tries = new Family<Counter>("tries_total", "How many.", ("way", "outcome"), ["push", "mail"], ["sent"]);
        tries.Of("mail", "sent")!.Add(3);

        new PrometheusText().Gauge("up", "Whether.", 1).Counters(tries).Histograms(waits).ToString().ShouldBe("""
            # HELP up Whether.
            # TYPE up gauge
            up 1
            # HELP tries_total How many.
            # TYPE tries_total counter
            tries_total{way="push",outcome="sent"} 0
            tries_total{way="mail",outcome="sent"} 3
            # HELP waits_seconds How long.
            # TYPE waits_seconds histogram
            waits_seconds_bucket{kind="a",le="0.001"} 0
            waits_seconds_bucket{kind="a",le="0.005"} 0
            waits_seconds_bucket{kind="a",le="0.01"} 0
            waits_seconds_bucket{kind="a",le="0.025"} 0
            waits_seconds_bucket{kind="a",le="0.05"} 0
            waits_seconds_bucket{kind="a",le="0.1"} 0
            waits_seconds_bucket{kind="a",le="0.2"} 1
            waits_seconds_bucket{kind="a",le="0.5"} 2
            waits_seconds_bucket{kind="a",le="1"} 2
            waits_seconds_bucket{kind="a",le="2.5"} 2
            waits_seconds_bucket{kind="a",le="5"} 2
            waits_seconds_bucket{kind="a",le="10"} 2
            waits_seconds_bucket{kind="a",le="30"} 2
            waits_seconds_bucket{kind="a",le="+Inf"} 3
            waits_seconds_sum{kind="a"} 99.5
            waits_seconds_count{kind="a"} 3

            """.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Numbers_do_not_follow_the_language_of_the_server()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("nl-NL");
            MetricsText.Parse(new PrometheusText().Gauge("half", "Half.", 1234567.5).Gauge("tiny", "Tiny.", 0.00000125).ToString())["half"].ShouldBe(1234567.5);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void What_would_end_a_label_or_a_line_is_written_out()
    {
        const string Odd = "a \"quote\", a \\ and a\nline";

        var text = new PrometheusText().Gauge("odd", "Two\nlines and a \\.", "word", [(Odd, 1)]).ToString();

        text.ShouldContain("# HELP odd Two\\nlines and a \\\\.\n");
        text.ShouldContain("odd{word=\"a \\\"quote\\\", a \\\\ and a\\nline\"} 1\n");
    }

    [Fact]
    public void A_word_that_is_not_on_the_list_is_not_counted()
    {
        var family = new Family<Counter>("tries_total", "How many.", "outcome", ["sent"]);

        family.Of("someone@example.com").ShouldBeNull();
        family.Of("sent", "someone@example.com").ShouldBeNull();

        family.Series.Count().ShouldBe(1);
    }

    [Property]
    public FsCheck.Property Every_time_falls_in_one_bucket_and_none_is_lost() =>
        Prop.ForAll(Gen.Choose(0, 40_000).Select(ms => ms / 1000.0).ListOf().ToArbitrary(), times =>
        {
            var family = new Family<Histogram>("waits_seconds", "How long.");
            foreach (var time in times)
            {
                family.Of()!.Observe(time);
            }

            var text = MetricsText.Parse(new PrometheusText().Histograms(family).ToString());
            text["waits_seconds_count"].ShouldBe(times.Count);
            text["waits_seconds_sum"].ShouldBe(times.Sum(), 0.0001);
            foreach (var bound in Histogram.Buckets)
            {
                text["waits_seconds_bucket", bound.ToString(CultureInfo.InvariantCulture)].ShouldBe(times.Count(t => t <= bound));
            }
        });

    [Fact]
    public async Task Threads_that_count_at_once_lose_nothing_and_every_text_read_meanwhile_is_right()
    {
        var family = new Family<Histogram>("waits_seconds", "How long.");
        var counting = Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 100_000; i++)
            {
                family.Of()!.Observe(0.5);
            }
        })).ToList();

        while (!counting.TrueForAll(t => t.IsCompleted))
        {
            // Its count is that of its last bucket, or the parser says so.
            MetricsText.Parse(new PrometheusText().Histograms(family).ToString());
        }

        await Task.WhenAll(counting);
        var text = MetricsText.Parse(new PrometheusText().Histograms(family).ToString());
        text["waits_seconds_count"].ShouldBe(600_000);
        text["waits_seconds_sum"].ShouldBe(300_000);
    }

    [Theory]
    [InlineData(null, "web")]
    [InlineData("{*path:nonfile}", "web")]
    [InlineData("/api/{**path}", "api")]
    [InlineData("/api/pages/{pageId}", "api")]
    [InlineData("/api/workspaces/{workspaceId}/search", "search")]
    [InlineData("/api/workspaces/{workspaceId}/export", "files")]
    [InlineData("/api/workspaces/{workspaceId}/imports/joplin", "files")]
    [InlineData("/api/links/{linkId}/pages/{pageId}/attachments", "files")]
    public void A_route_belongs_to_one_area(string? route, string area) => ServerMetrics.Areas.Of(route).ShouldBe(area);

    [Fact]
    public void Every_reason_a_mail_can_fail_for_is_counted()
    {
        var reasons = typeof(MailFailureReasons).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();

        reasons.Count.ShouldBeGreaterThan(5);
        MailFailureReasons.All.ShouldBe(reasons, ignoreOrder: true);
    }
}
