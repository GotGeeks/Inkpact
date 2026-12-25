using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Auth.Oidc;
using Inkpact.Api.Permissions;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Inkpact.Api.Tests.Auth.Oidc;

/// <summary>Someone new, who takes an invite with their login at the provider instead of a password (run 2.8, decision 6).</summary>
public class OidcInviteTests(PostgresFixture postgres) : OidcTestBase(postgres)
{
    private const string Invited = "anna@example.com";

    private static async Task<(string Token, Guid WorkspaceId)> InviteAsync(HttpClient owner, string email = Invited, string role = "viewer")
    {
        var workspaceId = (await owner.GetFromJsonAsync<JsonElement>("/api/workspaces"))[0].GetProperty("id").GetGuid();
        var response = await owner.PostJsonAsync($"/api/workspaces/{workspaceId}/invites", new { email, role });
        var url = (await response.Content.ReadFromJsonAsync<InviteCreated>())!.Link;
        return (InviteLinks.TokenOf(url), workspaceId);
    }

    private static Task<HttpResponseMessage> AskAsync(HttpClient browser, string token, string? displayName = "Anna", string? workspaceName = "Anna's notes") =>
        browser.PostJsonAsync("/api/invites/oidc", new { token, displayName, workspaceName });

    private static Task<HttpResponseMessage> SignUpAsync(HttpClient browser, string token) =>
        browser.PostJsonAsync("/api/invites/sign-up", new { token, displayName = "Anna", password = AuthTestExtensions.Password, workspaceName = "Anna's notes" });

    private async Task<string> JoinAsync(HttpClient browser, string token, string subject = Subject, FakeToken? answer = null) =>
        await ReturnAsync(browser, Provider.Authorize(await UrlAsync(await AskAsync(browser, token)), subject, answer));

    /// <summary>The invite's page, which finds the key where the person's tab kept it.</summary>
    private static string Page(string code) => $"/invite?oidc={code}";

    private async Task ShouldBeOpenAsync(string token)
    {
        (await Browser().ReadInviteAsync(token)).State.ShouldBe("open");
        (await UseDbAsync(db => db.Users.CountAsync(u => u.NormalizedEmail == Invited))).ShouldBe(0);
    }

