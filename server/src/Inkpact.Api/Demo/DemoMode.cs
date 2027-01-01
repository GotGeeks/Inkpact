using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Demo;

/// <summary>A made-up person who anyone can sign in as, in a demo.</summary>
public sealed record DemoAccount(string Name, string Email);

/// <summary>What the sign-in page of a demo offers. Not ready: the notes are still being put in.</summary>
public sealed record DemoState(bool Ready, string Password, IReadOnlyList<DemoAccount> Accounts);

/// <summary>
/// A demo (<c>Demo__Enabled</c>): made-up notes, and a sign-in page that says with which accounts to get in. All this does is say
/// so. The accounts and the notes are made from outside, through the same API as everyone uses (<c>web/demo/seed.ts</c>), so the
/// setting never makes an account, and on a server with real ones it opens nothing.
/// </summary>
public sealed record DemoMode(bool Enabled)
{
    public const string Key = "Demo:Enabled";

    /// <summary>For everyone to read: it is on the sign-in page.</summary>
    public const string Password = "only for the demo";

    /// <summary>The first is the administrator. With the second, someone sees how two people write in one page.</summary>
    public static readonly IReadOnlyList<DemoAccount> Accounts =
    [
        new("Noor Visser", "noor@example.com"),
        new("Sam de Wit", "sam@example.com"),
    ];

    public static DemoMode From(IConfiguration config)
    {
        var setting = config[Key]?.Trim();
        var enabled = false;
        if (!string.IsNullOrEmpty(setting) && !bool.TryParse(setting, out enabled))
        {
            throw new InvalidOperationException($"{Key} must be true or false.");
        }

        return new DemoMode(enabled);
    }

    /// <summary>Null on a server that is no demo, and then nothing is looked up.</summary>
    public async Task<DemoState?> GetStateAsync(InkpactDbContext db, CancellationToken cancellationToken)
    {
        if (!Enabled)
        {
            return null;
        }

        // The notes go in as an import. Until that has ended, whoever signs in would see an empty workspace.
        var ready = await db.Imports.AnyAsync(i => i.State == ImportStates.Completed, cancellationToken);
        return new DemoState(ready, Password, Accounts);
    }
}

/// <summary>Says at every start that the server is a demo, for who turned it on without meaning to.</summary>
public sealed class DemoAnnouncer(DemoMode demo, ILogger<DemoAnnouncer> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (demo.Enabled)
        {
            logger.LogWarning("This server is a demo (Demo__Enabled): its sign-in page lets everyone in with the demo's accounts. Do not keep notes of your own here");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
