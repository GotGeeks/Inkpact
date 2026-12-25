using System.Net;
using System.Net.Http.Json;
using System.Web;
using Inkpact.Api.Auth;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Inkpact.Api.Tests.Auth.Oidc;

/// <summary>
/// Every answer of the provider that must sign nobody in (run 2.8), and what the person and the log are told. In each the login
/// itself is linked, so it would get in if the check were not there.
/// </summary>
public class OidcAnswerTests(PostgresFixture postgres) : OidcTestBase(postgres)
{
    private async Task<HttpClient> LinkedAndSignedOutAsync()
    {
        await LinkAsync(await OwnerAsync());
        return Browser();
    }

    public static TheoryData<string, string> BadTokens => new()
    {
        { "issuer", "issuer_invalid" },
        { "audience", "audience_invalid" },
        { "nonce", "nonce_invalid" },
        { "expired", "token_expired_or_clock_wrong" },
        { "another key", "signature_" },
        { "unpublished key", "signature_key_not_published" },
        { "client secret", "signature_" },
        { "unsigned", "signature_" },
        { "no subject", "subject_missing" },
        { "long subject", "subject_missing" },
    };

    [Theory]
    [MemberData(nameof(BadTokens))]
    public async Task A_token_that_is_not_right_signs_nobody_in(string what, string reason)
    {
        var browser = await LinkedAndSignedOutAsync();
        var token = what switch
        {
            "issuer" => new FakeToken(Issuer: "https://another.example.org/"),
            "audience" => new FakeToken(Audience: "another-app"),
            "nonce" => new FakeToken(Nonce: "a nonce of another login"),
            "expired" => new FakeToken(Expires: DateTime.UtcNow.AddHours(-1)),
            "another key" => new FakeToken(Signature: FakeSignature.AnotherKey),
            "unpublished key" => new FakeToken(Signature: FakeSignature.UnpublishedKey),
            "client secret" => new FakeToken(Signature: FakeSignature.ClientSecret),
            "unsigned" => new FakeToken(Signature: FakeSignature.None),
            "no subject" => new FakeToken(WithoutSubject: true),
            _ => new FakeToken(),
        };

        (await LoginAsync(browser, what == "long subject" ? new string('s', 256) : Subject, token)).ShouldBe("/login?oidc=oidc_failed");

        await ShouldBeNobodyAsync(browser);
        LogLines().ShouldContain(line => line.Contains(reason));
        (await AuditTypesAsync()).Count(t => t == AuditEventTypes.LoginOidcRefused).ShouldBe(1);

        // And the same login with nothing wrong with it gets in.
        (await LoginAsync(browser)).ShouldBe("/login");
        (await browser.GetStateAsync()).User.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_link_is_refused_for_the_same_reasons()
    {
        var browser = await OwnerAsync();

        (await LinkAsync(browser, token: new FakeToken(Signature: FakeSignature.None))).ShouldBe("/settings?oidc=oidc_failed");

        (await LinkOfAsync()).ShouldBe((null, null));
    }

    [Fact]
    public async Task A_key_that_the_provider_replaced_is_picked_up()
    {
        var browser = await LinkedAndSignedOutAsync();
        Provider.ReplaceKey();

        // At the latest at the second try.
        if (await LoginAsync(browser) != "/login")
        {
            (await LoginAsync(browser)).ShouldBe("/login");
        }

        (await browser.GetStateAsync()).User.ShouldNotBeNull();
    }

    // ---- the answer itself ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_answer_works_only_in_the_browser_that_started_it_and_once()
    {
        var browser = await LinkedAndSignedOutAsync();
        var another = Browser();
        var answer = Provider.Authorize(await StartLoginAsync(browser), Subject);

        (await ReturnAsync(another, answer)).ShouldBe("/login?oidc=oidc_expired");
        await ShouldBeNobodyAsync(another);

        (await ReturnAsync(browser, answer)).ShouldBe("/login");
        (await ReturnAsync(browser, answer)).ShouldBe("/login?oidc=oidc_expired");
        // Made-up and stale answers are not written down: anyone can send them.
        (await AuditTypesAsync()).ShouldNotContain(AuditEventTypes.LoginOidcRefused);
    }

    /// <summary>A script that keeps every cookie it was ever given, also those the server clears.</summary>
    private async Task<(Func<string, Task<string>> Return, string Url)> StubbornBrowserAsync()
    {
        var script = Factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        var state = await script.GetAsync("/api/auth/state");
        var kept = state.SetCookies().Select(c => c.Split(';')[0]).ToList();
        var start = new HttpRequestMessage(HttpMethod.Post, "/api/auth/oidc/start") { Content = JsonContent.Create(new { }) };
        start.Headers.Add(CsrfProtection.HeaderName, (await state.Content.ReadFromJsonAsync<AuthState>())!.CsrfToken);
        start.Headers.Add("Cookie", string.Join("; ", kept));
        var started = await script.SendAsync(start);
        kept.AddRange(started.SetCookies().Select(c => c.Split(';')[0]));
        script.DefaultRequestHeaders.Add("Cookie", string.Join("; ", kept));
        return (address => ReturnAsync(script, address), await UrlAsync(started));
    }

    [Theory]
    [InlineData(null, "oidc_not_linked", 1)]
    [InlineData("server_error", "oidc_failed", 1)]
    [InlineData("access_denied", "oidc_cancelled", 0)]
    public async Task An_answer_that_is_sent_again_with_its_cookies_kept_asks_and_writes_nothing(string? error, string code, int refused)
    {
        await OwnerAsync();
        var asked = 0;
        Provider.Intercept = http =>
        {
            asked += http.Request.Path.Value!.EndsWith("/token", StringComparison.Ordinal) ? 1 : 0;
            return Task.FromResult(false);
        };
        var (returnAsync, url) = await StubbornBrowserAsync();
        var answer = error is null ? Provider.Authorize(url, Subject) : Provider.Refuse(url, error);

        (await returnAsync(answer)).ShouldBe($"/login?oidc={code}");
        for (var i = 0; i < 3; i++)
        {
            (await returnAsync(answer)).ShouldBe("/login?oidc=oidc_expired");
        }

        asked.ShouldBe(error is null ? 1 : 0);
        (await AuditTypesAsync()).Count(t => t == AuditEventTypes.LoginOidcRefused).ShouldBe(refused);
        Factory.Logs.Entries.Count(e => e.Category.StartsWith("Inkpact.Api.Auth.Oidc") && e.Level >= LogLevel.Information).ShouldBe(1);
    }

    [Fact]
    public async Task An_answer_after_a_quarter_of_an_hour_is_too_late()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var factory = new InkpactFactory(await FreshDatabaseAsync(), settings: Provider.Settings(), time: clock);
        using var browser = factory.CreateClient(new() { AllowAutoRedirect = false });
        var inTime = Provider.Authorize(await StartLoginAsync(browser), Subject);
        var late = Provider.Authorize(await StartLoginAsync(browser), Subject);

        clock.Advance(TimeSpan.FromMinutes(14));
        (await ReturnAsync(browser, inTime)).ShouldBe("/login?oidc=oidc_not_linked");
        clock.Advance(TimeSpan.FromMinutes(1));
        (await ReturnAsync(browser, late)).ShouldBe("/login?oidc=oidc_expired");
    }