    [Fact]
    public async Task An_invite_and_a_login_make_an_account_without_a_password_that_the_button_signs_in()
    {
        var (token, workspaceId) = await InviteAsync(await OwnerAsync());
        var anna = Browser();

        // What the provider says about the person goes nowhere: the address is the one that was invited.
        var claims = new Dictionary<string, object> { ["email"] = AuthTestExtensions.Email, ["email_verified"] = true, ["name"] = "The provider's name" };
        (await JoinAsync(anna, token, answer: new FakeToken(Claims: claims))).ShouldBe($"/invite?oidc=joined&workspace={workspaceId}");

        var state = (await anna.GetStateAsync()).User!;
        (state.Email, state.DisplayName, state.IsAdmin).ShouldBe((Invited, "Anna", false));
        var user = await UseDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == state.Id));
        (user.PasswordHash, user.OidcIssuer, user.OidcSubject).ShouldBe((null, Provider.Issuer, Subject));
        var roles = await UseDbAsync(db => db.WorkspaceMembers.Where(m => m.UserId == user.Id).Select(m => new { m.WorkspaceId, m.Workspace!.Name, m.Role }).ToListAsync());
        roles.Count.ShouldBe(2);
        roles.Single(r => r.WorkspaceId == workspaceId).Role.ShouldBe(WorkspaceRole.Viewer);
        roles.Single(r => r.WorkspaceId != workspaceId).ShouldSatisfyAllConditions(r => r.Name.ShouldBe("Anna's notes"), r => r.Role.ShouldBe(WorkspaceRole.Owner));
        (await UseDbAsync(db => db.WorkspaceInvites.SingleAsync())).AcceptedById.ShouldBe(user.Id);
        (await UseDbAsync(db => db.AuditEvents.Where(e => e.UserId == user.Id).Select(e => e.Type).ToListAsync()))
            .ShouldBe([AuditEventTypes.AccountCreated, AuditEventTypes.WorkspaceCreated, AuditEventTypes.InviteAccepted], ignoreOrder: true);

        (await anna.GetFromJsonAsync<SignInMethods>("/api/account/sign-in")).ShouldBe(new SignInMethods(HasPassword: false, Linked: true));
        var later = Browser();
        (await LoginAsync(later)).ShouldBe("/login");
        (await later.GetStateAsync()).User!.Id.ShouldBe(user.Id);
        (await Browser().LoginAsync(Invited, "")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_provider_lets_the_person_sign_in_again_and_is_told_nothing_of_the_invite()
    {
        var (token, _) = await InviteAsync(await OwnerAsync());

        var url = await UrlAsync(await AskAsync(Browser(), token));

        FakeOidcProvider.Asked(url)["prompt"].ShouldBe("login");
        url.ShouldNotContain(token);
        url.ShouldNotContain("anna", Case.Insensitive);
        // Nor is it in what only the server can read there: that address stays in the logs of the provider (run 2.10a).
        var options = Factory.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OidcSetup.Scheme);
        var flow = options.StateDataFormat.Unprotect(FakeOidcProvider.Asked(url)["state"]).ShouldNotBeNull();
        flow.Items.Values.ShouldContain("Anna");
        flow.Items.Values.ShouldNotContain(value => value != null && value.Contains(token));
    }

    [Fact]
    public async Task The_longest_names_fit_in_an_address()
    {
        var (token, _) = await InviteAsync(await OwnerAsync());
        var (name, workspace) = (new string('€', 200), new string('字', 200));
        var anna = Browser();

        var answer = Provider.Authorize(await UrlAsync(await AskAsync(anna, token, name, workspace)), Subject);

        answer.Length.ShouldBeLessThan(6000, "Kestrel takes 8 KB for the first line of a request, and so do most proxies");
        (await ReturnAsync(anna, answer)).ShouldStartWith(Page("joined"));
        (await anna.GetStateAsync()).User!.DisplayName.ShouldBe(name);
        (await UseDbAsync(db => db.Workspaces.CountAsync(w => w.Name == workspace))).ShouldBe(1);
    }

    [Fact]
    public async Task Without_a_password_none_is_wrong_and_nothing_gets_locked()
    {
        var (token, _) = await InviteAsync(await OwnerAsync());
        var anna = Browser();
        await JoinAsync(anna, token);
        // The provider is another one now: the button does not work, and linking again asks for a password that never was.
        await UseDbAsync(db => db.Users.Where(u => u.OidcSubject != null).ExecuteUpdateAsync(set => set.SetProperty(u => u.OidcIssuer, "https://the-provider-before.example.org/")));

        for (var i = 0; i < 6; i++)
        {
            foreach (var response in new[]
            {
                await AskForLinkAsync(anna, "a guess"),
                await anna.PostJsonAsync("/api/account/password", new { currentPassword = "a guess", newPassword = "a long new passphrase" }),
            })
            {
                response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
                (await response.ReadErrorAsync()).Code.ShouldBe("password_not_set");
            }
        }

        (await UseDbAsync(db => db.LoginThrottles.CountAsync())).ShouldBe(0);
        (await AuditTypesAsync()).ShouldNotContain(AuditEventTypes.OidcLinkFailed);
    }

    // ---- before going to the provider ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("", "notes", "display_name_invalid", "displayName")]
    [InlineData(null, "notes", "display_name_invalid", "displayName")]
    [InlineData("Anna", " ", "workspace_name_invalid", "workspaceName")]
    public async Task The_names_are_checked_before_anyone_goes_to_the_provider(string? displayName, string workspaceName, string code, string field)
    {
        var (token, _) = await InviteAsync(await OwnerAsync());

        var response = await AskAsync(Browser(), token, displayName, workspaceName);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadErrorAsync()).ShouldBe(new ApiError(code, field));
    }

    public static TheoryData<string> Endings => ["revoked", "expired", "used", "its maker is not the administrator", "the address has an account"];

    private async Task EndAsync(string how, string token)
    {
        switch (how)
        {
            case "revoked":
                await UseDbAsync(db => db.WorkspaceInvites.ExecuteUpdateAsync(set => set.SetProperty(i => i.RevokedAt, DateTimeOffset.UtcNow)));
                break;
            case "expired":
                await UseDbAsync(db => db.WorkspaceInvites.ExecuteUpdateAsync(set => set.SetProperty(i => i.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
                break;
            case "used":
                (await SignUpAsync(Browser(), token)).StatusCode.ShouldBe(HttpStatusCode.OK);
                break;
            case "its maker is not the administrator":
                await UseDbAsync(db => db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.IsAdmin, false)));
                break;
            default:
                await SomeoneElseAsync(Invited);
                break;
        }
    }

    [Theory]
    [MemberData(nameof(Endings))]
    public async Task An_invite_that_cannot_be_taken_starts_nothing(string how)
    {
        var (token, _) = await InviteAsync(await OwnerAsync());
        await EndAsync(how, token);

        var response = await AskAsync(Browser(), token);

        var expected = how == "revoked" ? (HttpStatusCode.NotFound, "invite_not_found") : (HttpStatusCode.Conflict, "invite_not_open");
        (response.StatusCode, (await response.ReadErrorAsync()).Code).ShouldBe(expected);
        response.SetCookies().ShouldNotContain(c => c.StartsWith("inkpact-oidc"));
        (await AskAsync(Browser(), new string('A', 43))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await AskAsync(Browser(), "nonsense")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- what changed while the person was there -----------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Endings))]
    public async Task An_invite_that_ended_meanwhile_makes_no_account(string how)
    {
        var (token, _) = await InviteAsync(await OwnerAsync());
        var anna = Browser();
        var answer = Provider.Authorize(await UrlAsync(await AskAsync(anna, token)), Subject);
        await EndAsync(how, token);
        var accounts = await UseDbAsync(db => db.Users.CountAsync());

        (await ReturnAsync(anna, answer)).ShouldBe(Page("invite_not_open"));

        await ShouldBeNobodyAsync(anna);
        (await UseDbAsync(db => db.Users.CountAsync())).ShouldBe(accounts);
        (await UseDbAsync(db => db.Users.CountAsync(u => u.OidcSubject != null))).ShouldBe(0);
        (await UseDbAsync(db => db.WorkspaceInvites.SingleAsync())).AcceptedAt.HasValue.ShouldBe(how == "used", "a claim that came to nothing is taken back");
    }

    [Fact]
    public async Task A_login_that_has_an_account_makes_no_second_one_and_leaves_the_invite_open()
    {
        var owner = await OwnerAsync();
        await LinkAsync(owner);
        var (token, _) = await InviteAsync(owner);
        var browser = Browser();

        (await JoinAsync(browser, token)).ShouldBe(Page("oidc_in_use"));

        await ShouldBeNobodyAsync(browser);
        await ShouldBeOpenAsync(token);
    }

    [Fact]
    public async Task Of_two_invites_taken_with_one_login_at_once_one_is_used()
    {
        var owner = await OwnerAsync();
        var tokens = new[] { (await InviteAsync(owner)).Token, (await InviteAsync(owner, "bob@example.com")).Token };
        var answers = new List<(HttpClient Browser, string Address)>();
        foreach (var token in tokens)
        {
            var browser = Browser();
            answers.Add((browser, Provider.Authorize(await UrlAsync(await AskAsync(browser, token)), Subject)));
        }

        var pages = await Task.WhenAll(answers.Select(a => ReturnAsync(a.Browser, a.Address)));

        pages.Count(p => p.Contains("oidc=joined")).ShouldBe(1);
        pages.Count(p => p.EndsWith("oidc=oidc_in_use")).ShouldBe(1);
        (await UseDbAsync(db => db.Users.CountAsync(u => u.OidcSubject == Subject))).ShouldBe(1);
        (await UseDbAsync(db => db.WorkspaceInvites.CountAsync(i => i.AcceptedAt == null))).ShouldBe(1);
    }

    [Fact]
    public async Task Of_two_logins_that_take_one_invite_at_once_one_gets_the_account()
    {
        var (token, _) = await InviteAsync(await OwnerAsync());
        var answers = new List<(HttpClient Browser, string Address)>();
        foreach (var subject in new[] { "one", "the other" })
        {
            var browser = Browser();
            answers.Add((browser, Provider.Authorize(await UrlAsync(await AskAsync(browser, token)), subject)));
        }

        var pages = await Task.WhenAll(answers.Select(a => ReturnAsync(a.Browser, a.Address)));

        pages.Count(p => p.Contains("oidc=joined")).ShouldBe(1);
        pages.Count(p => p == Page("invite_not_open")).ShouldBe(1);
        (await UseDbAsync(db => db.Users.CountAsync(u => u.NormalizedEmail == Invited))).ShouldBe(1);
    }

    // ---- who finishes it, and what goes wrong ---------------------------------------------------------------------------------

    [Fact]
    public async Task Whoever_opens_the_answers_address_elsewhere_learns_nothing_of_the_flow()
    {
        // The address is in the logs of the provider and of proxies, and holds, encrypted, what the person filled in.
        var owner = await OwnerAsync();
        var (token, _) = await InviteAsync(owner);
        var anna = Browser();
        var answer = Provider.Authorize(await UrlAsync(await AskAsync(anna, token)), Subject);
        var login = Provider.Authorize(await StartLoginAsync(anna, "/invite"), "another login");

        foreach (var address in new[] { answer, login, answer.Replace("code=", "error=access_denied&was="), answer.Replace("code=", "error=x&was=") })
        {
            (await ReturnAsync(Browser(), address)).ShouldBe("/login?oidc=oidc_expired");
        }

        await ShouldBeOpenAsync(token);
        (await ReturnAsync(anna, answer)).ShouldStartWith(Page("joined")); // and it is still hers to finish
        (await ReturnAsync(anna, answer)).ShouldBe("/login?oidc=oidc_expired");
    }

    [Fact]
    public async Task A_token_with_a_line_break_in_it_does_not_break_the_answer()
    {
        // It decodes to the same bytes, so it is the same invite.
        var (token, _) = await InviteAsync(await OwnerAsync());
        var broken = $"{token[..10]}\r\n{token[10..]}";

        (await JoinAsync(Browser(), broken)).ShouldStartWith(Page("joined"));
    }

    [Theory]
    [InlineData("access_denied", "oidc_cancelled")]
    [InlineData("server_error", "oidc_failed")]
    public async Task When_the_provider_says_no_the_invite_can_be_taken_again(string error, string code)
    {
        var (token, _) = await InviteAsync(await OwnerAsync());
        var anna = Browser();

        (await ReturnAsync(anna, Provider.Refuse(await UrlAsync(await AskAsync(anna, token)), error))).ShouldBe(Page(code));

        await ShouldBeOpenAsync(token);
        (await JoinAsync(anna, token)).ShouldStartWith(Page("joined"));
    }

    [Fact]
    public async Task An_account_that_cannot_be_made_whole_is_not_made()
    {
        var (token, _) = await InviteAsync(await OwnerAsync());
        await UseDbAsync(db => db.Database.ExecuteSqlRawAsync("""
            create function test_refuse_invite_accepted() returns trigger as $$
            begin
              if new.type = 'invite_accepted' then
                raise exception 'refused by the test';
              end if;
              return new;
            end;
            $$ language plpgsql;

            create trigger test_refuse_invite_accepted_trigger before insert on audit_events
              for each row execute function test_refuse_invite_accepted();
            """));
        var anna = Browser();

        (await JoinAsync(anna, token)).ShouldBe(Page("oidc_failed"));

        await ShouldBeNobodyAsync(anna);
        await ShouldBeOpenAsync(token);
        (await UseDbAsync(db => db.Workspaces.CountAsync())).ShouldBe(1);
    }

    [Fact]
    public async Task Someone_who_was_signed_in_on_this_browser_is_signed_out_of_it()
    {
        var owner = await OwnerAsync();
        var (token, _) = await InviteAsync(owner);

        (await JoinAsync(owner, token)).ShouldStartWith(Page("joined"));

        (await owner.GetStateAsync()).User!.Email.ShouldBe(Invited);
        (await UseDbAsync(db => db.Sessions.CountAsync())).ShouldBe(1);
        (await LinkOfAsync()).ShouldBe((null, null));
    }
}
