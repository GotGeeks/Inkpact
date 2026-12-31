using System.Net;
using System.Net.Http.Json;
using System.Text;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.Metrics;
using Inkpact.Api.Reminders;
using Inkpact.Api.Tests.Mail;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Metrics;

/// <summary>The metrics of the real app (run 2.10): who may read them, and that each part of the app shows up in them.</summary>
public class MetricsEndpointTests(PostgresFixture postgres) : MailTestBase(postgres)
{
    private readonly FakePushService _push = new();

    protected override HttpMessageHandler PushService => _push;

    protected override IReadOnlyDictionary<string, string> Settings =>
        new Dictionary<string, string>(base.Settings!) { ["Metrics:Token"] = MetricsText.Token };

    private Task<MetricsText> ReadAsync() => MetricsText.ReadAsync(Factory.CreateClient());

    /// <summary>A request is counted when it has ended, which may be a moment after its answer is here.</summary>
    private async Task<MetricsText> ReadUntilAsync(Func<MetricsText, bool> there)
    {
        for (var i = 0; i < 100; i++)
        {
            var text = await ReadAsync();
            if (there(text))
            {
                return text;
            }

            await Task.Delay(50);
        }

        return await ReadAsync();
    }

    /// <summary>All requests counted so far, once no more of them come in.</summary>
    private async Task<double> AllRequestsAsync()
    {
        static double Sum(MetricsText text) =>
            text.Families.SelectMany(f => f.Samples).Where(s => s.Name == "inkpact_http_request_duration_seconds_count").Sum(s => s.Value);

        var count = Sum(await ReadAsync());
        while (true)
        {
            await Task.Delay(250);
            var next = Sum(await ReadAsync());
            if (next.Equals(count))
            {
                return count;
            }

            count = next;
        }
    }

    private static double Requests(MetricsText text, string area, string status) =>
        text["inkpact_http_request_duration_seconds_count", area, status];