    [Theory]
    [InlineData("")]
    [InlineData("?code=abc")]
    [InlineData("?code=abc&state=made-up")]
    [InlineData("?error=server_error&error_description=made-up")]
    [InlineData("?id_token=abc&state=made-up")]
    public async Task An_answer_that_nobody_asked_for_is_refused(string query)
    {
        var browser = await LinkedAndSignedOutAsync();

        (await ReturnAsync(browser, $"/api/auth/oidc/callback{query}")).ShouldBe("/login?oidc=oidc_expired");

        await ShouldBeNobodyAsync(browser);
        (await AuditTypesAsync()).ShouldNotContain(AuditEventTypes.LoginOidcRefused);
        Factory.Logs.Entries.ShouldNotContain(e => e.Level >= LogLevel.Warning && e.Category.StartsWith("Inkpact.Api.Auth.Oidc"));
    }

    [Fact]
    public async Task A_state_that_was_changed_or_belongs_to_another_flow_is_refused()
    {
        var browser = await LinkedAndSignedOutAsync();
        var first = Provider.Authorize(await StartLoginAsync(browser), Subject);
        var stranger = Provider.Authorize(await StartLoginAsync(Browser()), Subject);
        var mixed = QueryOf(first);
        mixed["state"] = QueryOf(stranger)["state"];
        var changed = QueryOf(first);
        changed["state"] = changed["state"]![..^4] + "AAAA";

        (await ReturnAsync(browser, $"/api/auth/oidc/callback?{mixed}")).ShouldBe("/login?oidc=oidc_expired");
        (await ReturnAsync(browser, $"/api/auth/oidc/callback?{changed}")).ShouldBe("/login?oidc=oidc_expired");

        await ShouldBeNobodyAsync(browser);
    }

