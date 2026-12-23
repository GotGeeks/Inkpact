using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Backup;
using Inkpact.Api.Tests.Admin;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Upgrade;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Backup;

/// <summary>The administrator's part of the dumps (run 2.9): which there are, and making one now with the real pg_dump.</summary>
public class BackupEndpointTests(PostgresFixture postgres) : AdminTestBase(postgres)
{
    private readonly TaskCompletionSource _go = new();
    private readonly ContainerPgDumpRunner _real = new(postgres);

    protected override IPgDumpRunner PgDump => new FakePgDumpRunner
    {
        Run = async (path, cancellationToken) =>
        {
            await _go.Task.WaitAsync(cancellationToken);
            await _real.RunAsync(new PgDumpRequest("", 0, Database, "postgres", null, path), cancellationToken);
        },
    };

    private string Database { get; set; } = "";

    private Task<BackupState> StateAsync() => GetAsync<BackupState>("backups");

    [Fact]
    public async Task The_administrator_makes_a_dump_and_sees_it()
    {
        Database = await UseDbAsync(db => Task.FromResult(Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetDbConnection(db.Database).Database));
        var before = await StateAsync();
        (before.Daily, before.Keep, before.Running, before.Failure).ShouldBe((false, 7, false, null));
        before.Dumps.ShouldNotBeNull().ShouldBeEmpty();

        var asked = await Jos.Http.PostJsonAsync("/api/admin/backups");

        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await asked.Content.ReadFromJsonAsync<BackupState>())!.Running.ShouldBeTrue();
        (await StateAsync()).Running.ShouldBeTrue();
        await ExpectAsync(Jos.Http.PostJsonAsync("/api/admin/backups"), HttpStatusCode.Conflict, "backup_running");

        _go.SetResult();
        var after = await StateAsync();
        for (var i = 0; i < 300 && after.Running; i++)
        {
            await Task.Delay(100);
            after = await StateAsync();
        }

        after.Failure.ShouldBeNull();
        var dump = after.Dumps.ShouldNotBeNull().ShouldHaveSingleItem();
        dump.Kind.ShouldBe(DumpKinds.Manual);
        dump.At.ShouldBe(Time.GetUtcNow(), TimeSpan.FromSeconds(1));
        var bytes = await File.ReadAllBytesAsync(Path.Combine(Factory.BackupsDirectory, dump.Name));
        bytes.Length.ShouldBe((int)dump.Bytes);
        System.Text.Encoding.ASCII.GetString(bytes, 0, 5).ShouldBe("PGDMP");
    }

    [Fact]
    public async Task The_job_asks_the_database_whether_there_is_something_to_keep()
    {
        var source = Factory.Services.GetRequiredService<IBackupSource>();
        (await source.HasAccountsAsync(default)).ShouldBeTrue();
        (await source.SizeAsync(default)).ShouldBeGreaterThan(1_000_000);

        await using var empty = new InkpactFactory(await CreateDatabaseAsync());
        (await empty.Services.GetRequiredService<IBackupSource>().HasAccountsAsync(default)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_folder_that_cannot_be_read_is_not_a_folder_without_dumps()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // No such modes there; CI and the image are Linux.
        }

        Directory.CreateDirectory(Factory.BackupsDirectory);
        File.SetUnixFileMode(Factory.BackupsDirectory, UnixFileMode.None);
        try
        {
            if (Environment.IsPrivilegedProcess)
            {
                return; // Root reads it anyway.
            }

            (await StateAsync()).Dumps.ShouldBeNull();
        }
        finally
        {
            File.SetUnixFileMode(Factory.BackupsDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
