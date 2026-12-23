namespace Inkpact.Api.Attachments;

/// <summary>Looks at the stored files once a day, and removes what no page has had for a while (run 2.9b).</summary>
public sealed class StoredFilesWorker(StoredFiles files, AttachmentOptions options, TimeProvider time, ILogger<StoredFilesWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.JobEnabled)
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
                    await files.RunRoundAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Looking for stored files that no page has failed; the next look tries again");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
