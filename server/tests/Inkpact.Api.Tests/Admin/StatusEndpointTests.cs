using Inkpact.Api.Admin;
using Inkpact.Api.Backup;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Upgrade;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Admin;

/// <summary>What the administrator is told to look at (run 2.9): nothing when all is well, and each thing on its own.</summary>
public class StatusEndpointTests(PostgresFixture postgres) : AdminTestBase(postgres)
{
    private const long Megabyte = 1L << 20;
    private const long Gigabyte = 1L << 30;

    private readonly FakePgDumpRunner _pgDump = new();

    protected override IPgDumpRunner PgDump => _pgDump;

    /// <summary>A dump of this size, with nothing written in it.</summary>
    private void AddDump(string name, long bytes)
    {
        Directory.CreateDirectory(Factory.BackupsDirectory);
        using var file = File.Create(Path.Combine(Factory.BackupsDirectory, name));
        file.SetLength(bytes);
    }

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
    [InlineData(2048, 0, false)]
    [InlineData(2047, 0, true)]
    [InlineData(2048, 1024, false)] // twice the last dump is just as much
    [InlineData(2049, 1025, true)] // room for a dump, but not for twice the last
    [InlineData(2050, 1025, false)]
    public async Task Little_room_on_the_disk(int freeMegabytes, int lastDumpMegabytes, bool low)
    {
        // However large the disk is: this is a small part of it, and enough or not all the same.
        Room = new DiskRoom(freeMegabytes * Megabyte, 100_000 * Gigabyte);
        AddDump("inkpact-20270120T030000Z-daily.dump", lastDumpMegabytes * Megabyte);

        var attention = await AttentionAsync();

        var needed = Math.Max(2 * Gigabyte, lastDumpMegabytes * 2 * Megabyte);
        attention.Select(a => (a.Code, a.Disk, a.Needed)).ShouldBe(low ? [(AttentionCodes.DiskLow, Room, needed)] : []);
    }

    [Fact]
    public async Task With_a_disk_for_the_files_and_one_for_the_dumps_the_one_that_is_low_is_reported()
    {
        // Large dumps: the disk they are on has more free than the other, and still too little.
        AddDump("inkpact-20270120T030000Z-daily.dump", 3 * Gigabyte);
        var forDumps = new DiskRoom(5 * Gigabyte, 100 * Gigabyte);
        var forFiles = new DiskRoom(4 * Gigabyte, 1000 * Gigabyte);
        RoomOf = folder => folder == Factory.AttachmentsDirectory ? forFiles : forDumps;
        (await AttentionAsync()).Select(a => (a.Disk, a.Needed)).ShouldBe([(forDumps, 6 * Gigabyte)]);

        // The other way round the files' disk has all it needs, and so has the one with the dumps.
        forDumps = new DiskRoom(6 * Gigabyte, 100 * Gigabyte);
        (await AttentionAsync()).ShouldBeEmpty();

        forFiles = new DiskRoom(1 * Gigabyte, 1000 * Gigabyte);
        (await AttentionAsync()).Select(a => (a.Disk, a.Needed)).ShouldBe([(forFiles, 2 * Gigabyte)]);
    }

    [Fact]
    public async Task A_disk_that_does_not_say_is_not_reported()
    {
        Room = null;

        (await AttentionAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_daily_dump_that_failed_or_did_not_come_until_there_is_one()
    {
        await using var factory = new InkpactFactory(
            await CreateDatabaseAsync(), time: Time, disks: Disks, pgDump: _pgDump,
            // Turned on, with the first look a day away: the test looks itself.
            settings: new Dictionary<string, string> { ["Backup:Daily"] = "True", ["Backup:FirstLookAfter"] = "1.00:00:00" });
        var jos = await SyncUser.SetUpAdministratorAsync(factory);
        var backups = factory.Services.GetRequiredService<DatabaseBackups>();
        async Task<IEnumerable<(string, string?)>> SeenAsync() =>
            (await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<ServerStatus>(jos.Http, "/api/admin/status"))!.Attention
                .Where(a => a.Code != AttentionCodes.SidecarUnavailable).Select(a => (a.Code, a.Reason));
        (await SeenAsync()).ShouldBeEmpty();

        Time.Advance(TimeSpan.FromDays(3));
        (await SeenAsync()).ShouldBe([(AttentionCodes.BackupOverdue, null)]);

        _pgDump.Run = (_, _) => throw new BackupFailedException("words");
        (await backups.LookAsync(default)).ShouldBe(BackupOutcome.Failed);
        (await SeenAsync()).ShouldBe([(AttentionCodes.BackupFailed, BackupFailureReasons.DumpFailed)]);

        _pgDump.Run = new FakePgDumpRunner().Run;
        (await backups.LookAsync(default)).ShouldBe(BackupOutcome.Made);
        (await SeenAsync()).ShouldBeEmpty();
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
