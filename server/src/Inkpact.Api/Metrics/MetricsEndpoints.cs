using System.Net.Http.Headers;
using Inkpact.Api.Auth;
using Inkpact.Api.Crdt;
using Inkpact.Api.Sync;
using Inkpact.Api.Versions;

namespace Inkpact.Api.Metrics;

/// <summary>
/// The metrics as one text (run 2.10): what <see cref="ServerMetrics"/> counted, and how things are right now. All of it is in this
/// process, so a database that is slow or gone, or a disk that is full, does not hide it.
/// </summary>
public sealed class MetricsReport(ServerMetrics metrics, PlatformMetrics platform, SyncHub hub, YjsSidecar sidecar, AppVersion version)
{
    public string Write()
    {
        var text = new PrometheusText()
            .Gauge("inkpact_info", "The version that runs. Always 1.", "version", [(version.Text, 1)])
            .Histograms(metrics.Requests)
            .Gauge("inkpact_sync_connections", "Open sync connections: one for each tab or device that is there.", hub.OpenConnections)
            .Gauge("inkpact_open_pages", "Pages that someone has open.", hub.OpenPages)
            .Histograms(metrics.PageOpens)
            .Histograms(metrics.UpdatesStored)
            .Counters(metrics.Compactions)
            .Histograms(metrics.CompactionTime);
        if (metrics.UpdatesWaiting is { } waiting)
        {
            text.Gauge("inkpact_updates_waiting", "Changes that no compaction has folded yet, as last counted by the compaction job.", waiting);
        }

        text.Gauge("inkpact_sidecar_up", "Whether the Yjs sidecar runs.", sidecar.IsReady ? 1 : 0)
            .Counter("inkpact_sidecar_starts_total", "Times the Yjs sidecar was started. More than one is a restart.", sidecar.Starts)
            .Histograms(metrics.SidecarCalls)
            .Counters(metrics.SidecarFailures);
        if (sidecar.MemoryBytes is { } sidecarMemory)
        {
            text.Gauge("inkpact_sidecar_memory_bytes", "Memory the Yjs sidecar has in use, next to the server's own.", sidecarMemory);
        }

        text.Histograms(metrics.DatabaseCommands)
            .Counters(metrics.DatabaseFailures)
            .Counters(metrics.DatabaseTimeouts);
        if (platform.ReadConnections() is { } connections)
        {
            text.Gauge("inkpact_db_connections", "Connections to the database.", "state", [("idle", connections.Idle), ("used", connections.Used)])
                .Gauge("inkpact_db_connections_max", "The most connections to the database the server may have.", connections.Max);
        }

        return text
            .Counters(metrics.Reminders)
            .Counters(metrics.Mails)
            .Gauge("inkpact_memory_bytes", "Memory the server has in use, without the Yjs sidecar.", Environment.WorkingSet)
            .Gauge("inkpact_gc_heap_bytes", "The part of it that holds the server's objects.", GC.GetTotalMemory(forceFullCollection: false))
            .Counter("inkpact_gc_collections_total", "Garbage collections, by the oldest generation they cleaned.", "generation", Collections())
            .Counter("inkpact_gc_pause_seconds_total", "Time that garbage collections held everything up.", GC.GetTotalPauseDuration().TotalSeconds)
            .ToString();
    }

    /// <summary>.NET counts a collection of an older generation with the younger ones too; here each is counted once.</summary>
    private static List<(string, double)> Collections() =>
        [.. Enumerable.Range(0, GC.MaxGeneration + 1).Select(generation => (
            $"{generation}",
            (double)Math.Max(0, GC.CollectionCount(generation) - (generation < GC.MaxGeneration ? GC.CollectionCount(generation + 1) : 0))))];
}

public static class MetricsEndpoints
{
    public const string Path = "/metrics";

    public static IServiceCollection AddInkpactMetrics(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(MetricsOptions.From(config));
        services.AddSingleton<ServerMetrics>();
        services.AddSingleton<PlatformMetrics>();
        services.AddHostedService(provider => provider.GetRequiredService<PlatformMetrics>());
        services.AddSingleton<MetricsReport>();
        return services;
    }

    public static IEndpointRouteBuilder MapMetricsEndpoints(this IEndpointRouteBuilder app)
    {
        // Prometheus is no user and has no session: the token is what lets it in, and nothing else does, an administrator's
        // session included. Not among the requests it reports on: those are the ones people wait for.
        app.MapGet(Path, Read).AllowAnonymous().DisableHttpMetrics();
        return app;
    }

    private static IResult Read(HttpContext http, MetricsOptions options, MetricsReport report)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!options.Enabled)
        {
            return Results.Json(new ApiError("not_found"), statusCode: StatusCodes.Status404NotFound);
        }

        if (!AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization, out var header)
            || !header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
            || !options.Matches(header.Parameter))
        {
            http.Response.Headers.WWWAuthenticate = "Bearer";
            return Results.Json(new ApiError("unauthorized"), statusCode: StatusCodes.Status401Unauthorized);
        }

        return Results.Text(report.Write(), PrometheusText.ContentType);
    }
}
