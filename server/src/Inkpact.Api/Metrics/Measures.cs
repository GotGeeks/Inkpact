using System.Diagnostics;

namespace Inkpact.Api.Metrics;

/// <summary>A number that only goes up.</summary>
public sealed class Counter
{
    private long _value;

    public long Value => Interlocked.Read(ref _value);

    public void Add(long count = 1) => Interlocked.Add(ref _value, count);
}

/// <summary>How long something took, counted per <see cref="Buckets"/>. Written to from every thread without a lock.</summary>
public sealed class Histogram
{
    /// <summary>
    /// The upper bounds in seconds, the same for everything. The performance targets are among them (0.2 for a search, 0.5 for a page,
    /// 1 for someone else's change), so whether one is met can be read exactly and not only estimated.
    /// </summary>
    public static readonly IReadOnlyList<double> Buckets = [0.001, 0.005, 0.01, 0.025, 0.05, 0.1, 0.2, 0.5, 1, 2.5, 5, 10, 30];

    private readonly long[] _counts = new long[Buckets.Count + 1];
    private double _sum;

    public void Observe(double seconds)
    {
        var bucket = 0;
        while (bucket < Buckets.Count && seconds > Buckets[bucket])
        {
            bucket++;
        }

        Interlocked.Increment(ref _counts[bucket]);

        var seen = Volatile.Read(ref _sum);
        while (true)
        {
            var before = Interlocked.CompareExchange(ref _sum, seen + seconds, seen);
            if (before.Equals(seen))
            {
                return;
            }

            seen = before;
        }
    }

    /// <summary>The time since <see cref="Stopwatch.GetTimestamp"/> gave <paramref name="started"/>.</summary>
    public void ObserveSince(long started) => Observe(Stopwatch.GetElapsedTime(started).TotalSeconds);

    /// <summary>How many fell in each bucket, not added up; the last is for what took longer than every bound.</summary>
    public IReadOnlyList<long> Counts => [.. Enumerable.Range(0, _counts.Length).Select(i => Interlocked.Read(ref _counts[i]))];

    public double Sum => Volatile.Read(ref _sum);
}

/// <summary>
/// One name in the metrics, with a <typeparamref name="T"/> for each of the words its labels may have. The words are fixed when it is
/// made, and one that is not among them is not counted: so no id, address or title can ever end up in a label.
/// </summary>
public sealed class Family<T>
    where T : class, new()
{
    private readonly Dictionary<(string, string), T> _series = [];

    public Family(string name, string help)
        : this(name, help, [], [("", "")])
    {
    }

    public Family(string name, string help, string label, IEnumerable<string> words)
        : this(name, help, [label], words.Select(word => (word, "")))
    {
    }

    public Family(string name, string help, (string First, string Second) labels, IEnumerable<string> first, IReadOnlyCollection<string> second)
        : this(name, help, [labels.First, labels.Second], first.SelectMany(_ => second, (a, b) => (a, b)))
    {
    }

    private Family(string name, string help, IReadOnlyList<string> labels, IEnumerable<(string, string)> words)
    {
        (Name, Help, Labels) = (name, help, labels);
        foreach (var key in words)
        {
            _series.Add(key, new T());
        }
    }

    public string Name { get; }

    public string Help { get; }

    public IReadOnlyList<string> Labels { get; }

    /// <summary>Every one of them, also those where nothing happened yet: a line that only appears with the first failure hides that failure.</summary>
    public IEnumerable<((string First, string Second) Words, T Value)> Series => _series.Select(s => (s.Key, s.Value));

    /// <summary>The one with these words, or null when they are not on the list.</summary>
    public T? Of(string first = "", string second = "") => _series.GetValueOrDefault((first, second));
}
