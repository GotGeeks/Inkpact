using System.Globalization;
using System.Text;

namespace Inkpact.Api.Metrics;

/// <summary>
/// Writes numbers in Prometheus' text format, version 0.0.4
/// (<see href="https://prometheus.io/docs/instrumenting/exposition_formats/"/>).
/// </summary>
public sealed class PrometheusText
{
    public const string ContentType = "text/plain; version=0.0.4; charset=utf-8";

    private readonly StringBuilder _text = new();

    public override string ToString() => _text.ToString();

    public PrometheusText Gauge(string name, string help, double value) => Head(name, "gauge", help).Line(name, "", value);

    public PrometheusText Gauge(string name, string help, string label, IEnumerable<(string Word, double Value)> values) =>
        Lines(name, "gauge", help, label, values);

    public PrometheusText Counter(string name, string help, double value) => Head(name, "counter", help).Line(name, "", value);

    public PrometheusText Counter(string name, string help, string label, IEnumerable<(string Word, double Value)> values) =>
        Lines(name, "counter", help, label, values);

    public PrometheusText Counters(Family<Counter> family)
    {
        Head(family.Name, "counter", family.Help);
        foreach (var (words, counter) in family.Series)
        {
            Line(family.Name, LabelsOf(family.Labels, words), counter.Value);
        }

        return this;
    }

    public PrometheusText Histograms(Family<Histogram> family)
    {
        Head(family.Name, "histogram", family.Help);
        foreach (var (words, histogram) in family.Series)
        {
            var labels = LabelsOf(family.Labels, words);
            var before = labels.Length > 0 ? labels + "," : "";
            var sum = histogram.Sum;
            var counts = histogram.Counts;
            long total = 0;
            for (var i = 0; i < counts.Count; i++)
            {
                total += counts[i];
                var bound = i < Histogram.Buckets.Count ? Number(Histogram.Buckets[i]) : "+Inf";
                Line($"{family.Name}_bucket", $"{before}le=\"{bound}\"", total);
            }

            Line($"{family.Name}_sum", labels, sum);
            // The same number as the last bucket has, whatever was counted meanwhile: the format asks for that.
            Line($"{family.Name}_count", labels, total);
        }

        return this;
    }

    private PrometheusText Lines(string name, string type, string help, string label, IEnumerable<(string Word, double Value)> values)
    {
        Head(name, type, help);
        foreach (var (word, value) in values)
        {
            Line(name, Label(label, word), value);
        }

        return this;
    }

    private PrometheusText Head(string name, string type, string help)
    {
        _text.Append("# HELP ").Append(name).Append(' ').Append(help.Replace("\\", @"\\").Replace("\n", @"\n")).Append('\n');
        _text.Append("# TYPE ").Append(name).Append(' ').Append(type).Append('\n');
        return this;
    }

    private PrometheusText Line(string name, string labels, double value)
    {
        _text.Append(name);
        if (labels.Length > 0)
        {
            _text.Append('{').Append(labels).Append('}');
        }

        _text.Append(' ').Append(Number(value)).Append('\n');
        return this;
    }

    private static string LabelsOf(IReadOnlyList<string> names, (string First, string Second) words) => names.Count switch
    {
        0 => "",
        1 => Label(names[0], words.First),
        _ => $"{Label(names[0], words.First)},{Label(names[1], words.Second)}",
    };

    private static string Label(string name, string value) =>
        $"{name}=\"{value.Replace("\\", @"\\").Replace("\"", "\\\"").Replace("\n", @"\n")}\"";

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
