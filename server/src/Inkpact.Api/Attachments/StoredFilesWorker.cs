namespace Inkpact.Api.Attachments;

/// <summary>
/// Looks once a day at the files that pages have and do not use, and then at the stored files that no page has (run 2.9b).
/// </summary>
public sealed class StoredFilesWorker(
    UnusedAttachments unused, StoredFiles files, AttachmentOptions options, TimeProvider time, ILogger<StoredFilesWorker> logger)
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
                    await unused.RunRoundAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Looking for files that no page uses failed; the next look tries again");
                }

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
