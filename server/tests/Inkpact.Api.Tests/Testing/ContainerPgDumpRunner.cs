using Inkpact.Data.Upgrade;

namespace Inkpact.Api.Tests.Testing;

/// <summary>Runs pg_dump inside the Postgres container, so the test does not need the client tools on the host.</summary>
public sealed class ContainerPgDumpRunner(PostgresFixture postgres) : IPgDumpRunner
{
    public async Task RunAsync(PgDumpRequest request, CancellationToken cancellationToken)
    {
        var inContainer = $"/tmp/inkpact-test-{Guid.NewGuid():N}.dump";
        var result = await postgres.Container.ExecAsync(
            ["pg_dump", "--format=custom", "--username", request.Username, "--dbname", request.Database, "--file", inContainer],
            cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new BackupFailedException(result.Stderr) { ExitCode = (int?)result.ExitCode };
        }

        await File.WriteAllBytesAsync(
            request.OutputPath, await postgres.Container.ReadFileAsync(inContainer, cancellationToken), cancellationToken);
    }
}

/// <summary>In place of pg_dump: writes what a test wants, or fails as it wants.</summary>
public sealed class FakePgDumpRunner : IPgDumpRunner
{
    public int Runs { get; private set; }

    /// <summary>Gets the path to write to. By default it writes a few bytes.</summary>
    public Func<string, CancellationToken, Task> Run { get; set; } = (path, cancellationToken) => File.WriteAllTextAsync(path, "a dump", cancellationToken);

    public Task RunAsync(PgDumpRequest request, CancellationToken cancellationToken)
    {
        Runs++;
        return Run(request.OutputPath, cancellationToken);
    }
}