    [Fact]
    public async Task The_code_of_another_flow_is_refused_by_pkce()
    {
        // Someone puts the code of their own login into another person's answer.
        var browser = await LinkedAndSignedOutAsync();
        var theirs = QueryOf(Provider.Authorize(await StartLoginAsync(browser), Subject));
        theirs["code"] = QueryOf(Provider.Authorize(await StartLoginAsync(Browser()), "an attacker"))["code"];

        (await ReturnAsync(browser, $"/api/auth/oidc/callback?{theirs}")).ShouldBe("/login?oidc=oidc_failed");

        await ShouldBeNobodyAsync(browser);
        LogLines().ShouldContain(line => line.Contains("provider_error invalid_grant"));
    }

    private static System.Collections.Specialized.NameValueCollection QueryOf(string address) => HttpUtility.ParseQueryString(new Uri(address).Query);

    [Fact]
    public async Task The_provider_can_say_no_and_its_words_go_nowhere()
    {
        var browser = await LinkedAndSignedOutAsync();

        var denied = Provider.Refuse(await StartLoginAsync(browser, "/trash"), "access_denied", "Words of the provider");
        (await ReturnAsync(browser, denied)).ShouldBe("/login?oidc=oidc_cancelled&redirect=%2Ftrash");
        var broken = Provider.Refuse(await StartLoginAsync(browser), "words-of-the-provider", "Words of the provider");
        (await ReturnAsync(browser, broken)).ShouldBe("/login?oidc=oidc_failed");

        await ShouldBeNobodyAsync(browser);
        Factory.Logs.Entries.ShouldNotContain(e => e.Message.Contains("words of the provider", StringComparison.OrdinalIgnoreCase));
        Factory.Logs.Entries.ShouldNotContain(e => e.Message.Contains("words-of-the-provider", StringComparison.OrdinalIgnoreCase));
        LogLines().ShouldContain(line => line.Contains("provider_error other"));
    }

    // ---- the provider is not there -------------------------------------------------------------------------------------------

    public static TheoryData<string> Outages => ["gone", "error", "nonsense", "no addresses", "redirect", "plain http"];

