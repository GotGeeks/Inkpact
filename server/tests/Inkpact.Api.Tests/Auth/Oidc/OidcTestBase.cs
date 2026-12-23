using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Auth.Oidc;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Auth.Oidc;

/// <summary>The real app with a provider of the tests' own, and what a person does in a browser between the two.</summary>
public abstract class OidcTestBase(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    protected const string Subject = "3f2a-the-subject-at-the-provider";

    protected FakeOidcProvider Provider { get; private set; } = null!;

    protected InkpactFactory Factory { get; private set; } = null!;

    protected string ConnectionString { get; private set; } = "";

    public async Task InitializeAsync()
    {
        Provider = await FakeOidcProvider.StartAsync();
        ConnectionString = await postgres.CreateMigratedDatabaseAsync();
        Factory = new InkpactFactory(ConnectionString, settings: Provider.Settings("Authentik"));
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        await Provider.DisposeAsync();
    }

    /// <summary>For a test that starts an app of its own.</summary>
    protected Task<string> FreshDatabaseAsync() => postgres.CreateMigratedDatabaseAsync();

    /// <summary>A browser: it keeps cookies, and the test looks at each redirect itself.</summary>
    protected HttpClient Browser(string address = "http://localhost") =>
        Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri(address) });

    /// <summary>The administrator, signed in with a password.</summary>
    protected async Task<HttpClient> OwnerAsync(string address = "http://localhost")
    {
        var browser = Browser(address);
        (await browser.SetupAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return browser;
    }

    /// <summary>Another account with the tests' password, signed in.</summary>
    protected async Task<HttpClient> SomeoneElseAsync(string email)
    {
        var hash = Factory.Services.GetRequiredService<IPasswordHasher>().Hash(AuthTestExtensions.Password);
        await UseDbAsync(async db =>
        {
            db.Users.Add(new User { Email = email, DisplayName = "Someone else", PasswordHash = hash, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        var browser = Browser();
        (await browser.LoginAsync(email)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return browser;
    }

    protected static async Task<string> UrlAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Headers.Location.ShouldBeNull();
        return (await response.Content.ReadFromJsonAsync<OidcStart>())!.Url;
    }

    protected static async Task<string> StartLoginAsync(HttpClient browser, string? redirect = null) =>
        await UrlAsync(await browser.PostJsonAsync("/api/auth/oidc/start", new { redirect }));

    protected static Task<HttpResponseMessage> AskForLinkAsync(HttpClient browser, string? currentPassword = AuthTestExtensions.Password) =>
        browser.PostJsonAsync("/api/account/oidc/link", new { currentPassword });

    protected static async Task<string> StartLinkAsync(HttpClient browser) => await UrlAsync(await AskForLinkAsync(browser));

    /// <summary>The browser goes to the address the provider sent it back to; answers which of our pages it lands on.</summary>
    protected static async Task<string> ReturnAsync(HttpClient browser, string address)
    {
        var response = await browser.GetAsync(address);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect, await response.Content.ReadAsStringAsync());
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        return response.Headers.Location!.ToString();
    }

    protected async Task<string> LoginAsync(HttpClient browser, string subject = Subject, FakeToken? token = null, string? redirect = null) =>
        await ReturnAsync(browser, Provider.Authorize(await StartLoginAsync(browser, redirect), subject, token));

    protected async Task<string> LinkAsync(HttpClient browser, string subject = Subject, FakeToken? token = null) =>
        await ReturnAsync(browser, Provider.Authorize(await StartLinkAsync(browser), subject, token));

    protected async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    protected Task<List<string>> AuditTypesAsync() => UseDbAsync(db => db.AuditEvents.OrderBy(e => e.Id).Select(e => e.Type).ToListAsync());

    protected Task<(string? Issuer, string? Subject)> LinkOfAsync(string email = AuthTestExtensions.Email) => UseDbAsync(async db =>
    {
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.NormalizedEmail == email);
        return (user.OidcIssuer, user.OidcSubject);
    });

    /// <summary>What the app's own lines about the provider say, without the level.</summary>
    protected IEnumerable<string> LogLines() => Factory.Logs.Entries.Where(e => e.Category.StartsWith("Inkpact.Api.Auth.Oidc", StringComparison.Ordinal)).Select(e => e.Message);

    protected async Task ShouldBeNobodyAsync(HttpClient browser)
    {
        (await browser.GetStateAsync()).User.ShouldBeNull();
        (await browser.GetAsync("/api/workspaces")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
