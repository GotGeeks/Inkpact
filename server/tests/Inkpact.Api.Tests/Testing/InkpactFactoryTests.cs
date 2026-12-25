using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Inkpact.Api.Tests.Testing;

public class InkpactFactoryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_finished_app_leaves_the_memory()
    {
        var apps = new List<WeakReference>();
        for (var i = 0; i < 3; i++)
        {
            apps.Add(await RunAsync());
        }

        // What an app was doing when it stopped may hold it for a moment longer.
        for (var i = 0; i < 40 && apps.Exists(app => app.IsAlive); i++)
        {
            await Task.Delay(250);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        apps.Count(app => app.IsAlive).ShouldBe(0, "something keeps finished test apps: see RateLimiterDisposal and InkpactFactory.CreateHost");
    }

    /// <summary>On Linux a watched file can keep a finished app in memory, but only by chance: so this looks at the setting.</summary>
    [Fact]
    public async Task A_test_app_does_not_watch_its_settings_files()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());

        var files = ((IConfigurationRoot)factory.Services.GetRequiredService<IConfiguration>()).Providers.OfType<FileConfigurationProvider>().ToList();

        files.ShouldNotBeEmpty();
        files.ShouldAllBe(file => !file.Source.ReloadOnChange);
    }

    // On its own, so that no variable of the test holds the app.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<WeakReference> RunAsync()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        await factory.SignedInClientAsync();
        return new WeakReference(factory.Services);
    }
}
