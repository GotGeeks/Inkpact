using System.Diagnostics.Metrics;

namespace Inkpact.Api.Metrics;

/// <summary>The connections to the database right now.</summary>
public readonly record struct DatabaseConnections(long Idle, long Used, long Max);

/// <summary>
/// Listens to what ASP.NET Core and Npgsql measure of themselves, to the few of those numbers that are on the list of
/// <see cref="ServerMetrics"/>. Their labels are left where they are: Npgsql's have the database's host, name and user. Only when
/// there is a token.
/// </summary>
public sealed class PlatformMetrics(ServerMetrics metrics, IMeterFactory meters, ILogger<PlatformMetrics> logger) : IHostedService, IDisposable
{
    private const string HttpMeter = "Microsoft.AspNetCore.Hosting";
    private const string RequestDuration = "http.server.request.duration";
    private const string RouteTag = "http.route";
    private const string StatusTag = "http.response.status_code";

    private const string DatabaseMeter = "Npgsql";
    private const string CommandDuration = "db.client.operation.duration";
    private const string CommandsFailed = "db.client.operation.failed";
    private const string ConnectionTimeouts = "db.client.connection.npgsql.timeouts";
    private const string ConnectionCount = "db.client.connection.count";
    private const string ConnectionMax = "db.client.connection.max";
    private const string ConnectionStateTag = "db.client.connection.state";

    private readonly Lock _reading = new();
    private MeterListener? _listener;
    private DatabaseConnections _connections;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!metrics.Enabled)
        {
            return Task.CompletedTask;
        }

        _listener = new MeterListener { InstrumentPublished = Choose };
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Take(instrument, value, tags));
        _listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => Take(instrument, value, tags));
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Take(instrument, value, tags));
        _listener.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => _listener?.Dispose();

    /// <summary>The connections as the driver counts them, without asking the database; null when it does not say.</summary>
    public DatabaseConnections? ReadConnections()
    {
        if (_listener is null)
        {
            return null;
        }

        // One at a time: the driver answers through Take, which adds up what it says about each of its pools.
        lock (_reading)
        {
            _connections = default;
            try
            {
                _listener.RecordObservableInstruments();
            }
            catch (AggregateException exception)
            {
                logger.LogDebug(exception, "The database driver did not say how many connections it has");
                return null;
            }

            return _connections;
        }
    }

    private void Choose(Instrument instrument, MeterListener listener)
    {
        // Requests of this app only: its meters come from its own factory. The database driver has one meter for the whole process.
        var wanted = instrument.Meter.Name switch
        {
            HttpMeter => instrument.Name == RequestDuration && ReferenceEquals(instrument.Meter.Scope, meters),
            DatabaseMeter => instrument.Name is CommandDuration or CommandsFailed or ConnectionTimeouts or ConnectionCount or ConnectionMax,
            _ => false,
        };
        if (wanted)
        {
            listener.EnableMeasurementEvents(instrument);
        }
    }

    private void Take(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        switch (instrument.Name)
        {
            case RequestDuration:
                metrics.Request(Find(tags, RouteTag) as string, Find(tags, StatusTag) as int? ?? 0, value);
                break;
            case CommandDuration:
                metrics.DatabaseCommands.Of()!.Observe(value);
                break;
            case CommandsFailed:
                metrics.DatabaseFailures.Of()!.Add((long)value);
                break;
            case ConnectionTimeouts:
                metrics.DatabaseTimeouts.Of()!.Add((long)value);
                break;
            case ConnectionMax:
                _connections = _connections with { Max = _connections.Max + (long)value };
                break;
            case ConnectionCount when Find(tags, ConnectionStateTag) is "idle":
                _connections = _connections with { Idle = _connections.Idle + (long)value };
                break;
            case ConnectionCount:
                _connections = _connections with { Used = _connections.Used + (long)value };
                break;
        }
    }

    private static object? Find(ReadOnlySpan<KeyValuePair<string, object?>> tags, string name)
    {
        foreach (var tag in tags)
        {
            if (tag.Key == name)
            {
                return tag.Value;
            }
        }

        return null;
    }
}
