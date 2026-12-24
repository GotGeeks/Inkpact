namespace Inkpact.Api.Reminders;

/// <summary>The reminder job (run 2.6): whether it runs, and how often it looks for reminders whose time has come.</summary>
public sealed class ReminderOptions
{
    public const string SectionName = "Reminders";

    /// <summary>Off only in tests, which run a round themselves.</summary>
    public bool DeliveryEnabled { get; init; } = true;

    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(30);

    public static ReminderOptions From(IConfiguration config)
    {
        var section = config.GetSection(SectionName);
        var seconds = section.GetValue("IntervalSeconds", 30);
        if (seconds < 1)
        {
            throw new InvalidOperationException($"{SectionName}:IntervalSeconds must be 1 or more.");
        }

        return new ReminderOptions
        {
            DeliveryEnabled = section.GetValue("DeliveryEnabled", true),
            Interval = TimeSpan.FromSeconds(seconds),
        };
    }
}

/// <summary>One for each way: they run beside each other, so that a slow mail server holds up no notification.</summary>
internal sealed class ReminderWorker<TRounds>(
    TRounds rounds,
    ReminderOptions options,
    TimeProvider time,
    ILogger<ReminderWorker<TRounds>> logger) : BackgroundService
    where TRounds : ReminderRounds
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.DeliveryEnabled || !rounds.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(options.Interval, time);
        do
        {
            try
            {
                await rounds.DeliverDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "A round of reminders failed; the next round will retry");
            }
        }
        while (await NextTickAsync(timer, stoppingToken));
    }

    private static async Task<bool> NextTickAsync(PeriodicTimer timer, CancellationToken cancellationToken)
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
}

public static class ReminderSetup
{
    public static IServiceCollection AddReminders(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(ReminderOptions.From(config));
        services.AddSingleton<ReminderDelivery>();
        services.AddSingleton<ReminderMail>();
        services.AddHostedService<ReminderWorker<ReminderDelivery>>();
        services.AddHostedService<ReminderWorker<ReminderMail>>();
        return services;
    }
}
