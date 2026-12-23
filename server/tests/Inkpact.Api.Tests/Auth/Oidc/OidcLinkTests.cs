using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Auth.Oidc;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Tests.Auth.Oidc;

/// <summary>Linking a login at the provider to an account, and taking that away again (run 2.8, decision 5).</summary>
public class OidcLinkTests(PostgresFixture postgres) : OidcTestBase(postgres)
{
    private static Task<HttpResponseMessage> UnlinkAsync(HttpClient browser, string? currentPassword = AuthTestExtensions.Password) =>
        browser.PostJsonAsync("/api/account/oidc/unlink", new { currentPassword });

    private static async Task<SignInMethods> MethodsAsync(HttpClient browser) =>
        (await browser.GetFromJsonAsync<SignInMethods>("/api/account/sign-in"))!;

    [Fact]
    public async Task The_account_says_whether_it_has_a_link_and_unlinking_ends_the_way_in()
    {
        var browser = await OwnerAsync();
        (await MethodsAsync(browser)).ShouldBe(new SignInMethods(HasPassword: true, Linked: false));

        (await LinkAsync(browser)).ShouldBe("/settings?oidc=linked");
        (await MethodsAsync(browser)).ShouldBe(new SignInMethods(HasPassword: true, Linked: true));
        (await LinkOfAsync()).ShouldBe((Provider.Issuer, Subject));

        (await UnlinkAsync(browser)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await MethodsAsync(browser)).Linked.ShouldBeFalse();
        (await LoginAsync(Browser())).ShouldBe("/login?oidc=oidc_not_linked");
        (await UnlinkAsync(browser)).StatusCode.ShouldBe(HttpStatusCode.NoContent); // nothing left to do, and nothing written down
        (await AuditTypesAsync()).Count(t => t == AuditEventTypes.OidcUnlinked).ShouldBe(1);
    }

    [Fact]
    public async Task Linking_asks_the_provider_to_let_the_person_sign_in_again_and_a_login_does_not()
    {
        var browser = await OwnerAsync();

        FakeOidcProvider.Asked(await StartLinkAsync(browser))["prompt"].ShouldBe("login");
        FakeOidcProvider.Asked(await StartLoginAsync(browser)).ShouldNotContainKey("prompt");
    }

