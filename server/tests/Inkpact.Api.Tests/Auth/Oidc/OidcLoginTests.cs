using System.Net;
using Inkpact.Api.Auth;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Tests.Auth.Oidc;

/// <summary>Signing in through the provider (run 2.8): who gets in, and as whom.</summary>
public class OidcLoginTests(PostgresFixture postgres) : OidcTestBase(postgres)
{
    [Theory]
    [InlineData("http://localhost")]
    [InlineData("https://notes.example.org")]
    public async Task Someone_links_their_account_signs_out_and_signs_in_with_the_button(string address)
    {
        var browser = await OwnerAsync(address);
        var owner = (await browser.GetStateAsync()).User!;
        (await LinkAsync(browser)).ShouldBe("/settings?oidc=linked");
        (await browser.PostJsonAsync("/api/auth/logout")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeNobodyAsync(browser);

        (await LoginAsync(browser)).ShouldBe("/login");

        (await browser.GetStateAsync()).User.ShouldBe(owner);
        (await browser.GetAsync("/api/workspaces")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AuditTypesAsync()).ShouldBe(
            [AuditEventTypes.SetupCompleted, AuditEventTypes.OidcLinked, AuditEventTypes.Logout, AuditEventTypes.LoginOidc]);
        var events = await UseDbAsync(db => db.AuditEvents.Where(e => e.Type == AuditEventTypes.LoginOidc || e.Type == AuditEventTypes.OidcLinked).ToListAsync());
        events.ShouldAllBe(e => e.UserId == owner.Id && e.Email == null);
        // An ordinary session: in the device list, and gone after signing out everywhere.
        (await UseDbAsync(db => db.Sessions.SingleAsync())).UserId.ShouldBe(owner.Id);
        (await browser.PostJsonAsync("/api/auth/logout-everywhere")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeNobodyAsync(browser);
    }

    [Fact]
    public async Task The_state_names_the_provider()
    {
        (await Browser().GetStateAsync()).Oidc.ShouldBe(new OidcProvider("Authentik"));
    }

    [Fact]
    public async Task A_login_that_no_account_has_signs_nobody_in_and_makes_no_account()
    {
        await OwnerAsync();
        var browser = Browser();

        (await LoginAsync(browser, "a stranger")).ShouldBe("/login?oidc=oidc_not_linked");

        await ShouldBeNobodyAsync(browser);
        (await UseDbAsync(db => db.Users.CountAsync())).ShouldBe(1);
        var refused = await UseDbAsync(db => db.AuditEvents.SingleAsync(e => e.Type == AuditEventTypes.LoginOidcRefused));
        (refused.UserId, refused.Email).ShouldBe((null, null));
    }

    [Fact]
    public async Task The_administrators_email_address_and_name_in_a_token_open_nothing()
    {
        await OwnerAsync();
        var browser = Browser();
        var claims = new Dictionary<string, object>
        {
            ["email"] = AuthTestExtensions.Email,
            ["email_verified"] = true,
            ["preferred_username"] = AuthTestExtensions.Email,
            ["name"] = "Jos",
            ["groups"] = new[] { "admins" },
        };

        (await LoginAsync(browser, AuthTestExtensions.Email, new FakeToken(Claims: claims))).ShouldBe("/login?oidc=oidc_not_linked");

        await ShouldBeNobodyAsync(browser);
        (await LinkOfAsync()).ShouldBe((null, null));
    }

    [Fact]
    public async Task The_same_subject_at_another_provider_is_someone_else()
    {
        await LinkAsync(await OwnerAsync());
        await UseDbAsync(db => db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.OidcIssuer, "https://the-provider-before.example.org/")));
        var browser = Browser();

        (await LoginAsync(browser)).ShouldBe("/login?oidc=oidc_not_linked");

        await ShouldBeNobodyAsync(browser);
    }

    [Fact]
    public async Task A_subject_is_compared_letter_for_letter()
    {
        await LinkAsync(await OwnerAsync(), "abc");

        (await LoginAsync(Browser(), "ABC")).ShouldBe("/login?oidc=oidc_not_linked");
        (await LoginAsync(Browser(), "abc ")).ShouldBe("/login?oidc=oidc_not_linked");
    }

