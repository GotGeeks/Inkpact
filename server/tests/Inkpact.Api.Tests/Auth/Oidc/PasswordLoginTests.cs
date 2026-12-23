using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Auth.Oidc;
using Inkpact.Api.Permissions;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Inkpact.Api.Tests.Auth.Oidc;

/// <summary>Passwords turned off, so that the provider is the only way in (run 2.8, decision 7).</summary>
public class PasswordLoginTests(PostgresFixture postgres) : OidcTestBase(postgres)
{
    private static PasswordLogin Read(string? setting, bool provider = true) =>
        PasswordLogin.From(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [PasswordLogin.Key] = setting }).Build(),
            provider ? OidcOptions.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Oidc:Authority"] = "https://auth.example.org/",
                ["Oidc:ClientId"] = "id",
                ["Oidc:ClientSecret"] = "secret",
            }).Build()) : new OidcOptions());

    [Theory]
    [InlineData(null, true)]
    [InlineData("  ", true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData(" False ", false)]
    public void Passwords_are_on_unless_the_setting_says_false(string? setting, bool enabled)
    {
        Read(setting).Enabled.ShouldBe(enabled);
    }

    [Theory]
    [InlineData("no")]
    [InlineData("0")]
    [InlineData("flase")]
    public void Anything_else_stops_the_app_instead_of_leaving_them_on(string setting)
    {
        Should.Throw<InvalidOperationException>(() => Read(setting)).Message.ShouldBe("Auth:PasswordLogin must be true or false.");
    }

    [Fact]
    public void Without_a_provider_they_cannot_be_off()
    {
        Read("true", provider: false).Enabled.ShouldBeTrue();
        Should.Throw<InvalidOperationException>(() => Read("false", provider: false)).Message.ShouldContain("nobody could sign in");
    }

    // ---- the app -------------------------------------------------------------------------------------------------------------

    /// <summary>The same installation, started again with passwords off (or on).</summary>
    private InkpactFactory Restarted(string setting = "false", string? database = null) =>
        new(database ?? ConnectionString, settings: new Dictionary<string, string>(Provider.Settings()) { [PasswordLogin.Key] = setting }, keysDirectory: Factory.KeysDirectory);

    private static HttpClient BrowserOf(InkpactFactory factory) => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static IEnumerable<string> Warnings(InkpactFactory factory) =>
        factory.Logs.Entries.Where(e => e.Category.EndsWith(nameof(UnlinkedAdministratorAnnouncer), StringComparison.Ordinal)).Select(e => e.Message);

    private static async Task ShouldBeOffAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await response.ReadErrorAsync()).Code.ShouldBe("password_login_off");
    }

    [Fact]
    public async Task No_password_signs_anyone_in_the_button_does_and_after_a_restart_with_them_on_they_do_again()
    {
        var owner = await OwnerAsync();
        (await owner.GetStateAsync()).PasswordLogin.ShouldBeTrue();
        await LinkAsync(owner);
        await using (var off = Restarted())
        {
            var browser = BrowserOf(off);
            (await browser.GetStateAsync()).PasswordLogin.ShouldBeFalse();
            var audit = await AuditTypesAsync();

            await ShouldBeOffAsync(await browser.LoginAsync());
            await ShouldBeOffAsync(await browser.LoginAsync(password: "not the password"));
            await ShouldBeOffAsync(await browser.LoginAsync("nobody@example.com"));

            await ShouldBeNobodyAsync(browser);
            (await AuditTypesAsync()).ShouldBe(audit);
            (await UseDbAsync(db => db.LoginThrottles.CountAsync())).ShouldBe(0, "nothing was checked, so nothing counts as a guess");
            (await LoginAsync(browser)).ShouldBe("/login");
            (await browser.GetStateAsync()).User!.Email.ShouldBe(AuthTestExtensions.Email);
            Warnings(off).ShouldBeEmpty();
        }

        await using var on = Restarted("true");
        (await BrowserOf(on).LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task An_invite_is_taken_with_the_button_and_not_with_a_password()
    {
        var owner = await OwnerAsync();
        var workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        var url = (await (await owner.PostJsonAsync($"/api/workspaces/{workspaceId}/invites", new { email = "anna@example.com", role = "editor" }))
            .Content.ReadFromJsonAsync<InviteCreated>())!.Url;
        var token = url[(url.LastIndexOf('/') + 1)..];
        await using var off = Restarted();
        var anna = BrowserOf(off);

        await ShouldBeOffAsync(await anna.PostJsonAsync($"/api/invites/{token}/sign-up", new { displayName = "Anna", password = AuthTestExtensions.Password, workspaceName = "notes" }));
        (await UseDbAsync(db => db.Users.CountAsync())).ShouldBe(1);

        var start = await UrlAsync(await anna.PostJsonAsync($"/api/invites/{token}/oidc", new { displayName = "Anna", workspaceName = "notes" }));
        (await ReturnAsync(anna, Provider.Authorize(start, Subject))).ShouldStartWith($"/invite/{token}?oidc=joined");
    }

    [Fact]
    public async Task The_link_cannot_be_taken_away_also_not_by_someone_with_a_password()
    {
        await LinkAsync(await OwnerAsync());
        await using var off = Restarted();
        var browser = BrowserOf(off);
        await LoginAsync(browser);

        var response = await browser.PostJsonAsync("/api/account/oidc/unlink", new { currentPassword = AuthTestExtensions.Password });

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.ReadErrorAsync()).Code.ShouldBe("oidc_only_way_in");
        (await LinkOfAsync()).Subject.ShouldBe(Subject);
    }

    [Fact]
    public async Task A_new_installation_is_set_up_with_a_password_and_linked_from_there()
    {
        await using var fresh = Restarted(database: await FreshDatabaseAsync());
        var owner = BrowserOf(fresh);
        (await owner.GetStateAsync()).SetupRequired.ShouldBeTrue();
        Warnings(fresh).ShouldBeEmpty();

        (await owner.SetupAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await LinkAsync(owner)).ShouldBe("/settings?oidc=linked");

        (await LoginAsync(BrowserOf(fresh))).ShouldBe("/login");
    }

    [Fact]
    public async Task Every_start_says_that_the_administrator_is_not_linked()
    {
        await OwnerAsync();
        // Someone else's link does not help the administrator.
        await LinkAsync(await SomeoneElseAsync("sam@example.com"));

        await using var off = Restarted();
        using var browser = BrowserOf(off);

        Warnings(off).ShouldHaveSingleItem().ShouldContain("the administrator cannot sign in");
        Warnings(Factory).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Every_start_says_that_the_administrators_link_is_with_another_provider(bool another)
    {
        await LinkAsync(await OwnerAsync());
        if (another)
        {
            // Such as another name for the application in Authentik.
            Provider.Issuer = "https://auth.example.org/application/o/renamed/";
        }

        var asked = new TaskCompletionSource();
        Provider.Intercept = http =>
        {
            asked.TrySetResult();
            return Task.FromResult(false);
        };
        await using var off = Restarted();
        using var browser = BrowserOf(off);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30));

        if (another)
        {
            for (var i = 0; i < 300 && !Warnings(off).Any(); i++)
            {
                await Task.Delay(100);
            }

            Warnings(off).ShouldHaveSingleItem().ShouldContain("another identity provider");
        }
        else
        {
            await UrlAsync(await browser.PostJsonAsync("/api/auth/oidc/start", new { })); // the description is read by now
            await Task.Delay(500);
            Warnings(off).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task A_provider_that_is_down_does_not_hold_up_the_start()
    {
        await LinkAsync(await OwnerAsync());
        var hold = new TaskCompletionSource<bool>();
        Provider.Intercept = _ => hold.Task;
        await using var off = Restarted();

        (await BrowserOf(off).GetStateAsync()).PasswordLogin.ShouldBeFalse();

        hold.SetResult(false);
        Warnings(off).ShouldBeEmpty();
    }
}
