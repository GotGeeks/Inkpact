namespace Inkpact.Api.Pages;

/// <summary>The <c>Trash:</c> section of the configuration: when what is in the trash is deleted for good (run 2.9b).</summary>
public sealed class TrashOptions
{
    public const string SectionName = "Trash";

    /// <summary>A hundred years: more is a mistake, and a date that far back cannot always be worked out.</summary>
    internal const int MaxRetentionDays = 36_500;

    /// <summary>How many days a page stays in the trash; 0 keeps it until the workspace's owner deletes it.</summary>
    public int RetentionDays { get; set; } = 30;

    /// <summary>False leaves the job out, for tests that run a round themselves.</summary>
    public bool JobEnabled { get; set; } = true;

    /// <summary>How often the job looks for pages whose days are over.</summary>
    public TimeSpan LookEvery { get; set; } = TimeSpan.FromDays(1);

    /// <summary>When it looks first: soon, as a server that is restarted every night would otherwise never get to it.</summary>
    public TimeSpan FirstLookAfter { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>When a page that went to the trash at <paramref name="deletedAt"/> may be deleted; null when only a person does that.</summary>
    public DateTimeOffset? DeletesAt(DateTimeOffset deletedAt, DateTimeOffset? countsFrom) =>
        RetentionDays == 0 ? null : (countsFrom > deletedAt ? countsFrom.Value : deletedAt).AddDays(RetentionDays);
}

public static class TrashExtensions
{
    public static IServiceCollection AddTrash(this IServiceCollection services, IConfiguration config)
    {
        var options = new TrashOptions();
        config.GetSection(TrashOptions.SectionName).Bind(options);
        if (options.RetentionDays is < 0 or > TrashOptions.MaxRetentionDays)
        {
            throw new InvalidOperationException(
                $"Trash:RetentionDays is {options.RetentionDays}, but must be 0 (keep the trash) to {TrashOptions.MaxRetentionDays}.");
        }

        if (options.LookEvery <= TimeSpan.Zero || options.LookEvery.TotalMilliseconds > uint.MaxValue - 1
            || options.FirstLookAfter < TimeSpan.Zero || options.FirstLookAfter.TotalMilliseconds > uint.MaxValue - 1)
        {
            throw new InvalidOperationException("Trash:LookEvery must be positive, Trash:FirstLookAfter not negative, and both no longer than the timer supports.");
        }

        services.AddSingleton(options);
        services.AddSingleton<PageDeletion>();
        services.AddSingleton<WorkspaceDeletion>();
        services.AddSingleton<Account.AccountDeletion>();
        services.AddSingleton<TrashWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<TrashWorker>());
        return services;
    }
}