    [Theory]
    [MemberData(nameof(Outages))]
    public async Task A_provider_that_cannot_be_used_is_said_so_and_a_password_still_works(string what)
    {
        await OwnerAsync();
        switch (what)
        {
            case "gone":
                await Provider.DisposeAsync();
                break;
            case "no addresses":
                Provider.Describe = d => d.Remove("authorization_endpoint");
                break;
            case "plain http":
                Provider.Describe = d => d["authorization_endpoint"] = "http://provider.example.org/authorize";
                break;
            default:
                Provider.Intercept = async http =>
                {
                    http.Response.StatusCode = what switch { "error" => 502, "redirect" => 302, _ => 200 };
                    http.Response.Headers.Location = what == "redirect" ? "https://elsewhere.example.org/" : default;
                    await http.Response.WriteAsync("<html>not what was asked</html>");
                    return true;
                };
                break;
        }

        var browser = Browser();
        var response = await browser.PostJsonAsync("/api/auth/oidc/start");

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await response.ReadErrorAsync()).Code.ShouldBe("oidc_unavailable");
        response.SetCookies().ShouldBeEmpty();
        response.Headers.Location.ShouldBeNull();
        LogLines().ShouldHaveSingleItem().ShouldStartWith("The identity provider cannot be used");
        (await browser.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task A_proxy_that_answers_for_a_provider_that_is_off_is_logged_as_unreachable(int status)
    {
        // Traefik answers 404 for a container that was stopped, and other proxies one of the others (run 2.10b).
        await OwnerAsync();
        Provider.Intercept = async http =>
        {
            http.Response.StatusCode = status;
            await http.Response.WriteAsync("404 page not found");
            return true;
        };

        var response = await Browser().PostJsonAsync("/api/auth/oidc/start");

        (await response.ReadErrorAsync()).Code.ShouldBe("oidc_unavailable");
        LogLines().ShouldHaveSingleItem().ShouldBe($"The identity provider cannot be used: provider_unreachable {status}");
    }

    [Theory]
    [InlineData(".well-known/openid-configuration")]
    [InlineData("jwks")]
    public async Task One_answer_that_the_provider_is_busy_does_not_stop_a_sign_in(string address)
    {
        await OwnerAsync();
        var asked = 0;
        Provider.Intercept = http =>
        {
            if (!http.Request.Path.Value!.EndsWith(address, StringComparison.Ordinal) || Interlocked.Increment(ref asked) > 1)
            {
                return Task.FromResult(false);
            }

            http.Response.StatusCode = 503;
            return Task.FromResult(true);
        };

        (await Browser().PostJsonAsync("/api/auth/oidc/start")).StatusCode.ShouldBe(HttpStatusCode.OK);

        asked.ShouldBe(2);
    }

    [Fact]
    public async Task A_provider_that_goes_off_after_its_description_was_read_is_unreachable_too()
    {
        Provider.TakesPushedRequests = true;
        await LinkedAndSignedOutAsync();
        Provider.Intercept = http =>
        {
            http.Response.StatusCode = 404;
            return Task.FromResult(true);
        };

        var response = await Browser().PostJsonAsync("/api/auth/oidc/start");

        (await response.ReadErrorAsync()).Code.ShouldBe("oidc_unavailable");
        LogLines().ShouldHaveSingleItem().ShouldBe("The identity provider cannot be used: provider_unreachable 404");
    }

    [Theory]
    [InlineData("invalid_client")]
    [InlineData("invalid_request")]
    public async Task A_provider_that_refuses_the_client_before_the_browser_goes_there_is_not_said_to_be_away(string error)
    {
        // Authelia and Keycloak take the request from the server first, with the client secret. Keycloak calls a wrong one
        // an invalid request.
        Provider.TakesPushedRequests = true;
        Provider.Intercept = async http =>
        {
            if (!http.Request.Path.Value!.EndsWith("/par", StringComparison.Ordinal))
            {
                return false;
            }

            http.Response.StatusCode = error == "invalid_client" ? 401 : 400;
            await http.Response.WriteAsJsonAsync(new { error, error_description = "Words of the provider" });
            return true;
        };
        await OwnerAsync();

        var browser = Browser();
        var response = await browser.PostJsonAsync("/api/auth/oidc/start");

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await response.ReadErrorAsync()).Code.ShouldBe("oidc_failed");
        response.SetCookies().ShouldBeEmpty();
        LogLines().ShouldHaveSingleItem().ShouldBe($"The identity provider cannot be used: provider_error {error}");
        (await browser.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData("server_error", 500)]
    [InlineData("temporarily_unavailable", 400)]
    public async Task A_provider_that_says_it_does_not_work_now_is_unavailable(string error, int status)
    {
        Provider.TakesPushedRequests = true;
        Provider.Intercept = async http =>
        {
            if (!http.Request.Path.Value!.EndsWith("/par", StringComparison.Ordinal))
            {
                return false;
            }

            http.Response.StatusCode = status;
            await http.Response.WriteAsJsonAsync(new { error });
            return true;
        };
        await OwnerAsync();

        var response = await Browser().PostJsonAsync("/api/auth/oidc/start");

        (await response.ReadErrorAsync()).Code.ShouldBe("oidc_unavailable");
        LogLines().ShouldHaveSingleItem().ShouldBe($"The identity provider cannot be used: provider_error {error}");
    }

    [Fact]
    public async Task Someone_signs_in_at_a_provider_that_takes_the_request_from_the_server()
    {
        Provider.TakesPushedRequests = true;
        var browser = await LinkedAndSignedOutAsync();

        (await LoginAsync(browser)).ShouldBe("/login");

        (await browser.GetStateAsync()).User.ShouldNotBeNull();
    }

    [Fact]
    public async Task It_works_again_once_the_provider_is_back()
    {
        await LinkAsync(await OwnerAsync());
        await using var restarted = new InkpactFactory(await FreshDatabaseAsync(), settings: Provider.Settings());
        using var browser = restarted.CreateClient();
        Provider.Intercept = http =>
        {
            http.Response.StatusCode = 502;
            return Task.FromResult(true);
        };
        (await browser.PostJsonAsync("/api/auth/oidc/start")).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);

        Provider.Intercept = null;

        (await browser.PostJsonAsync("/api/auth/oidc/start")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(500, "<html>an error page</html>", "text/html", "oidc_failed")]
    [InlineData(200, "not json", "application/json", "oidc_failed")]
    [InlineData(200, "{}", "application/json", "oidc_failed")]
    public async Task A_token_endpoint_that_answers_something_else_signs_nobody_in(int status, string body, string type, string code)
    {
        var browser = await LinkedAndSignedOutAsync();
        var answer = Provider.Authorize(await StartLoginAsync(browser), Subject);
        Provider.Intercept = async http =>
        {
            http.Response.StatusCode = status;
            http.Response.ContentType = type;
            await http.Response.WriteAsync(body);
            return true;
        };

        (await ReturnAsync(browser, answer)).ShouldBe($"/login?oidc={code}");

        await ShouldBeNobodyAsync(browser);
    }

    [Fact]
    public async Task A_provider_that_goes_away_half_way_is_said_so()
    {
        var browser = await LinkedAndSignedOutAsync();
        var answer = Provider.Authorize(await StartLoginAsync(browser), Subject);
        await Provider.DisposeAsync();

        (await ReturnAsync(browser, answer)).ShouldBe("/login?oidc=oidc_unavailable");

        LogLines().ShouldContain(line => line.Contains("provider_unreachable"));
        (await AuditTypesAsync()).ShouldNotContain(AuditEventTypes.LoginOidcRefused);
    }

    [Fact]
    public async Task The_client_secret_is_never_sent_over_plain_http_to_another_host()
    {
        // Named by the provider itself, so the settings cannot catch it.
        Provider.Describe = d => d["token_endpoint"] = "http://provider.example.org/token";
        await OwnerAsync();

        (await LoginAsync(Browser())).ShouldBe("/login?oidc=oidc_failed");

        LogLines().ShouldContain(line => line.Contains("address_not_https"));
    }

    [Fact]
    public async Task A_client_secret_that_the_provider_refuses_is_in_the_log_as_that()
    {
        await using var factory = new InkpactFactory(
            await FreshDatabaseAsync(), settings: new Dictionary<string, string>(Provider.Settings()) { ["Oidc:ClientSecret"] = "another secret" });
        using var browser = factory.CreateClient(new() { AllowAutoRedirect = false });

        (await ReturnAsync(browser, Provider.Authorize(await StartLoginAsync(browser), Subject))).ShouldBe("/login?oidc=oidc_failed");

        factory.Logs.Entries.ShouldContain(e => e.Message.Contains("provider_error invalid_client"));
    }
}
