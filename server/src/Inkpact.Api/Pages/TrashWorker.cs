using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Pages;

/// <summary>What one look at the trash did: how many pages went, and in how many workspaces it failed.</summary>
public sealed record TrashRound(int Deleted, int Failed);

/// <summary>Deletes for good, once a day, what has been in the trash for longer than <see cref="TrashOptions.RetentionDays"/> (run 2.9b).</summary>
public sealed class TrashWorker(
    IDbContextFactory<InkpactDbContext> dbFactory, PageDeletion deletion, TrashOptions options, TimeProvider time, ILogger<TrashWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.JobEnabled || options.RetentionDays == 0)
        {
            return;
        }

        try
        {
            var wait = options.FirstLookAfter;
            while (true)
            {
                await Task.Delay(wait, time, stoppingToken);
                wait = options.LookEvery;
                try
                {
                    await RunRoundAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Looking for pages to delete from the trash failed; the next look tries again");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One look: each workspace on its own, so that one that fails does not keep the others. Tests call it directly.</summary>
    public async Task<TrashRound> RunRoundAsync(CancellationToken cancellationToken)
    {
        if (options.RetentionDays == 0)
        {
            return new TrashRound(0, 0);
        }

        var before = time.GetUtcNow().AddDays(-options.RetentionDays);
        List<Guid> workspaces;
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            workspaces = await PageDeletion.TrashedBefore(db, before).Select(p => p.WorkspaceId).Distinct().ToListAsync(cancellationToken);
        }

        var (deleted, failed) = (0, 0);
        foreach (var workspaceId in workspaces)
        {
            try
            {
                deleted += await deletion.DeleteExpiredAsync(workspaceId, before, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                failed++;
                logger.LogError(ex, "Deleting what is long in the trash of workspace {WorkspaceId} failed; the next look tries again", workspaceId);
            }
        }

        return new TrashRound(deleted, failed);
    }
}
