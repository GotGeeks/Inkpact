using Inkpact.Api.Backup;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Upgrade;
using Microsoft.Extensions.Options;

namespace Inkpact.Api.Tests.Backup;

/// <summary>Which files are dumps, and which of them go (run 2.9). It deletes files, so what it must leave alone is what counts.</summary>
public sealed class DumpFolderTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 1, 20, 3, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"inkpact-folder-{Guid.NewGuid():N}");
    private readonly DumpFolder _folder;

    public DumpFolderTests()
    {
        Directory.CreateDirectory(_directory);
        _folder = new DumpFolder(Options.Create(new DatabaseOptions { BackupDirectory = _directory }), new MutableTimeProvider(Now));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string Add(string name, int bytes = 10)
    {
        File.WriteAllBytes(Path.Combine(_directory, name), new byte[bytes]);
        return name;
    }

    private static string Name(DateTimeOffset at, string label = "daily") => $"inkpact-{at:yyyyMMdd'T'HHmmss'Z'}-{label}.dump";

    private IEnumerable<string> Files() => Directory.GetFiles(_directory).Select(f => Path.GetFileName(f)!);

    [Fact]
    public void Lists_the_dumps_of_each_kind_the_newest_first()
    {
        Add(Name(Now.AddDays(-2)), 5);
        Add(Name(Now.AddDays(-1), "before-20261223161518_AddRefusedIndex"), 7);
        Add(Name(Now.AddHours(-1), "manual"), 9);

        _folder.List().Select(d => (d.At, d.Kind, d.Bytes)).ShouldBe(
        [
            (Now.AddHours(-1), DumpKinds.Manual, 9),
            (Now.AddDays(-1), DumpKinds.Migration, 7),
            (Now.AddDays(-2), DumpKinds.Daily, 5),
        ]);
    }

    [Fact]
    public void There_are_none_without_a_folder()
    {
        var folder = new DumpFolder(
            Options.Create(new DatabaseOptions { BackupDirectory = Path.Combine(_directory, "none") }), new MutableTimeProvider(Now));

        folder.List().ShouldBeEmpty();
        folder.Prune(DumpKinds.Daily, 1).ShouldBe(0);
    }

    [Fact]
    public void Keeps_the_newest_of_a_kind_and_everything_that_is_not_of_that_kind()
    {
        var kept = Enumerable.Range(0, 7).Select(day => Add(Name(Now.AddDays(-day)))).ToList();
        for (var day = 7; day < 12; day++)
        {
            Add(Name(Now.AddDays(-day)));
        }

        string[] others =
        [
            Name(Now.AddDays(-90), "manual"),
            Name(Now.AddDays(-90), "before-20261025_Init"),
            Name(Now.AddDays(-90), "before-daily"),
            // Almost a daily dump: someone's own copy, another tool's, a time that is none.
            "inkpact-20260101T000000Z-daily (1).dump",
            "inkpact-20260101T000000Z-daily.dump.gz",
            "inkpact-20260101T000000Z-daily.dump.partial",
            "inkpact-20260101-daily.dump",
            "inkpact-20261301T000000Z-daily.dump",
            "inkpact-20260101T000000Z-daily-daily.dump",
            "my-inkpact-20260101T000000Z-daily.dump",
            "inkpact-20260101T000000Z-weekly.dump",
        ];
        foreach (var other in others)
        {
            Add(other);
        }

        _folder.Prune(DumpKinds.Daily, 7).ShouldBe(5);

        Files().ShouldBe([.. kept, .. others], ignoreOrder: true);
    }

    [Fact]
    public void The_time_in_the_name_counts_and_not_that_of_the_file()
    {
        // As after a copy of the folder that was put back: the oldest was written last.
        var newest = Add(Name(Now));
        var oldest = Add(Name(Now.AddDays(-1)));
        File.SetLastWriteTimeUtc(Path.Combine(_directory, newest), Now.AddDays(-30).UtcDateTime);
        File.SetLastWriteTimeUtc(Path.Combine(_directory, oldest), Now.UtcDateTime);

        _folder.Prune(DumpKinds.Daily, 1).ShouldBe(1);

        Files().ShouldBe([newest]);
    }

    [Fact]
    public void Dumps_from_the_future_go_first()
    {
        var made = Add(Name(Now));
        var yesterday = Add(Name(Now.AddDays(-1)));
        Add(Name(Now.AddYears(3)));
        Add(Name(Now.AddYears(4)));

        _folder.Prune(DumpKinds.Daily, 2).ShouldBe(2);

        Files().ShouldBe([made, yesterday], ignoreOrder: true);
    }

    [Theory]
    [InlineData(DumpKinds.Daily, 0)] // 0 keeps them all
    [InlineData(DumpKinds.Daily, -1)]
    [InlineData(DumpKinds.Migration, 1)] // those the app never removes
    public void Nothing_goes(string kind, int keep)
    {
        for (var day = 0; day < 3; day++)
        {
            Add(Name(Now.AddDays(-day)));
            Add(Name(Now.AddDays(-day), "before-20261025_Init"));
        }

        _folder.Prune(kind, keep).ShouldBe(0);

        Files().Count().ShouldBe(6);
    }

    [Fact]
    public void The_next_dump_should_find_twice_the_room_of_the_newest_whatever_made_that()
    {
        DumpFolder.RoomForNext(_folder.List()).ShouldBeNull();

        Add(Name(Now.AddDays(-2)), 1000);
        DumpFolder.RoomForNext(_folder.List()).ShouldBe(2000);

        Add(Name(Now.AddDays(-1), "before-20261025_Init"), 300);
        DumpFolder.RoomForNext(_folder.List()).ShouldBe(600);
    }
}