    [Theory]
    [InlineData("not the password")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Without_the_current_password_nothing_starts_and_nothing_is_unlinked(string? password)
    {
        var browser = await OwnerAsync();
        await LinkAsync(browser);

        foreach (var response in new[] { await AskForLinkAsync(browser, password), await UnlinkAsync(browser, password) })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            var error = await response.ReadErrorAsync();
            (error.Code, error.Field).ShouldBe(("current_password_invalid", "currentPassword"));
        }

        (await LinkOfAsync()).Subject.ShouldBe(Subject);
        (await AuditTypesAsync()).Count(t => t == AuditEventTypes.OidcLinkFailed).ShouldBe(2);
        (await UseDbAsync(db => db.LoginThrottles.SingleAsync())).Failures.ShouldBe(2);

        // The right one starts the count again, as at a login.
        await StartLinkAsync(browser);
        (await UseDbAsync(db => db.LoginThrottles.CountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task Guesses_lock_it_as_they_lock_a_login()
    {
        var browser = await OwnerAsync();
        for (var i = 0; i < 5; i++)
        {
            (await AskForLinkAsync(browser, "a guess")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        var locked = await AskForLinkAsync(browser);

        locked.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await locked.ReadErrorAsync()).Code.ShouldBe("login_locked");
        locked.Headers.RetryAfter.ShouldNotBeNull();
        (await UnlinkAsync(browser)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task An_account_without_a_password_cannot_lose_its_only_way_in()
    {
        var browser = await OwnerAsync();
        await LinkAsync(browser);
        await UseDbAsync(db => db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, (string?)null)));

        var response = await UnlinkAsync(browser, "");

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.ReadErrorAsync()).Code.ShouldBe("oidc_only_way_in");
        (await MethodsAsync(browser)).ShouldBe(new SignInMethods(HasPassword: false, Linked: true));
        (await LoginAsync(Browser())).ShouldBe("/login");
    }

    [Fact]
    public async Task A_provider_that_cannot_be_asked_leaves_the_link_as_it_is()
    {
        var browser = await OwnerAsync();
        await LinkAsync(browser);
        await using var restarted = new InkpactFactory(ConnectionString, settings: Provider.Settings(), keysDirectory: Factory.KeysDirectory);
        await Provider.DisposeAsync();
        using var later = restarted.CreateClient();
        (await later.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await MethodsAsync(later)).ShouldBe(new SignInMethods(HasPassword: true, Linked: true));
    }

    // ---- whose login it is ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_login_that_another_account_has_is_refused_and_stays_theirs()
    {
        await LinkAsync(await OwnerAsync());
        var sam = await SomeoneElseAsync("sam@example.com");

        (await LinkAsync(sam)).ShouldBe("/settings?oidc=oidc_in_use");

        (await LinkOfAsync("sam@example.com")).ShouldBe((null, null));
        (await LinkOfAsync()).Subject.ShouldBe(Subject);
    }

    [Fact]
    public async Task Of_two_people_who_link_the_same_login_at_once_one_gets_it()
    {
        var people = new[] { await OwnerAsync(), await SomeoneElseAsync("sam@example.com") };
        var answers = new List<(HttpClient Browser, string Address)>();
        foreach (var person in people)
        {
            answers.Add((person, Provider.Authorize(await StartLinkAsync(person), Subject)));
        }

        var pages = await Task.WhenAll(answers.Select(a => ReturnAsync(a.Browser, a.Address)));

        pages.ShouldBe(["/settings?oidc=linked", "/settings?oidc=oidc_in_use"], ignoreOrder: true);
        (await UseDbAsync(db => db.Users.CountAsync(u => u.OidcSubject == Subject))).ShouldBe(1);
    }

    [Fact]
    public async Task A_second_login_for_an_account_is_refused_and_the_same_one_again_is_fine()
    {
        var browser = await OwnerAsync();
        await LinkAsync(browser);

        (await LinkAsync(browser, "another login")).ShouldBe("/settings?oidc=oidc_already_linked");
        (await LinkAsync(browser)).ShouldBe("/settings?oidc=linked");

        (await LinkOfAsync()).Subject.ShouldBe(Subject);
        (await AuditTypesAsync()).Count(t => t == AuditEventTypes.OidcLinked).ShouldBe(1);
    }

    [Fact]
    public async Task A_link_with_a_provider_that_is_not_there_any_more_is_replaced()
    {
        var browser = await OwnerAsync();
        await LinkAsync(browser);
        await UseDbAsync(db => db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.OidcIssuer, "https://the-provider-before.example.org/")));

        (await MethodsAsync(browser)).Linked.ShouldBeFalse(); // the button would not sign them in

        (await LinkAsync(browser, "who they are now")).ShouldBe("/settings?oidc=linked");

        (await MethodsAsync(browser)).Linked.ShouldBeTrue();
        (await LinkOfAsync()).ShouldBe((Provider.Issuer, "who they are now"));
    }

    // ---- who finishes it ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Whoever_signed_out_meanwhile_gets_no_link()
    {
        var browser = await OwnerAsync();
        var answer = Provider.Authorize(await StartLinkAsync(browser), Subject);
        await browser.PostJsonAsync("/api/auth/logout");

        (await ReturnAsync(browser, answer)).ShouldBe("/settings?oidc=oidc_session_changed");

        (await LinkOfAsync()).ShouldBe((null, null));
    }

    [Fact]
    public async Task Someone_who_signed_in_on_the_same_browser_meanwhile_gets_no_link_and_gives_none()
    {
        var browser = await OwnerAsync();
        (await SomeoneElseAsync("sam@example.com")).Dispose();
        var answer = Provider.Authorize(await StartLinkAsync(browser), Subject);
        (await browser.LoginAsync("sam@example.com")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ReturnAsync(browser, answer)).ShouldBe("/settings?oidc=oidc_session_changed");

        (await LinkOfAsync()).ShouldBe((null, null));
        (await LinkOfAsync("sam@example.com")).ShouldBe((null, null));
    }

    [Fact]
    public async Task Someone_elses_browser_cannot_be_made_to_finish_a_link()
    {
        // The other way round: Sam starts one with a login of their own, and gets the owner to open the address it ends at.
        var owner = await OwnerAsync();
        var sam = await SomeoneElseAsync("sam@example.com");
        var answer = Provider.Authorize(await StartLinkAsync(sam), "sam's own login");

        (await ReturnAsync(owner, answer)).ShouldBe("/settings?oidc=oidc_expired");

        (await LinkOfAsync()).ShouldBe((null, null));
        (await LinkOfAsync("sam@example.com")).ShouldBe((null, null));
    }

    [Fact]
    public async Task The_endpoints_need_a_session()
    {
        await OwnerAsync();
        var nobody = Browser();

        (await nobody.GetAsync("/api/account/sign-in")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await AskForLinkAsync(nobody)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await UnlinkAsync(nobody)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
