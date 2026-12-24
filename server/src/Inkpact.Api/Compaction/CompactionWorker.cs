using System.Collections.Concurrent;
using Inkpact.Api.Metrics;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Compaction;

/// <summary>What one round of the worker did.</summary>
public sealed record CompactionRound(int Compacted, int Skipped, int NothingToDo, int Failed, bool SidecarUnavailable, int Refused = 0);

/// <summary>
/// Looks for pages whose log has grown (a threshold of live updates) or has gone quiet (no new update for a while) and
/// compacts them, one at a time: the Yjs sidecar is a single process, so doing them in parallel would gain nothing.
/// Also empties the archive now and then.
/// </summary>
public sealed class CompactionWorker(
    IDbContextFactory<InkpactDbContext> dbFactory,
    Compactor compactor,
    CompactionRequests requests,
    ArchivePurge purge,
    CompactionOptions options,
    TimeProvider time,
    ServerMetrics metrics,
    ILogger<CompactionWorker> logger) : BackgroundService
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(24);

    // Pages left alone for a while because compacting them failed. In memory: a restart retries each once, which is fine.
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset Until, TimeSpan Delay)> _backoff = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(options.PollInterval, time);
        var nextPurge = time.GetUtcNow() + options.PurgeInterval;
        while (await WaitForNextTickAsync(timer, stoppingToken))
        {
            try
            {
                await RunRoundAsync(stoppingToken);
                if (time.GetUtcNow() >= nextPurge)
                {
                    nextPurge = time.GetUtcNow() + options.PurgeInterval;
                    await purge.PurgeAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // The database was away, say. The next tick tries again.
                logger.LogError(ex, "A compaction round failed");
            }
        }
    }

    private static async Task<bool> WaitForNextTickAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>One look at the log and the compactions it leads to. The loop calls it every tick; tests call it directly.</summary>
    public async Task<CompactionRound> RunRoundAsync(CancellationToken cancellationToken)
    {
        int compacted = 0, skipped = 0, nothingToDo = 0, failed = 0, refused = 0;
        var unavailable = false;

        await CountWaitingAsync(cancellationToken);
        var (candidates, asked) = await FindCandidatesAsync(cancellationToken);
        for (var next = 0; next < candidates.Count; next++)
        {
            var pageId = candidates[next];
            CompactionResult result;
            try
            {
                result = await compactor.CompactAsync(pageId, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Not one of the failures the compactor knows. The page rests, as any that failed: the pages waiting longest go
                // first, so it would otherwise end every round before the others had their turn.
                failed++;
                if (!Compactor.IsTransient(ex))
                {
                    logger.LogError(ex, "Compacting page {PageId} failed unexpectedly", pageId);
                    BackOff(pageId, options.FailureBackoff);
                    continue;
                }

                // The database was away, or this page is too much for it. The rest of the round would likely meet the same;
                // the page rests only briefly at first, as nothing may be wrong with it.
                logger.LogError(ex, "Compacting page {PageId} failed on the database; the rest of the round waits", pageId);
                BackOff(pageId, options.PollInterval * 2);
                AskAgain(candidates.Skip(next + 1));
                break;
            }

            if (asked.Contains(pageId) && result is CompactionResult.Skipped or CompactionResult.Unavailable)
            {
                // Asked for and not done: another compaction held the page, or the sidecar was away. Not forgotten.
                requests.Request(pageId);
            }

            switch (result)
            {
                case CompactionResult.Compacted:
                    compacted++;
                    _backoff.TryRemove(pageId, out _);
                    break;
                case CompactionResult.Refused:
                    // Progress: the page is not stuck. A page with more bad updates than one call sets aside is found again by its log.
                    refused++;
                    _backoff.TryRemove(pageId, out _);
                    break;
                case CompactionResult.Skipped:
                    skipped++;
                    break;
                case CompactionResult.NothingToDo:
                    nothingToDo++;
                    break;
                case CompactionResult.Failed:
                    failed++;
                    BackOff(pageId, options.FailureBackoff);
                    break;
                case CompactionResult.Unavailable:
                    // The sidecar is restarting, or this page took it down. Either way the rest of the round would meet
                    // the same, and the page is not tried again at once, so a page that always times out cannot keep
                    // the sidecar busy.
                    unavailable = true;
                    BackOff(pageId, options.FailureBackoff);
                    break;
            }

            if (unavailable)
            {
                AskAgain(candidates.Skip(next + 1));
                break;
            }
        }

        return new CompactionRound(compacted, skipped, nothingToDo, failed, unavailable, refused);

        // The rest of the round is not tried; the pages that were asked for are asked for again.
        void AskAgain(IEnumerable<Guid> left)
        {
            foreach (var pageId in left.Where(asked.Contains))
            {
                requests.Request(pageId);
            }
        }
    }

    /// <summary>
    /// For the metrics, which ask the database nothing themselves. Unknown, and not the last number, when it cannot be counted; the
    /// round goes on then, as compacting matters more than the number.
    /// </summary>
    private async Task CountWaitingAsync(CancellationToken cancellationToken)
    {
        if (!metrics.Enabled)
        {
            return;
        }

        metrics.UpdatesWaiting = null;
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            metrics.UpdatesWaiting = await db.PageUpdates.LongCountAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Counting the updates that wait for compaction failed; the metrics go without that number");
        }
    }

    /// <summary>
    /// The pages that were asked for (<see cref="CompactionRequests"/>) first, whatever their backoff, then pages with enough live
    /// updates, or enough bytes of them, or whose newest one is old, the one waiting longest first.
    /// </summary>
    private async Task<(List<Guid> Candidates, HashSet<Guid> Asked)> FindCandidatesAsync(CancellationToken cancellationToken)
    {
        var asked = requests.Take();
        foreach (var pageId in asked)
        {
            _backoff.TryRemove(pageId, out _);
        }

        var now = time.GetUtcNow();
        var idleBefore = now - options.IdleAfter;
        var threshold = options.UpdateThreshold;
        var bytes = options.LiveBytesThreshold;
        var resting = _backoff.Where(b => b.Value.Until > now).Select(b => b.Key).ToList();

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var due = await db.PageUpdates.AsNoTracking()
            .GroupBy(u => u.PageId)
            .Select(g => new { PageId = g.Key, Count = g.Count(), Bytes = g.Sum(u => (long)u.Data.Length), Newest = g.Max(u => u.CreatedAt) })
            .Where(g => (g.Count >= threshold || g.Bytes >= bytes || g.Newest < idleBefore) && !resting.Contains(g.PageId))
            .OrderBy(g => g.Newest)
            .Select(g => g.PageId)
            .Take(options.PagesPerRound)
            .ToListAsync(cancellationToken);
        return ([.. asked, .. due.Where(id => !asked.Contains(id))], [.. asked]);
    }

    /// <summary>Leaves a page alone for <paramref name="first"/>, or twice as long as the last time when it failed before.</summary>
    private void BackOff(Guid pageId, TimeSpan first)
    {
        var now = time.GetUtcNow();
        _backoff.AddOrUpdate(
            pageId,
            _ => (now + first, first),
            (_, previous) =>
            {
                var delay = TimeSpan.FromTicks(Math.Min(previous.Delay.Ticks * 2, MaxBackoff.Ticks));
                return (now + delay, delay);
            });
    }
}
