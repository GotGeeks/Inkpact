namespace Inkpact.Api.Backup;

public static class BackupExtensions
{
    public static IServiceCollection AddBackups(this IServiceCollection services, IConfiguration config)
    {
        var options = new BackupOptions();
        config.GetSection(BackupOptions.SectionName).Bind(options);
        services.AddSingleton(options);
        services.AddSingleton<DumpFolder>();
        services.AddSingleton<IBackupSource, BackupSource>();
        services.AddSingleton<DatabaseBackups>();
        services.AddHostedService<BackupWorker>();
        return services;
    }
}
