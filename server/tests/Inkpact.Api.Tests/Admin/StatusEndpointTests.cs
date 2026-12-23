using Inkpact.Api.Admin;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.Tests.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Admin;

/// <summary>What the administrator is told to look at (run 2.9): nothing when all is well, and each thing on its own.</summary>
public class StatusEndpointTests(PostgresFixture postgres) : AdminTestBase(postgres)
{
    private const long Gigabyte = 1L << 30;

    // The factory runs without the sidecar, so that one is always there.
    private async Task<IReadOnlyList<Attention>> AttentionAsync()
    {
        var all = (await GetAsync<ServerStatus>("status")).Attention;
        all.Count(a => a.Code == AttentionCodes.SidecarUnavailable).ShouldBe(1);
        return [.. all.Where(a => a.Code != AttentionCodes.SidecarUnavailable)];
    }

    [Fact]
    public async Task A_server_that_is_well_needs_nothing()
    {
        await using var factory = new InkpactFactory(await CreateDatabaseAsync(), sidecar: true, disks: Disks);
        var jos = await SyncUser.SetUpAdministratorAsync(factory);
        await factory.Services.GetRequiredService<YjsSidecar>().WaitUntilReadyAsync(new CancellationTokenSource(YjsSidecars.StartTimeout).Token);

        var status = (await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<ServerStatus>(jos.Http, "/api/admin/status"))!;

        status.Attention.ShouldBeEmpty();
        (status.Version, status.Development, status.Update).ShouldBe(("0.0.0-dev", true, null));
    }

    [Theory]
    [InlineData(100, 1000, false)] // exactly a tenth
    [InlineData(99, 1000, true)]
    [InlineData(2, 10, false)]
    [InlineData(1, 5, true)] // a fifth, but less than 2 GB
    public async Task Little_room_on_the_disk(int freeGigabytes, int totalGigabytes, bool low)
    {
        Room = new DiskRoom(freeGigabytes * Gigabyte, totalGigabytes * Gigabyte);

        var attention = await AttentionAsync();

        attention.Select(a => (a.Code, a.Disk)).ShouldBe(low ? [(AttentionCodes.DiskLow, Room)] : []);
    }

    [Fact]
    public async Task With_a_disk_for_the_files_and_one_for_the_dumps_the_one_that_is_low_is_reported()
    {
        // A twentieth of a large disk is more than what a small disk has free, and still the one to look at.
        var large = new DiskRoom(100 * Gigabyte, 2000 * Gigabyte);
        var small = new DiskRoom(50 * Gigabyte, 60 * Gigabyte);
        RoomOf = folder => folder == Factory.AttachmentsDirectory ? large : small;
        (await AttentionAsync()).Select(a => a.Disk).ShouldBe([large]);

        RoomOf = folder => folder == Factory.AttachmentsDirectory ? small : large;
        (await AttentionAsync()).Select(a => a.Disk).ShouldBe([large]);
    }

    [Fact]
    public async Task A_disk_that_does_not_say_is_not_reported()
    {
        Room = null;

        (await AttentionAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Refused_changes_of_the_last_thirty_days_are_counted()
    {
        await RefuseAsync(Notebook, Jos.UserId, Time.GetUtcNow().AddDays(-31), 1, 1, 1);
        (await AttentionAsync()).ShouldBeEmpty();

        await RefuseAsync(Notebook, Jos.UserId, Time.GetUtcNow().AddDays(-29), 1, 1);

        (await AttentionAsync()).Select(a => (a.Code, a.Count)).ShouldBe([(AttentionCodes.ChangesRefused, 2)]);
    }

    [Fact]
    public async Task Pages_whose_compaction_fails_are_named_only_when_the_administrator_can_open_them()
    {
        await AddRobinAsync();
        var failures = Factory.Services.GetRequiredService<CompactionFailures>();
        var since = Time.GetUtcNow();
        failures.Failed(Notebook, certain: true);
        Time.Advance(TimeSpan.FromMinutes(1));
        failures.Failed(RobinsPageId, certain: true);
        failures.Failed(RobinsPageId, certain: true);
        failures.Failed(Guid.NewGuid(), certain: true); // a page that is gone

        var attention = (await AttentionAsync()).Single();

        (attention.Code, attention.Count).ShouldBe((AttentionCodes.CompactionFailing, 2));
        attention.Pages!.Select(p => (p.Page.Id, p.Page.Title, p.Workspace.Owner.Id, p.Times, p.Since)).ShouldBe(
        [
            (Notebook, "Household", Jos.UserId, 1, since),
            (RobinsPageId, null, Robin.Id, 2, since.AddMinutes(1)),
        ]);
        attention.Pages![1].Workspace.Name.ShouldBeNull();
    }
}