    // ---- who may read them -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer")]
    [InlineData("Bearer ")]
    [InlineData("Bearer a-token-of-the-test")]
    [InlineData("Bearer A-TOKEN-OF-THE-TESTS")]
    [InlineData("Basic a-token-of-the-tests")]
    [InlineData("a-token-of-the-tests")]
    public async Task Only_the_token_opens_them(string? authorization)
    {
        using var stranger = Factory.CreateClient();

        using var refused = await MetricsText.AskAsync(stranger, authorization);
        refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        refused.Headers.WwwAuthenticate.ToString().ShouldBe("Bearer");
        (await refused.Content.ReadAsStringAsync()).ShouldBe("{\"code\":\"unauthorized\"}");

        using var opened = await MetricsText.AskAsync(stranger, $"bearer {MetricsText.Token}");
        opened.StatusCode.ShouldBe(HttpStatusCode.OK);
        opened.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task An_administrator_who_is_signed_in_needs_the_token_too_and_the_address_does_not_take_it()
    {
        using var refused = await Jos.Http.GetAsync($"/metrics?token={MetricsText.Token}");

        refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Without_a_token_in_the_settings_the_address_is_not_there_and_nothing_listens()
    {
        await using var factory = new InkpactFactory(await CreateDatabaseAsync(), settings: new Dictionary<string, string> { ["Metrics:Token"] = "" });
        using var client = factory.CreateClient();
        foreach (var authorization in new[] { null, "Bearer", $"Bearer {MetricsText.Token}" })
        {
            using var response = await MetricsText.AskAsync(client, authorization);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await response.Content.ReadAsStringAsync()).ShouldBe("{\"code\":\"not_found\"}");
        }

        (await client.GetAsync("/api/auth/state")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var metrics = factory.Services.GetRequiredService<ServerMetrics>();
        await Task.Delay(200);
        metrics.Requests.Series.Sum(s => s.Value.Counts.Sum()).ShouldBe(0);
        metrics.DatabaseCommands.Of()!.Counts.Sum().ShouldBe(0);
    }

    [Fact]
    public async Task A_token_that_is_too_short_stops_the_app()
    {
        await using var factory = new InkpactFactory(await CreateDatabaseAsync(), settings: new Dictionary<string, string> { ["Metrics:Token"] = "secret" });

        Should.Throw<InvalidOperationException>(factory.CreateClient).Message.ShouldContain("Metrics:Token");
    }

    // ---- what is in them -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Requests_are_counted_by_what_they_were_for_and_the_kind_of_answer()
    {
        var before = await ReadAsync();
        (await Jos.Http.GetAsync($"/api/workspaces/{WorkspaceId}/search?q=milk")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Jos.Http.GetAsync($"/api/pages/{Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Jos.Http.GetAsync("/api/attachments/limits")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Jos.Http.GetAsync("/assets/nothing.js")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Jos.Http.GetAsync("/api/health")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Jos.Http.GetAsync("/api/health/ready")).StatusCode.ShouldBe(HttpStatusCode.OK);

        double Added(MetricsText after, string area, string status) => Requests(after, area, status) - Requests(before, area, status);
        var after = await ReadUntilAsync(text => Added(text, "web", "4xx") == 1 && Added(text, "files", "2xx") == 1);
        Added(after, "search", "2xx").ShouldBe(1);
        Added(after, "api", "4xx").ShouldBe(1);
        Added(after, "files", "2xx").ShouldBe(1);
        Added(after, "web", "4xx").ShouldBe(1);
        // Neither the health checks nor reading this: what set up the test may still have been counted after the first look.
        Added(after, "api", "2xx").ShouldBeLessThanOrEqualTo(1);
        Added(after, "web", "2xx").ShouldBe(0);
    }

    [Fact]
    public async Task Another_app_in_the_same_process_is_not_in_it()
    {
        await using var other = new InkpactFactory(await CreateDatabaseAsync());
        using var client = other.CreateClient();
        var before = await AllRequestsAsync();

        (await client.GetAsync("/api/auth/state")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await AllRequestsAsync()).ShouldBe(before);
    }

    [Fact]
    public void Only_searching_counts_as_searching()
    {
        var routes = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText!).ToList();

        routes.Where(r => ServerMetrics.Areas.Of(r) == ServerMetrics.Areas.Search).Distinct().ShouldBe(["/api/workspaces/{workspaceId}/search"]);
        routes.Where(r => ServerMetrics.Areas.Of(r) == ServerMetrics.Areas.Web && r.StartsWith("/api", StringComparison.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Sync_shows_who_is_there_what_is_open_and_how_long_a_change_takes()
    {
        var second = await PageAsync(Notebook, "Chores");
        (await ReadAsync())["inkpact_sync_connections"].ShouldBe(0);
        var requests = await AllRequestsAsync();
        await using (var laptop = await Jos.ConnectAsync())
        await using (var phone = await Jos.ConnectAsync())
        {
            await laptop.JoinAsync(Grandchild);
            await phone.JoinAsync(Grandchild);
            await phone.JoinAsync(second);
            await laptop.SendUpdateAsync(Grandchild, [1, 2, 3]);
            (await phone.ReceiveAsync()).Payload.ShouldBe([1, 2, 3]);

            var text = await ReadUntilAsync(t => t["inkpact_sync_update_duration_seconds_count"] == 1);
            text["inkpact_sync_connections"].ShouldBe(2);
            text["inkpact_open_pages"].ShouldBe(2);
            text["inkpact_page_open_duration_seconds_count"].ShouldBe(3);
            text["inkpact_page_open_duration_seconds_sum"].ShouldBeGreaterThan(0);
            text["inkpact_sync_update_duration_seconds_count"].ShouldBe(1);
            text["inkpact_sync_update_duration_seconds_sum"].ShouldBeInRange(0.000001, 60);
        }

        var after = await ReadUntilAsync(t => t["inkpact_sync_connections"] == 0);
        after["inkpact_sync_connections"].ShouldBe(0);
        after["inkpact_open_pages"].ShouldBe(0);
        // A connection of an hour is no request that took an hour.
        (await AllRequestsAsync()).ShouldBe(requests);
    }

    [Fact]
    public async Task A_change_that_is_refused_is_not_counted_as_stored()
    {
        var reader = await PersonAsync("Reader", WorkspaceRole.Viewer);
        await using var socket = await reader.User.ConnectAsync();
        await socket.JoinAsync(Grandchild);
        await socket.SendUpdateAsync(Grandchild, [1, 2, 3]);
        (await socket.ReceiveAsync()).Code.ShouldBe("read_only");

        (await ReadAsync())["inkpact_sync_update_duration_seconds_count"].ShouldBe(0);
    }

    [Fact]
    public async Task The_database_is_there_without_its_name_or_address()
    {
        var text = await ReadAsync();

        text["inkpact_db_command_duration_seconds_count"].ShouldBeGreaterThan(5);
        text["inkpact_db_connections_max"].ShouldBeGreaterThanOrEqualTo(1);
        (text["inkpact_db_connections", "idle"] + text["inkpact_db_connections", "used"]).ShouldBeGreaterThanOrEqualTo(1);

        var failed = text["inkpact_db_commands_failed_total"];
        await UseDbAsync(async db => await Should.ThrowAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlRawAsync("select nothing")));
        (await ReadAsync())["inkpact_db_commands_failed_total"].ShouldBeGreaterThan(failed);
    }

    [Fact]
    public async Task Without_the_sidecar_it_says_so_and_a_compaction_that_waits_for_it_is_counted()
    {
        var second = await PageAsync(Notebook, "Chores");
        await UseDbAsync(db =>
        {
            db.PageUpdates.Add(new PageUpdate { PageId = Grandchild, UserId = Jos.UserId, Data = [0, 0], CreatedAt = Time.GetUtcNow() });
            return db.SaveChangesAsync();
        });
        var compactor = Factory.Services.GetRequiredService<Compactor>();
        (await compactor.CompactAsync(Grandchild, default)).ShouldBe(CompactionResult.Unavailable);
        (await compactor.CompactAsync(second, default)).ShouldBe(CompactionResult.NothingToDo);

        var text = await ReadAsync();
        text["inkpact_sidecar_up"].ShouldBe(0);
        text["inkpact_sidecar_starts_total"].ShouldBe(0);
        text.Has("inkpact_sidecar_memory_bytes").ShouldBeFalse();
        text["inkpact_sidecar_calls_failed_total", "unavailable"].ShouldBe(1);
        text["inkpact_sidecar_call_duration_seconds_count", "compact"].ShouldBe(0, "nothing was asked, so nothing took any time");
        text["inkpact_compactions_total", "unavailable"].ShouldBe(1);
        text["inkpact_compactions_total", "nothing_to_do"].ShouldBe(1);
        text["inkpact_compaction_duration_seconds_count"].ShouldBe(0);
        text.Has("inkpact_updates_waiting").ShouldBeFalse("the job does not run");
    }

    [Fact]
    public async Task Reminders_and_mails_are_counted_by_what_became_of_them()
    {
        await AddRobinAsync();
        (await Robin.User.Http.PutJsonAsync("/api/account/mail/reminders", new { language = "en", timeZone = "UTC" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var due = Time.GetUtcNow().AddHours(1);
        (await Robin.User.Http.PatchJsonAsync($"/api/pages/{RobinsPageId}/todo", new { isTodo = true, dueAt = due })).StatusCode.ShouldBe(HttpStatusCode.OK);
        Time.Advance(TimeSpan.FromMinutes(61));
        Server.DropsAt = "RCPT";
        await Factory.Services.GetRequiredService<ReminderDelivery>().DeliverDueAsync();
        await Factory.Services.GetRequiredService<ReminderMail>().DeliverDueAsync();
        Server.DropsAt = null;
        Time.Advance(TimeSpan.FromMinutes(2));
        await Factory.Services.GetRequiredService<ReminderMail>().DeliverDueAsync();

        var text = await ReadAsync();
        text["inkpact_reminders_total", "push", "not_sent"].ShouldBe(1, "Robin has no device");
        text["inkpact_reminders_total", "mail", "try_again"].ShouldBe(1);
        text["inkpact_reminders_total", "mail", "sent"].ShouldBe(1);
        text["inkpact_reminders_total", "mail", "given_up"].ShouldBe(0);
        text["inkpact_mails_total", "unreachable"].ShouldBe(1);
        text["inkpact_mails_total", "sent"].ShouldBe(1);
    }

    [Fact]
    public async Task The_server_itself_is_in_it()
    {
        var text = await ReadAsync();

        text["inkpact_info", "0.0.0-dev"].ShouldBe(1);
        text["inkpact_memory_bytes"].ShouldBeGreaterThan(10_000_000);
        text["inkpact_gc_heap_bytes"].ShouldBeInRange(100_000, text["inkpact_memory_bytes"] * 4);
        text["inkpact_gc_pause_seconds_total"].ShouldBeGreaterThanOrEqualTo(0);
        text.Families.Single(f => f.Name == "inkpact_gc_collections_total").Samples.Select(s => s.Labels["generation"]).ShouldBe(["0", "1", "2"]);
    }

    // ---- when things go wrong --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task It_answers_while_the_database_does_not_and_never_asks_it_anything()
    {
        await UseDbAsync(async db =>
        {
            // Holds what every request of the app would need.
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("lock table users, sessions, pages, page_updates in access exclusive mode");
            for (var i = 0; i < 20; i++)
            {
                // A question to the database would wait for the lock until its 30 seconds are over.
                var clock = System.Diagnostics.Stopwatch.StartNew();
                await ReadAsync();
                clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
            }

            return 0;
        });
    }

    [Fact]
    public async Task The_connections_are_those_of_now_and_do_not_add_up_with_every_reading()
    {
        var platform = Factory.Services.GetRequiredService<PlatformMetrics>();
        var first = platform.ReadConnections()!.Value;
        for (var i = 0; i < 1000; i++)
        {
            platform.ReadConnections().ShouldNotBeNull();
        }

        // Other tests in this process open pools of their own, so it may grow; adding up would make it a thousand times as many.
        platform.ReadConnections()!.Value.Max.ShouldBeInRange(1, first.Max * 100);
    }
}

/// <summary>With the real sidecar and the compaction job.</summary>
public class MetricsSidecarTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_sidecar_and_the_compaction_are_in_it()
    {
        await using var factory = new InkpactFactory(
            await postgres.CreateMigratedDatabaseAsync(), sidecar: true, settings: new Dictionary<string, string> { ["Metrics:Token"] = MetricsText.Token });
        var jos = await SyncUser.SetUpAdministratorAsync(factory);
        var sidecar = factory.Services.GetRequiredService<YjsSidecar>();
        await sidecar.WaitUntilReadyAsync(new CancellationTokenSource(YjsSidecars.StartTimeout).Token);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Inkpact.Data.InkpactDbContext>();
        var workspaceId = await db.Workspaces.Select(w => w.Id).SingleAsync();
        var made = await jos.Http.PostJsonAsync($"/api/workspaces/{workspaceId}/pages", new { title = "Page" });
        var pageId = (await made.Content.ReadFromJsonAsync<Inkpact.Api.Pages.PageChange>())!.Page.Id;
        // One that folds nothing in but is an update, and one that is none.
        db.PageUpdates.AddRange(
            new PageUpdate { PageId = pageId, UserId = jos.UserId, Data = [0, 0], CreatedAt = DateTimeOffset.UtcNow },
            new PageUpdate { PageId = pageId, UserId = jos.UserId, Data = Encoding.UTF8.GetBytes("no update"), CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var worker = ActivatorUtilities.CreateInstance<CompactionWorker>(factory.Services);

        factory.Services.GetRequiredService<CompactionRequests>().Request(pageId);
        (await worker.RunRoundAsync(default)).Compacted.ShouldBe(1);

        using var client = factory.CreateClient();
        var text = await MetricsText.ReadAsync(client);
        text["inkpact_sidecar_up"].ShouldBe(1);
        text["inkpact_sidecar_starts_total"].ShouldBe(1);
        text["inkpact_sidecar_memory_bytes"].ShouldBeGreaterThan(1_000_000);
        text["inkpact_sidecar_call_duration_seconds_count", "compact"].ShouldBe(2);
        text["inkpact_sidecar_calls_failed_total", "refused"].ShouldBe(1);
        text["inkpact_sidecar_calls_failed_total", "unavailable"].ShouldBe(0);
        text["inkpact_compactions_total", "compacted"].ShouldBe(1);
        text["inkpact_compaction_duration_seconds_count"].ShouldBe(1);
        text["inkpact_updates_waiting"].ShouldBe(2, "counted when the round began");

        await worker.RunRoundAsync(default);
        (await MetricsText.ReadAsync(client))["inkpact_updates_waiting"].ShouldBe(0);

        sidecar.KillForTest();
        (await MetricsText.ReadAsync(client))["inkpact_sidecar_up"].ShouldBe(0);
    }
}
