using Inkpact.Data.Upgrade;

namespace Inkpact.Api.Backup;

/// <summary>
/// Looks every hour whether the daily dump is due, by the files that are there: a restart neither skips one nor makes one extra.
/// Also makes the dumps the administrator asks for, so that the app waits for a dump that is being made when it stops.
/// </summary>
public sealed class BackupWorker(
    DatabaseBackups backups, DumpFolder folder, BackupOptions options, TimeProvider time, ILogger<BackupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the start of the app: what follows reads the disk before it first waits.
        await Task.Yield();
        try
        {
            PgDumpBackup.RemoveUnfinished(folder.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remove an unfinished dump");
        }

        try
        {
            await Task.WhenAll(backups.ServeAsync(stoppingToken), options.Daily ? LookAsync(stoppingToken) : Task.CompletedTask);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task LookAsync(CancellationToken cancellationToken)
    {
        var wait = options.FirstLookAfter;
        while (true)
        {
            await Task.Delay(wait, time, cancellationToken);
            // On a new server the first dump follows the first account, not an hour later.
            wait = await backups.LookAsync(cancellationToken) == BackupOutcome.NothingToKeep ? options.FirstLookAfter : options.LookEvery;
        }
    }
}
