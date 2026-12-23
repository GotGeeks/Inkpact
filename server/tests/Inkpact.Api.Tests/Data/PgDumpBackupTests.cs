using Inkpact.Data.Upgrade;
using NSubstitute;

namespace Inkpact.Api.Tests.Data;

public sealed class PgDumpBackupTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"inkpact-backup-{Guid.NewGuid():N}");
    private readonly IPgDumpRunner _runner = Substitute.For<IPgDumpRunner>();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 25, 11, 30, 5, TimeSpan.Zero));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private PgDumpBackup CreateBackup() => new(_runner, _time);

    [Fact]
    public async Task Names_the_file_after_the_time_and_the_last_applied_migration()
    {
        _runner.RunAsync(Arg.Any<PgDumpRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            File.WriteAllText(call.Arg<PgDumpRequest>().OutputPath, "dump");
            return Task.CompletedTask;
        });

        var path = await CreateBackup().BackupAsync(
            "Host=db.example;Port=5433;Database=inkpact;Username=ink;Password=secret", _directory, "before-20261025_Init", default);

        Path.GetFileName(path).ShouldBe("inkpact-20261025T113005Z-before-20261025_Init.dump");
        Path.GetDirectoryName(path).ShouldBe(Path.GetFullPath(_directory));
        File.Exists(path).ShouldBeTrue();
    }

    [Fact]
    public async Task Passes_the_connection_details_to_the_runner()
    {
        PgDumpRequest? seen = null;
        _runner.RunAsync(Arg.Any<PgDumpRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            seen = call.Arg<PgDumpRequest>();
            File.WriteAllText(seen.OutputPath, "dump");
            return Task.CompletedTask;
        });

        await CreateBackup().BackupAsync(
            "Host=db.example;Port=5433;Database=inkpact;Username=ink;Password=secret", _directory, "x", default);

        seen.ShouldNotBeNull();
        seen.Host.ShouldBe("db.example");
        seen.Port.ShouldBe(5433);
        seen.Database.ShouldBe("inkpact");
        seen.Username.ShouldBe("ink");
        seen.Password.ShouldBe("secret");
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(";SSL Mode=Prefer", "")]
    [InlineData(";SSL Mode=Disable", "PGSSLMODE=disable")]
    [InlineData(";SSL Mode=Require", "PGSSLMODE=require")]
    [InlineData(";SSL Mode=VerifyFull", "PGSSLMODE=verify-full PGSSLROOTCERT=system")]
    [InlineData(";SSL Mode=VerifyCA", "PGSSLMODE=verify-ca PGSSLROOTCERT=/etc/ssl/certs/ca-certificates.crt")]
    [InlineData(";SSL Mode=VerifyFull;Root Certificate=/data/ca.crt", "PGSSLMODE=verify-full PGSSLROOTCERT=/data/ca.crt")]
    [InlineData(";SSL Mode=Require;SSL Certificate=/data/a.crt;SSL Key=/data/a.key", "PGSSLCERT=/data/a.crt PGSSLKEY=/data/a.key PGSSLMODE=require")]
    [InlineData(";SSL Mode=Require;SSL Certificate=/data/a.pfx", "PGSSLMODE=require")]
    public async Task The_dump_goes_over_a_connection_that_is_checked_as_the_app_s_own(string settings, string expected)
    {
        PgDumpRequest? seen = null;
        _runner.RunAsync(Arg.Any<PgDumpRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            seen = call.Arg<PgDumpRequest>();
            File.WriteAllText(seen.OutputPath, "dump");
            return Task.CompletedTask;
        });

        await CreateBackup().BackupAsync("Host=db;Database=inkpact;Username=ink" + settings, _directory, "x", default);

        string.Join(' ', seen!.Tls.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}={t.Value}")).ShouldBe(expected);
    }

    [Fact]
    public async Task A_failing_runner_leaves_no_partial_file()
    {
        _runner.RunAsync(Arg.Any<PgDumpRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            File.WriteAllText(call.Arg<PgDumpRequest>().OutputPath, "half");
            return Task.FromException(new BackupFailedException("disk full"));
        });

        await Should.ThrowAsync<BackupFailedException>(() => CreateBackup().BackupAsync(
            "Host=db;Database=inkpact;Username=ink", _directory, "x", default));

        Directory.GetFiles(_directory).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_dump_has_its_name_only_once_it_is_complete()
    {
        string[]? during = null;
        _runner.RunAsync(Arg.Any<PgDumpRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            File.WriteAllText(call.Arg<PgDumpRequest>().OutputPath, "dump");
            during = Directory.GetFiles(_directory, "*.dump");
            return Task.CompletedTask;
        });

        var path = await CreateBackup().BackupAsync("Host=db;Database=inkpact;Username=ink", _directory, "daily", default);

        during.ShouldBe([]);
        Directory.GetFiles(_directory).ShouldBe([path]);
    }

    [Fact]
    public void What_a_crash_left_is_removed_and_nothing_else()
    {
        Directory.CreateDirectory(_directory);
        string[] others = ["inkpact-20261024T000000Z-daily.dump", "holiday.partial", "inkpact-notes.txt"];
        foreach (var name in others.Append("inkpact-20261024T113005Z-daily.dump.partial"))
        {
            File.WriteAllText(Path.Combine(_directory, name), "x");
        }

        PgDumpBackup.RemoveUnfinished(_directory);

        Directory.GetFiles(_directory).Select(Path.GetFileName).ShouldBe(others, ignoreOrder: true);
        PgDumpBackup.RemoveUnfinished(Path.Combine(_directory, "not there"));
    }

    [Fact]
    public async Task Only_the_app_s_own_user_can_read_a_dump()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // No such modes there; CI and the image are Linux.
        }

        _runner.RunAsync(Arg.Any<PgDumpRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            // As pg_dump opens it: made when it is not there, else emptied.
            using var stream = new FileStream(call.Arg<PgDumpRequest>().OutputPath, FileMode.Create);
            stream.WriteByte(1);
            return Task.CompletedTask;
        });

        var path = await CreateBackup().BackupAsync("Host=db;Database=inkpact;Username=ink", _directory, "daily", default);

        File.GetUnixFileMode(path).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [Fact]
    public async Task An_empty_dump_is_a_failure()
    {
        _runner.RunAsync(Arg.Any<PgDumpRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            File.WriteAllBytes(call.Arg<PgDumpRequest>().OutputPath, []);
            return Task.CompletedTask;
        });

        await Should.ThrowAsync<BackupFailedException>(() => CreateBackup().BackupAsync(
            "Host=db;Database=inkpact;Username=ink", _directory, "x", default));

        Directory.GetFiles(_directory).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_runner_that_writes_nothing_is_a_failure()
    {
        await Should.ThrowAsync<BackupFailedException>(() => CreateBackup().BackupAsync(
            "Host=db;Database=inkpact;Username=ink", _directory, "x", default));
    }

    [Theory]
    [InlineData("Host=db;Username=ink")]
    [InlineData("Host=db;Database=inkpact")]
    public async Task A_connection_string_without_database_or_user_is_a_failure(string connectionString)
    {
        await Should.ThrowAsync<BackupFailedException>(() => CreateBackup().BackupAsync(connectionString, _directory, "x", default));

        await _runner.DidNotReceiveWithAnyArgs().RunAsync(default!, default);
    }

    [Fact]
    public void Pg_dump_arguments_never_contain_the_password()
    {
        var arguments = ProcessPgDumpRunner.BuildArguments(
            new PgDumpRequest("db", 5432, "inkpact", "ink", "secret", "/data/x.dump"));

        arguments.ShouldBe(
        [
            "--format=custom",
            "--no-password",
            "--host=db",
            "--port=5432",
            "--username=ink",
            "--dbname=inkpact",
            "--file=/data/x.dump",
        ]);
        arguments.ShouldNotContain(a => a.Contains("secret"));
    }

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