    // ---- where it leads --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("/p/0198c0de?x=1&y=2#here", "/login?redirect=%2Fp%2F0198c0de%3Fx%3D1%26y%3D2%23here")]
    [InlineData("https://evil.example/", "/login?redirect=https%3A%2F%2Fevil.example%2F")]
    [InlineData("//evil.example", "/login?redirect=%2F%2Fevil.example")]
    [InlineData("/x\r\nSet-Cookie: a=b", "/login?redirect=%2Fx%0D%0ASet-Cookie%3A%20a%3Db")]
    public async Task The_address_to_go_on_to_is_only_ever_passed_to_our_own_login_page(string redirect, string page)
    {
        await LinkAsync(await OwnerAsync());

        (await LoginAsync(Browser(), redirect: redirect)).ShouldBe(page);
    }

    [Fact]
    public async Task A_refused_login_keeps_the_address_for_the_next_try_and_a_very_long_one_is_left_out()
    {
        await OwnerAsync();

        (await LoginAsync(Browser(), redirect: "/trash")).ShouldBe("/login?oidc=oidc_not_linked&redirect=%2Ftrash");
        (await LoginAsync(Browser(), redirect: "/" + new string('x', 1000))).ShouldBe("/login?oidc=oidc_not_linked");
    }

    // ---- sessions ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Signing_in_over_someone_elses_session_ends_theirs_and_makes_a_new_one()
    {
        var owner = await OwnerAsync();
        await LinkAsync(owner);
        var ownerId = (await owner.GetStateAsync()).User!.Id;
        var shared = await SomeoneElseAsync("sam@example.com");
        var samId = (await shared.GetStateAsync()).User!.Id;

        (await LoginAsync(shared)).ShouldBe("/login");

        (await shared.GetStateAsync()).User!.Id.ShouldBe(ownerId);
        (await UseDbAsync(db => db.Sessions.CountAsync(s => s.UserId == samId))).ShouldBe(0);
        (await UseDbAsync(db => db.Sessions.CountAsync(s => s.UserId == ownerId))).ShouldBe(2);
        // The session is the new person's, so signing out everywhere on another device ends it.
        (await owner.PostJsonAsync("/api/auth/logout-everywhere")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeNobodyAsync(shared);
    }

    [Fact]
    public async Task A_blocked_account_is_told_so_and_not_signed_in()
    {
        var admin = await OwnerAsync();
        await LinkAsync(await SomeoneElseAsync("person@example.com"));
        var id = await UseDbAsync(db => db.Users.Where(u => u.NormalizedEmail == "person@example.com").Select(u => u.Id).SingleAsync());
        (await admin.PostJsonAsync($"/api/admin/people/{id}/block")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var browser = Browser();

        (await LoginAsync(browser, redirect: "/trash")).ShouldBe("/login?oidc=account_blocked&redirect=%2Ftrash");

        await ShouldBeNobodyAsync(browser);
        (await AuditTypesAsync())[^1].ShouldBe(AuditEventTypes.LoginBlocked);

        (await admin.PostJsonAsync($"/api/admin/people/{id}/unblock")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await LoginAsync(browser);
        (await browser.GetStateAsync()).User!.Id.ShouldBe(id);
    }

    [Fact]
    public async Task An_unlink_that_comes_first_refuses_the_login_that_waited_for_it()
    {
        await LinkAsync(await OwnerAsync());
        var browser = Browser();
        var answer = Provider.Authorize(await StartLoginAsync(browser), Subject);

        await UseDbAsync(async db =>
        {
            await using var unlink = await db.Database.BeginTransactionAsync();
            await db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.OidcIssuer, (string?)null).SetProperty(u => u.OidcSubject, (string?)null));
            var login = ReturnAsync(browser, answer);
            await Task.Delay(500);
            login.IsCompleted.ShouldBeFalse(); // it waits for the row
            await unlink.CommitAsync();
            (await login).ShouldBe("/login?oidc=oidc_not_linked");
            return 0;
        });

        await ShouldBeNobodyAsync(browser);
    }
}
