using Inkpact.Api.Admin;
using Inkpact.Api.Backup;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Upgrade;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Inkpact.Api.Tests.Backup;

/// <summary>
/// The dumps the app makes by itself (run 2.9), with a clock, a disk and a pg_dump of the test: when one is due, what stops it,
/// and that one that failed never takes the place of a good one.
/// </summary>
public sealed class DatabaseBackupsTests : IDisposable
{
    private const string Words = "pg_dump: error: COPY of table \"pages\" failed: the words of a note";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"inkpact-daily-{Guid.NewGuid():N}");
    private readonly MutableTimeProvider _time = new(new DateTimeOffset(2027, 1, 20, 3, 0, 0, TimeSpan.Zero));
    private readonly FakePgDumpRunner _pgDump = new();
    private readonly Source _source = new();
    private readonly BackupOptions _options = new() { FirstLookAfter = TimeSpan.FromMilliseconds(1), LookEvery = TimeSpan.FromMilliseconds(20) };
    private readonly CapturingLogger<DatabaseBackups> _logger = new();
    private readonly DumpFolder _folder;
    private DiskRoom? _room = new(1L << 40, 1L << 41);
    private Func<DiskRoom>? _roomNow;

    public DatabaseBackupsTests() =>
        _folder = new DumpFolder(Options.Create(new DatabaseOptions { BackupDirectory = _directory }), _time);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class Disk(DatabaseBackupsTests test) : IDiskSpace
    {
        public DiskRoom? Of(string folder) => folder == test._directory ? test._roomNow?.Invoke() ?? test._room : null;
    }

    /// <summary>The job as the app has it after a start.</summary>
    private DatabaseBackups Start() => new(
        new PgDumpBackup(_pgDump, _time),
        new ConfigurationBuilder().AddInMemoryCollection([new("ConnectionStrings:Inkpact", "Host=db;Database=inkpact;Username=ink")]).Build(),
        _source, _folder, new Disk(this), _options, _time, _logger);

    private string[] Names() => Directory.Exists(_directory) ? [.. Directory.GetFiles(_directory).Select(f => Path.GetFileName(f)!).Order()] : [];

    private void Fail(Exception exception) => _pgDump.Run = async (path, _) =>
    {
        await File.WriteAllTextAsync(path, "half");
        throw exception;
    };

    /// <summary>Whether a look made a dump.</summary>
    private static async Task<bool> LookAsync(DatabaseBackups backups) => await backups.LookAsync(default) == BackupOutcome.Made;

    private sealed class Source : IBackupSource
    {
        public bool HasAccounts { get; set; } = true;

        public long Size { get; set; } = 1000;

        public Task<bool> HasAccountsAsync(CancellationToken cancellationToken) => Task.FromResult(HasAccounts);

        public Task<long> SizeAsync(CancellationToken cancellationToken) => Task.FromResult(Size);
    }

    // ---- when ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task One_is_made_when_the_newest_is_a_day_old_and_a_restart_changes_nothing()
    {
        (await LookAsync(Start())).ShouldBeTrue();
        (await LookAsync(Start())).ShouldBeFalse(); // restarted at once

        _time.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        (await LookAsync(Start())).ShouldBeFalse();

        _time.Advance(TimeSpan.FromSeconds(1));
        var backups = Start();
        (await LookAsync(backups)).ShouldBeTrue();
        (await LookAsync(backups)).ShouldBeFalse();

        Names().ShouldBe(["inkpact-20270120T030000Z-daily.dump", "inkpact-20270121T030000Z-daily.dump"]);
        _pgDump.Runs.ShouldBe(2);
    }

    [Fact]
    public async Task Other_dumps_do_not_stand_in_for_the_daily_one()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "inkpact-20270120T020000Z-manual.dump"), "x");
        await File.WriteAllTextAsync(Path.Combine(_directory, "inkpact-20270120T020000Z-before-X.dump"), "x");
        // Made while the clock was wrong: without this rule there would be no dump for three years.
        await File.WriteAllTextAsync(Path.Combine(_directory, "inkpact-20300120T020000Z-daily.dump"), "x");

        (await LookAsync(Start())).ShouldBeTrue();
    }

    [Fact]
    public async Task The_newest_seven_stay_and_the_dumps_before_a_migration()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "inkpact-20260101T000000Z-before-X.dump"), "x");
        for (var day = 0; day < 9; day++)
        {
            (await LookAsync(Start())).ShouldBeTrue();
            _time.Advance(TimeSpan.FromDays(1));
        }

        Names().ShouldBe(["inkpact-20260101T000000Z-before-X.dump", .. Enumerable.Range(22, 7).Select(day => $"inkpact-202701{day}T030000Z-daily.dump")]);
    }

    [Fact]
    public async Task An_empty_database_next_to_the_dumps_of_a_full_one_is_never_dumped()
    {
        // The app was started before its database was restored: a dump now would be the newest, and the one a restore takes.
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "inkpact-20270118T030000Z-daily.dump"), "all the notes");
        _source.HasAccounts = false;
        var backups = Start();

        for (var day = 0; day < 9; day++)
        {
            (await backups.LookAsync(default)).ShouldBe(BackupOutcome.NothingToKeep);
            _time.Advance(TimeSpan.FromDays(1));
        }

        Names().ShouldBe(["inkpact-20270118T030000Z-daily.dump"]);
        backups.Failure.ShouldBeNull();
        backups.IsOverdue(_folder.List()).ShouldBeFalse(); // whoever makes the first account is not met by a warning

        _source.HasAccounts = true;
        (await LookAsync(backups)).ShouldBeTrue();
    }

    [Fact]
    public async Task On_a_new_server_the_first_dump_follows_the_first_account()
    {
        _source.HasAccounts = false;
        _options.LookEvery = TimeSpan.FromHours(1);
        using var worker = Worker(Start());
        await worker.StartAsync(default);
        await Task.Delay(100);
        Names().ShouldBeEmpty();

        _source.HasAccounts = true;

        await WaitUntilAsync(() => Names().Length == 1 && Names()[0].EndsWith(".dump"));
        await worker.StopAsync(default);
    }

    // ---- what goes wrong -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task One_that_fails_leaves_the_others_and_is_tried_again()
    {
        _options.Keep = 1;
        (await LookAsync(Start())).ShouldBeTrue();
        _time.Advance(TimeSpan.FromDays(1));
        Fail(new BackupFailedException(Words) { ExitCode = 1 });
        var backups = Start();

        (await LookAsync(backups)).ShouldBeFalse();

        Names().ShouldBe(["inkpact-20270120T030000Z-daily.dump"]);
        backups.Failure.ShouldBe(new BackupFailure(BackupFailureReasons.DumpFailed, _time.GetUtcNow()));
        backups.Running.ShouldBeFalse();
        _logger.Entries.Last().ShouldBe((LogLevel.Error, "No daily dump of the database (dump_failed, exit code 1)"));

        _pgDump.Run = new FakePgDumpRunner().Run;
        _time.Advance(TimeSpan.FromHours(1));
        (await LookAsync(backups)).ShouldBeTrue();

        backups.Failure.ShouldBeNull();
        Names().ShouldBe(["inkpact-20270121T040000Z-daily.dump"]);
    }

    public static TheoryData<Exception, string> Failures => new()
    {
        { new BackupFailedException(Words) { ToolMissing = true }, BackupFailureReasons.ToolMissing },
        { new IOException("No space left on device"), BackupFailureReasons.Folder },
        { new UnauthorizedAccessException(), BackupFailureReasons.Folder },
        { new InvalidOperationException(), BackupFailureReasons.DumpFailed },
        { new OperationCanceledException(), BackupFailureReasons.DumpFailed }, // not the app's end
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task What_went_wrong_is_a_code_and_never_the_words_of_pg_dump(Exception exception, string reason)
    {
        Fail(exception);
        var backups = Start();

        (await LookAsync(backups)).ShouldBeFalse();

        backups.Failure!.Reason.ShouldBe(reason);
        Names().ShouldBeEmpty();
        _logger.Entries.ShouldHaveSingleItem().Message.ShouldNotContain("words of a note");
    }

    [Fact]
    public async Task A_folder_that_cannot_be_used_is_said_so()
    {
        await File.WriteAllTextAsync(_directory, "a file where the folder should be");
        try
        {
            var backups = Start();

            (await LookAsync(backups)).ShouldBeFalse();

            backups.Failure!.Reason.ShouldBe(BackupFailureReasons.Folder);
        }
        finally
        {
            File.Delete(_directory);
        }
    }

    [Theory]
    [InlineData(1999, false)]
    [InlineData(2000, true)]
    [InlineData(null, true)] // a disk that does not say
    public async Task It_does_not_start_without_twice_the_room_of_the_last(int? free, bool made)
    {
        _pgDump.Run = (path, _) => File.WriteAllBytesAsync(path, new byte[1000]);
        (await LookAsync(Start())).ShouldBeTrue();
        _time.Advance(TimeSpan.FromDays(1));
        _room = free is { } bytes ? new DiskRoom(bytes, 1L << 40) : null;
        var backups = Start();

        (await LookAsync(backups)).ShouldBe(made);

        backups.Failure?.Reason.ShouldBe(BackupFailureReasons.NoRoom);
        (backups.Failure is null).ShouldBe(made);
        _pgDump.Runs.ShouldBe(made ? 2 : 1);
    }

    [Theory]
    [InlineData(4999, false)]
    [InlineData(5000, true)]
    public async Task Without_a_dump_to_go_by_it_wants_the_room_of_the_database(int free, bool made)
    {
        _source.Size = 5000;
        _room = new DiskRoom(free, 1L << 40);
        var backups = Start();

        (await LookAsync(backups)).ShouldBe(made);

        (backups.Failure?.Reason).ShouldBe(made ? null : BackupFailureReasons.NoRoom);
    }

    [Theory]
    [InlineData(3, false)] // as many as there are: nothing goes to make room for one that was not made
    [InlineData(1, true)]
    public async Task Keeping_fewer_makes_room_on_a_full_disk(int keep, bool made)
    {
        _options.Keep = 3;
        _pgDump.Run = (path, _) => File.WriteAllBytesAsync(path, new byte[1000]);
        for (var day = 0; day < 3; day++)
        {
            (await LookAsync(Start())).ShouldBeTrue();
            _time.Advance(TimeSpan.FromDays(1));
        }

        // A disk of 4000 bytes with nothing else on it.
        _roomNow = () => new DiskRoom(4000 - Directory.GetFiles(_directory).Sum(f => new FileInfo(f).Length), 4000);
        _options.Keep = keep;

        (await LookAsync(Start())).ShouldBe(made);

        Names().Length.ShouldBe(keep);
        Names()[^1].ShouldBe(made ? "inkpact-20270123T030000Z-daily.dump" : "inkpact-20270122T030000Z-daily.dump");
    }

    [Fact]
    public async Task An_old_one_that_cannot_be_removed_does_not_make_the_new_one_a_failure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Elsewhere a file that is in use can be removed.
        }

        _options.Keep = 1;
        (await LookAsync(Start())).ShouldBeTrue();
        _time.Advance(TimeSpan.FromDays(1));
        var backups = Start();
        await using (File.Open(Path.Combine(_directory, Names()[0]), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            (await LookAsync(backups)).ShouldBeTrue();
        }

        backups.Failure.ShouldBeNull();
        Names().Length.ShouldBe(2);
        _logger.Entries.Last().Level.ShouldBe(LogLevel.Warning);
    }

    // ---- by hand -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task One_at_a_time_and_those_made_by_hand_do_not_push_out_the_daily_ones()
    {
        _options.Keep = 2;
        var backups = Start();
        (await LookAsync(backups)).ShouldBeTrue();
        var halfway = new TaskCompletionSource();
        _pgDump.Run = async (path, _) =>
        {
            await halfway.Task;
            await File.WriteAllTextAsync(path, "x");
        };
        using var stop = new CancellationTokenSource();
        var serving = backups.ServeAsync(stop.Token);

        for (var i = 0; i < 4; i++)
        {
            halfway = new TaskCompletionSource();
            _time.Advance(TimeSpan.FromDays(1));
            backups.TryAsk().ShouldBeTrue();
            backups.TryAsk().ShouldBeFalse();
            (await LookAsync(backups)).ShouldBeFalse(); // due, and it waits for its next look
            backups.Running.ShouldBeTrue();
            halfway.SetResult();
            await WaitUntilAsync(() => !backups.Running);
        }

        Names().ShouldBe(
            ["inkpact-20270120T030000Z-daily.dump", "inkpact-20270123T030000Z-manual.dump", "inkpact-20270124T030000Z-manual.dump"]);
        await stop.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => serving);
    }

    // ---- overdue -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Two_days_without_a_daily_one_is_overdue_counted_from_the_start_of_the_app_at_the_earliest()
    {
        (await LookAsync(Start())).ShouldBeTrue();
        _time.Advance(TimeSpan.FromDays(7));
        var backups = Start(); // the server was off for a week
        backups.IsOverdue(_folder.List()).ShouldBeFalse();

        _time.Advance(TimeSpan.FromDays(2));
        backups.IsOverdue(_folder.List()).ShouldBeFalse();
        _time.Advance(TimeSpan.FromSeconds(1));
        backups.IsOverdue(_folder.List()).ShouldBeTrue();
        backups.IsOverdue([]).ShouldBeTrue();

        (await LookAsync(backups)).ShouldBeTrue();
        backups.IsOverdue(_folder.List()).ShouldBeFalse();

        _time.Advance(TimeSpan.FromDays(3));
        _options.Daily = false;
        backups.IsOverdue(_folder.List()).ShouldBeFalse();
    }

    // ---- the worker ----------------------------------------------------------------------------------------------------

    private BackupWorker Worker(DatabaseBackups backups) => new(backups, _folder, _options, _time, NullLogger<BackupWorker>.Instance);

    [Fact]
    public async Task The_worker_removes_what_a_crash_left_and_keeps_looking()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "inkpact-20270119T030000Z-daily.dump.partial"), "half");
        using var worker = Worker(Start());

        await worker.StartAsync(default);
        await WaitUntilAsync(() => Names() is ["inkpact-20270120T030000Z-daily.dump"]);
        _time.Advance(TimeSpan.FromDays(1));
        await WaitUntilAsync(() => Names().Length == 2 && Names()[1] == "inkpact-20270121T030000Z-daily.dump");
        await worker.StopAsync(default);
    }

    [Fact]
    public async Task Turned_off_there_is_none_by_itself_but_one_can_be_asked_for()
    {
        _options.Daily = false;
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "inkpact-20270119T030000Z-before-X.dump.partial"), "half");
        var backups = Start();
        using var worker = Worker(backups);

        await worker.StartAsync(default);
        await WaitUntilAsync(() => Names().Length == 0);
        await Task.Delay(100); // several looks
        _pgDump.Runs.ShouldBe(0);
        backups.TryAsk().ShouldBeTrue();
        await WaitUntilAsync(() => !backups.Running);
        await worker.StopAsync(default);

        Names().ShouldBe(["inkpact-20270120T030000Z-manual.dump"]);
    }

    [Fact]
    public async Task Stopping_the_app_during_a_dump_leaves_nothing_and_is_no_failure()
    {
        var started = new TaskCompletionSource();
        _pgDump.Run = async (path, cancellationToken) =>
        {
            await File.WriteAllTextAsync(path, "half", CancellationToken.None);
            started.SetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        };
        var backups = Start();
        using var worker = Worker(backups);
        await worker.StartAsync(default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await worker.StopAsync(default);

        Names().ShouldBeEmpty();
        backups.Failure.ShouldBeNull();
        _logger.Entries.ShouldBeEmpty();
        worker.ExecuteTask!.IsCompletedSuccessfully.ShouldBeTrue();
    }

    private static async Task WaitUntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(20);
        }

        done().ShouldBeTrue();
    }
}
