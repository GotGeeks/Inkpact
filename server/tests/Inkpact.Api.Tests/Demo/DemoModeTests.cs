using System.Net;
using Inkpact.Api.Auth;
using Inkpact.Api.Demo;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Inkpact.Api.Tests.Demo;

/// <summary>A demo says how to get in, and the setting alone lets nobody in.</summary>
public class DemoModeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Dictionary<string, string> On = new() { [DemoMode.Key] = "true" };

    private static DemoMode Read(string? setting) =>
        DemoMode.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [DemoMode.Key] = setting }).Build());

    private static IEnumerable<string> Warnings(InkpactFactory factory) =>
        factory.Logs.Entries
            .Where(e => e.Level == LogLevel.Warning && e.Category.EndsWith(nameof(DemoAnnouncer), StringComparison.Ordinal))
            .Select(e => e.Message);

    [Theory]
    [InlineData(null, false)]
    [InlineData("  ", false)]
    [InlineData("false", false)]
    [InlineData(" True ", true)]
    public void It_is_off_unless_the_setting_says_true(string? setting, bool enabled)
    {
        Read(setting).Enabled.ShouldBe(enabled);
    }

    [Fact]
    public void Anything_else_stops_the_app()
    {
        Should.Throw<InvalidOperationException>(() => Read("yes")).Message.ShouldBe("Demo:Enabled must be true or false.");
    }

    [Fact]
    public void Its_accounts_have_a_password_that_an_account_can_have()
    {
        DemoMode.Accounts.Count.ShouldBe(2);
        foreach (var account in DemoMode.Accounts)
        {
            PasswordPolicy.Validate(DemoMode.Password, account.Email).ShouldBeNull();
            account.Email.ShouldEndWith("@example.com", customMessage: "nobody can have this address");
        }
    }

    [Fact]
    public async Task Another_server_says_nothing_about_it()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());

        var state = await factory.CreateClient().GetStateAsync();

        state.Demo.ShouldBeNull();
        state.SetupRequired.ShouldBeTrue();
        Warnings(factory).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_demo_says_how_to_get_in_and_when_its_notes_are_there()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), settings: On);
        var visitor = factory.CreateClient();

        var empty = await visitor.GetStateAsync();
        empty.SetupRequired.ShouldBeFalse("what fills the demo makes the first account");
        empty.Demo.ShouldNotBeNull().Ready.ShouldBeFalse();
        empty.Demo.Password.ShouldBe(DemoMode.Password);
        empty.Demo.Accounts.ShouldBe(DemoMode.Accounts);

        // What fills it goes through the setup like anyone, with the setup code.
        var (name, email) = DemoMode.Accounts[0];
        (await factory.CreateClient().SetupAsync(email: email, displayName: name, password: DemoMode.Password)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await visitor.GetStateAsync()).Demo!.Ready.ShouldBeFalse();

        await ImportAsync(factory, ImportStates.Running);
        (await visitor.GetStateAsync()).Demo!.Ready.ShouldBeFalse();
        await ImportAsync(factory, ImportStates.Completed);
        (await visitor.GetStateAsync()).Demo!.Ready.ShouldBeTrue();

        (await visitor.LoginAsync(email, DemoMode.Password)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await visitor.GetStateAsync()).User!.Email.ShouldBe(email);
        Warnings(factory).ShouldHaveSingleItem().ShouldContain("Demo__Enabled");
        factory.Logs.Entries.ShouldNotContain(e => e.Category.EndsWith(nameof(SetupCodeAnnouncer), StringComparison.Ordinal), "nobody has to make an administrator");
    }

    [Fact]
    public async Task The_setting_makes_no_accounts_so_a_server_with_real_ones_stays_closed()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), settings: On);
        await factory.SignedInClientAsync();
        var visitor = factory.CreateClient();

        foreach (var (_, email) in DemoMode.Accounts)
        {
            (await visitor.LoginAsync(email, DemoMode.Password)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await visitor.SetupAsync()).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    /// <summary>The one import of the demo, in this state.</summary>
    private static async Task ImportAsync(InkpactFactory factory, string state)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        await db.Imports.ExecuteDeleteAsync();
        var workspace = await db.Workspaces.SingleAsync();
        db.Imports.Add(new ImportRun
        {
            WorkspaceId = workspace.Id,
            UserId = workspace.OwnerId,
            SourceType = "joplin",
            FileName = "demo.jex",
            State = state,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }
}
