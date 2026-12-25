using System.Runtime.CompilerServices;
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

        apps.Count(app => app.IsAlive).ShouldBe(0, "something keeps finished test apps: see RateLimiterDisposal");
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
