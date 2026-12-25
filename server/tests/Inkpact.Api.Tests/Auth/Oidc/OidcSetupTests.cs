using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Auth.Oidc;
using Inkpact.Api.Tests.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Inkpact.Api.Tests.Auth.Oidc;

/// <summary>The settings of the provider (run 2.8, decision 1), and the app with and without them.</summary>
public class OidcSetupTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Authority = "https://auth.example.org/application/o/inkpact/";

    private static OidcOptions Read(string? authority = Authority, string? clientId = "id", string? clientSecret = "secret", string? name = null) =>
        OidcOptions.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Oidc:Authority"] = authority,
            ["Oidc:ClientId"] = clientId,
            ["Oidc:ClientSecret"] = clientSecret,
            ["Oidc:Name"] = name,
        }).Build());

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "Authentik")]
    [InlineData("  ", null)]
    public void Without_settings_or_with_blank_ones_there_is_no_provider(string? blank, string? name)
    {
        Read(blank, blank, blank, name).Enabled.ShouldBeFalse();
    }

    [Theory]
    [InlineData(null, "id", "secret", "Oidc:Authority")]
    [InlineData(Authority, "", "secret", "Oidc:ClientId")]
    [InlineData(Authority, "id", " ", "Oidc:ClientSecret")]
    public void Half_a_configuration_stops_the_app_and_says_what_is_missing(string? authority, string? clientId, string? clientSecret, string missing)
    {
        Should.Throw<InvalidOperationException>(() => Read(authority, clientId, clientSecret)).Message.ShouldStartWith($"{missing} is not set");
    }

    [Theory]
    [InlineData("http://auth.example.org/")]
    [InlineData("auth.example.org")]
    [InlineData("ftp://auth.example.org/")]
    [InlineData("https://user:password@auth.example.org/")]
    [InlineData("https://auth.example.org/?x=1")]
    public void An_address_that_is_not_https_is_refused_without_repeating_it(string authority)
    {
        var message = Should.Throw<InvalidOperationException>(() => Read(authority)).Message;
        message.ShouldStartWith("Oidc:Authority must be");
        message.ShouldNotContain("password@");
    }

    [Theory]
    [InlineData(Authority, Authority)]
    [InlineData("https://auth.example.org/application/o/inkpact/.well-known/openid-configuration", "https://auth.example.org/application/o/inkpact")]
    [InlineData("http://127.0.0.1:9000/", "http://127.0.0.1:9000/")]
    public void An_address_is_taken_also_when_it_is_that_of_the_description(string authority, string taken)
    {
        Read(authority).Authority!.AbsoluteUri.ShouldBe(taken);
    }

    [Fact]
    public void The_name_is_one_line_and_not_too_long()
    {
        Read(name: "  Authentik\n ").Name.ShouldBe("Authentik");
        Read(name: "").Name.ShouldBeNull();
        Should.Throw<InvalidOperationException>(() => Read(name: new string('x', 61))).Message.ShouldStartWith("Oidc:Name");
    }

    // ---- the app -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Without_a_provider_nothing_of_it_is_there()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = await factory.SignedInClientAsync();

        (await client.GetStateAsync()).ShouldSatisfyAllConditions(s => s.Oidc.ShouldBeNull(), s => s.PasswordLogin.ShouldBeTrue());
        foreach (var response in new[]
        {
            await client.PostJsonAsync("/api/auth/oidc/start"),
            await client.PostJsonAsync("/api/invites/oidc", new { token = new string('A', 43), displayName = "Anna", workspaceName = "notes" }),
            await client.PostJsonAsync("/api/account/oidc/link", new { currentPassword = AuthTestExtensions.Password }),
            await client.PostJsonAsync("/api/account/oidc/unlink", new { currentPassword = AuthTestExtensions.Password }),
            await client.GetAsync("/api/auth/oidc/callback?code=a&state=b"),
        })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await response.ReadErrorAsync()).Code.ShouldBe("not_found");
        }
    }

    [Fact]
    public async Task Starting_needs_the_csrf_token_and_is_limited_per_address()
    {
        await using var provider = await FakeOidcProvider.StartAsync();
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), settings: provider.Settings(), perAddressPerMinute: 2);
        using var client = factory.CreateClient();

        (await client.GetStateAsync()).Oidc.ShouldBe(new OidcProvider(null));
        (await client.PostJsonAsync("/api/auth/oidc/start")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var withoutToken = await client.PostJsonWithoutTokenAsync("/api/auth/oidc/start");
        withoutToken.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await withoutToken.ReadErrorAsync()).Code.ShouldBe("csrf_invalid");
        (await client.PostJsonAsync("/api/auth/oidc/start")).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Theory]
    [InlineData("https", true)]
    [InlineData("http", false)]
    public async Task Behind_a_proxy_the_provider_is_told_the_address_of_the_browser_and_the_cookies_fit_it(string scheme, bool secure)
    {
        await using var provider = await FakeOidcProvider.StartAsync();
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), settings: provider.Settings(), remoteIp: "172.18.0.5");
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("http://notes.example.org") });
        // The token without the header: the test's client talks plain HTTP itself and would not send a Secure cookie back.
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/oidc/start") { Content = JsonContent.Create(new { }) };
        request.Headers.Add(CsrfProtection.HeaderName, (await client.GetStateAsync()).CsrfToken);
        request.Headers.Add("X-Forwarded-Proto", scheme);

        var response = await client.SendAsync(request);

        var url = (await response.Content.ReadFromJsonAsync<OidcStart>())!.Url;
        FakeOidcProvider.Asked(url)["redirect_uri"].ShouldBe($"{scheme}://notes.example.org/api/auth/oidc/callback");
        var cookies = response.SetCookies().Select(c => c.ToLowerInvariant()).ToList();
        cookies.Count.ShouldBe(2);
        cookies.ShouldAllBe(c => c.StartsWith("inkpact-oidc") && c.Contains("httponly") && c.Contains("samesite=lax") && c.Contains("path=/api/auth/oidc/callback"));
        cookies.ShouldAllBe(c => c.Contains("; secure") == secure);
    }

    [Theory]
    [InlineData("/signout-oidc")]
    [InlineData("/signout-callback-oidc")]
    [InlineData("/signin-oidc")]
    public async Task The_handlers_own_addresses_do_nothing(string path)
    {
        // By default a GET of the first one signs the person out, from any site.
        await using var provider = await FakeOidcProvider.StartAsync();
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), settings: provider.Settings());
        using var client = await factory.SignedInClientAsync();

        var response = await client.GetAsync(path);

        response.SetCookies().ShouldBeEmpty();
        (await client.GetStateAsync()).User.ShouldNotBeNull();
    }

    // ---- what a failure is called ---------------------------------------------------------------------------------------------

    public static TheoryData<Exception?, bool, string, string> Failures => new()
    {
        { null, false, OidcCodes.Expired, "state_invalid" },
        { new Exception("Correlation failed."), true, OidcCodes.Expired, "browser_unknown" },
        { new TaskCanceledException("the ten seconds are over"), true, OidcCodes.Unavailable, "provider_timeout" },
        { new InvalidOperationException("outer", new IOException("middle", new HttpRequestException(HttpRequestError.NameResolutionError))), true, OidcCodes.Unavailable, "provider_unreachable NameResolutionError" },
        { new InvalidOperationException("outer", new IOException("middle", new HttpRequestException("with words", null, HttpStatusCode.NotFound))), true, OidcCodes.Unavailable, "provider_unreachable 404" },
        { new SecurityTokenSignatureKeyNotFoundException("with words"), true, OidcCodes.Failed, "signature_key_not_published" },
        { new OpenIdConnectProtocolException("with words"), true, OidcCodes.Failed, "answer_invalid" },
        { new FormatException("with words"), true, OidcCodes.Failed, "unexpected FormatException" },
        { null, true, OidcCodes.Failed, "unexpected " },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void A_failure_has_a_code_for_the_person_and_a_reason_without_the_exceptions_words(Exception? exception, bool started, string code, string reason)
    {
        OidcFailure.Of(exception, started).ShouldBe(new OidcFailure(code, reason));
    }
}
