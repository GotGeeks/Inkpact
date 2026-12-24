using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using Inkpact.Api.Admin;
using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Inkpact.Api.Tests.Admin;

/// <summary>
/// The administrator's list of accounts, signing someone out everywhere, and blocking (run 2.9): who may do it, and that a
/// blocked person has no way in left: not a session, a password, a link they made or an invite they sent.
/// </summary>
public class PeopleEndpointTests(PostgresFixture postgres) : LinkTestBase(postgres)
{
    private static string Path(Guid id, string action) => $"/api/admin/people/{id}/{action}";

    private Task<HttpResponseMessage> BlockAsync(Guid id) => Jos.Http.PostJsonAsync(Path(id, "block"));

    private Task<HttpResponseMessage> UnblockAsync(Guid id) => Jos.Http.PostJsonAsync(Path(id, "unblock"));

    private static async Task DoneAsync(Task<HttpResponseMessage> request) => (await request).StatusCode.ShouldBe(HttpStatusCode.NoContent);

    private async Task<IReadOnlyList<AccountSummary>> PeopleAsync(SyncUser? administrator = null) =>
        (await (administrator ?? Jos).Http.GetFromJsonAsync<AccountList>("/api/admin/people"))!.People;

    private async Task<AccountSummary> AccountAsync(Guid id) => (await PeopleAsync()).Single(p => p.Id == id);

    private Task<HttpResponseMessage> LogInAsync(string email, string password = AuthTestExtensions.Password) =>
        Factory.CreateClient().LoginAsync(email, password);

    private static async Task ShouldBeSignedOutAsync(SyncUser user)
    {
        (await user.Http.GetStateAsync()).User.ShouldBeNull();
        (await user.Http.GetAsync("/api/workspaces")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    /// <summary>An open invite from this person to a workspace of theirs, for the address given; answers its token.</summary>
    private async Task<string> InviteFromAsync(Person owner, string email)
    {
        var made = await owner.User.Http.PostJsonAsync("/api/workspaces", new { name = "Club" });
        made.IsSuccessStatusCode.ShouldBeTrue(await made.Content.ReadAsStringAsync());
        var workspaceId = await UseDbAsync(db => db.Workspaces.Where(w => w.OwnerId == owner.Id).Select(w => w.Id).SingleAsync());
        var response = await owner.User.Http.PostJsonAsync($"/api/workspaces/{workspaceId}/invites", new { email, role = "editor" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var url = (await response.Content.ReadFromJsonAsync<InviteCreated>())!.Url;
        return url[(url.LastIndexOf('/') + 1)..];
    }

    // ---- who may -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Everything_under_admin_is_for_the_administrator_only()
    {
        var member = await PersonAsync("Member", WorkspaceRole.Editor);
        var routes = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/admin", StringComparison.Ordinal))
            .Select(e => (Method: e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single(), Path: e.RoutePattern.RawText!.Replace("{userId}", Jos.UserId.ToString())))
            .ToList();
        routes.Count.ShouldBeGreaterThanOrEqualTo(4);

        foreach (var (method, path) in routes)
        {
            Task<HttpResponseMessage> CallAsync(HttpClient client) => method switch
            {
                "GET" => client.GetAsync(path),
                "DELETE" => client.DeleteJsonAsync(path),
                "PUT" => client.PutJsonAsync(path, new { }),
                _ => client.PostJsonAsync(path),
            };

            (await CallAsync(Factory.CreateClient())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, path);
            (await CallAsync(member.User.Http)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
        }

        // Whoever loses the role loses it at once, in the session they have.
        await UseDbAsync(db => db.Users.Where(u => u.Id == Jos.UserId).ExecuteUpdateAsync(set => set.SetProperty(u => u.IsAdmin, false)));
        (await Jos.Http.GetAsync("/api/admin/people")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await BlockAsync(member.Id)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await member.User.Http.GetStateAsync()).User.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("sign-out")]
    [InlineData("block")]
    [InlineData("unblock")]
    public async Task An_account_that_does_not_exist_is_not_found(string action)
    {
        await ExpectAsync(Jos.Http.PostJsonAsync(Path(Guid.NewGuid(), action)), HttpStatusCode.NotFound, "account_not_found");
        await ExpectAsync(Jos.Http.PostJsonAsync($"/api/admin/people/no-id/{action}"), HttpStatusCode.NotFound, "account_not_found");

        (await AuditAsync("account_")).ShouldBeEmpty();
    }

    // ---- the list ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_list_has_every_account_with_the_administrator_first()
    {
        var made = Time.GetUtcNow();
        var zoe = await PersonAsync("Zoe", WorkspaceRole.Viewer);
        var anna = await PersonAsync("Anna");
        await UseDbAsync(db => db.Users.Where(u => u.Id == anna.Id).ExecuteUpdateAsync(set => set
            .SetProperty(u => u.PasswordHash, (string?)null)
            .SetProperty(u => u.OidcIssuer, "https://auth.example.org")
            .SetProperty(u => u.OidcSubject, "anna")));
        Time.Advance(TimeSpan.FromHours(3));
        await zoe.User.LogInAgainAsync(zoe.Email);

        var people = await PeopleAsync();

        people.Select(p => p.DisplayName).Skip(1).ShouldBe(["Anna", "Zoe"]);
        var jos = people[0];
        (jos.Id, jos.IsAdmin, jos.Workspaces, jos.HasPassword, jos.Linked, jos.BlockedAt).ShouldBe((Jos.UserId, true, 1, true, false, null));
        var first = people[1];
        (first.Email, first.IsAdmin, first.HasPassword, first.Linked, first.Devices, first.Workspaces).ShouldBe((anna.Email, false, false, true, 1, 0));
        first.CreatedAt.ShouldBe(made, TimeSpan.FromSeconds(1));
        var second = people[2];
        (second.Devices, second.HasPassword).ShouldBe((2, true));
        second.LastSeenAt!.Value.ShouldBe(made.AddHours(3), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Last_seen_is_the_last_login_for_someone_who_is_signed_in_nowhere_and_nothing_when_they_never_were()
    {
        var person = await PersonAsync("Person");
        var loggedIn = Time.GetUtcNow();
        Guid never = await UseDbAsync(async db =>
        {
            var user = new User { Email = "never@example.com", DisplayName = "Never", CreatedAt = loggedIn };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return user.Id;
        });
        Time.Advance(TimeSpan.FromHours(1));
        await DoneAsync(person.User.Http.PostJsonAsync("/api/auth/logout"));

        var account = await AccountAsync(person.Id);

        account.Devices.ShouldBe(0);
        account.LastSeenAt!.Value.ShouldBe(loggedIn, TimeSpan.FromSeconds(1));
        (await AccountAsync(never)).LastSeenAt.ShouldBeNull();

        // A session that has run out is no device, and no sign of life.
        await LogInAsync(person.Email);
        Time.Advance(TimeSpan.FromDays(31));
        await UseDbAsync(db => db.Sessions.Where(s => s.UserId == person.Id).ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, Time.GetUtcNow())));
        account = (await PeopleAsync(await Jos.LogInAgainAsync())).Single(p => p.Id == person.Id);
        account.Devices.ShouldBe(0);
        account.LastSeenAt!.Value.ShouldBeLessThan(Time.GetUtcNow().AddDays(-30));
    }

    // ---- signing out ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Signing_someone_out_ends_every_device_and_they_can_sign_in_again()
    {
        var person = await PersonAsync("Person", WorkspaceRole.Editor);
        var other = await PersonAsync("Other", WorkspaceRole.Editor);
        var phone = await person.User.LogInAgainAsync(person.Email);
        await using var socket = await person.User.ConnectAsync();
        await socket.JoinAsync(Notebook);

        await DoneAsync(Jos.Http.PostJsonAsync(Path(person.Id, "sign-out")));

        (await socket.ExpectCloseAsync()).CloseStatus.ShouldBe((WebSocketCloseStatus)SyncClose.SessionEnded);
        await ShouldBeSignedOutAsync(person.User);
        await ShouldBeSignedOutAsync(phone);
        (await other.User.Http.GetStateAsync()).User.ShouldNotBeNull();
        (await Jos.Http.GetStateAsync()).User.ShouldNotBeNull();
        (await AuditAsync("account_")).ShouldBe([(AuditEventTypes.AccountSignedOut, person.Id, null, null, null)]);
        await DoneAsync(LogInAsync(person.Email));
    }

    [Fact]
    public async Task The_administrator_signs_themselves_out_under_settings_and_not_here()
    {
        await ExpectAsync(Jos.Http.PostJsonAsync(Path(Jos.UserId, "sign-out")), HttpStatusCode.Conflict, "account_is_yours");

        (await Jos.Http.GetStateAsync()).User.ShouldNotBeNull();
        (await AuditAsync("account_")).ShouldBeEmpty();
    }

    // ---- blocking: getting in ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_blocked_person_is_out_on_every_device_and_cannot_sign_in_until_unblocked()
    {
        var person = await PersonAsync("Person", WorkspaceRole.Editor);
        var phone = await person.User.LogInAgainAsync(person.Email);
        await using var socket = await person.User.ConnectAsync();
        await socket.JoinAsync(Notebook);

        await DoneAsync(BlockAsync(person.Id));

        (await socket.ExpectCloseAsync()).CloseStatus.ShouldBe((WebSocketCloseStatus)SyncClose.SessionEnded);
        await ShouldBeSignedOutAsync(person.User);
        await ShouldBeSignedOutAsync(phone);
        await ExpectAsync(LogInAsync(person.Email), HttpStatusCode.Forbidden, "account_blocked");
        (await UseDbAsync(db => db.Sessions.CountAsync(s => s.UserId == person.Id))).ShouldBe(0);
        var account = await AccountAsync(person.Id);
        (account.BlockedAt is not null, account.Devices).ShouldBe((true, 0));

        await DoneAsync(UnblockAsync(person.Id));

        await ShouldBeSignedOutAsync(person.User); // the old sessions stay gone
        var back = await person.User.LogInAgainAsync(person.Email);
        await using var again = await back.ConnectAsync();
        await again.JoinAsync(Notebook); // and what they had is theirs again
        (await AccountAsync(person.Id)).BlockedAt.ShouldBeNull();
        (await AuditAsync("account_")).Select(a => (a.Type, a.UserId))
            .ShouldBe([(AuditEventTypes.AccountBlocked, person.Id), (AuditEventTypes.AccountUnblocked, person.Id)]);
        (await AuditAsync("login_blocked")).ShouldBe([(AuditEventTypes.LoginBlocked, person.Id, null, null, null)]);
    }

    [Fact]
    public async Task Only_someone_with_the_right_password_hears_that_the_account_is_blocked()
    {
        var person = await PersonAsync("Person");
        await DoneAsync(BlockAsync(person.Id));

        await ExpectAsync(LogInAsync(person.Email, "a wrong password"), HttpStatusCode.Unauthorized, "invalid_credentials");
        await ExpectAsync(LogInAsync("nobody@example.com", "a wrong password"), HttpStatusCode.Unauthorized, "invalid_credentials");

        (await AuditAsync("login_blocked")).ShouldBeEmpty();
        // Wrong ones count as they do for anyone, also when the right one comes in between.
        await ExpectAsync(LogInAsync(person.Email), HttpStatusCode.Forbidden, "account_blocked");
        for (var i = 0; i < 4; i++)
        {
            await ExpectAsync(LogInAsync(person.Email, "a wrong password"), HttpStatusCode.Unauthorized, "invalid_credentials");
        }

        await ExpectAsync(LogInAsync(person.Email), HttpStatusCode.TooManyRequests, "login_locked");
    }

    [Fact]
    public async Task The_administrator_cannot_be_blocked_not_even_in_the_database()
    {
        await ExpectAsync(BlockAsync(Jos.UserId), HttpStatusCode.Conflict, "account_is_admin");

        (await Jos.Http.GetStateAsync()).User.ShouldNotBeNull();
        (await AuditAsync("account_")).ShouldBeEmpty();
        var refused = await Should.ThrowAsync<PostgresException>(() => UseDbAsync(db =>
            db.Users.Where(u => u.IsAdmin).ExecuteUpdateAsync(set => set.SetProperty(u => u.BlockedAt, Time.GetUtcNow()))));
        refused.ConstraintName.ShouldBe("ck_users_administrator_not_blocked");
    }

    [Fact]
    public async Task Doing_it_twice_changes_nothing_and_is_written_down_once()
    {
        var person = await PersonAsync("Person");

        await DoneAsync(UnblockAsync(person.Id)); // was not blocked
        (await person.User.Http.GetStateAsync()).User.ShouldNotBeNull();
        await DoneAsync(BlockAsync(person.Id));
        var since = (await AccountAsync(person.Id)).BlockedAt;
        Time.Advance(TimeSpan.FromHours(1));
        await DoneAsync(BlockAsync(person.Id));

        (await AccountAsync(person.Id)).BlockedAt.ShouldBe(since);
        (await AuditAsync("account_")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_login_that_waited_for_the_block_is_refused()
    {
        var person = await PersonAsync("Person");
        var browser = Factory.CreateClient();
        await browser.GetStateAsync();

        await UseDbAsync(async db =>
        {
            await using var block = await db.Database.BeginTransactionAsync();
            await db.Users.Where(u => u.Id == person.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.BlockedAt, Time.GetUtcNow()));
            var login = browser.LoginAsync(person.Email);
            await Task.Delay(1000);
            login.IsCompleted.ShouldBeFalse(); // it waits for the row
            await block.CommitAsync();
            await ExpectAsync(login, HttpStatusCode.Forbidden, "account_blocked");
            return 0;
        });

        (await browser.GetStateAsync()).User.ShouldBeNull();
    }

    [Fact]
    public async Task A_block_waits_for_a_login_that_holds_the_account_and_then_removes_its_session()
    {
        var person = await PersonAsync("Person");
        await UseDbAsync(async db =>
        {
            // As a login does: the row first, then the session on another connection, then the commit.
            await using var login = await db.Database.BeginTransactionAsync();
            await db.Users.Where(u => u.Id == person.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.DisplayName, u => u.DisplayName));
            var block = BlockAsync(person.Id);
            await Task.Delay(500);
            block.IsCompleted.ShouldBeFalse();
            await UseDbAsync(async other =>
            {
                other.Sessions.Add(new Session { Id = "made-meanwhile", UserId = person.Id, CreatedAt = Time.GetUtcNow(), LastSeenAt = Time.GetUtcNow(), ExpiresAt = Time.GetUtcNow().AddDays(30) });
                return await other.SaveChangesAsync();
            });
            await login.CommitAsync();
            await DoneAsync(block);
            return 0;
        });

        (await UseDbAsync(db => db.Sessions.CountAsync(s => s.UserId == person.Id))).ShouldBe(0);
    }

    [Fact]
    public async Task A_session_that_was_stored_after_the_block_does_not_count_and_does_not_come_back()
    {
        // A sign-up stores its session after its transaction: it holds no lock that the block would wait for.
        var person = await PersonAsync("Person", WorkspaceRole.Editor);
        var session = await UseDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.UserId == person.Id));
        await DoneAsync(BlockAsync(person.Id));
        await UseDbAsync(async db =>
        {
            db.Sessions.Add(session);
            return await db.SaveChangesAsync();
        });

        await ShouldBeSignedOutAsync(person.User);
        (await Factory.Services.GetRequiredService<PostgresTicketStore>().IsActiveAsync(session.Id)).ShouldBeFalse();

        await DoneAsync(UnblockAsync(person.Id));
        await ShouldBeSignedOutAsync(person.User);
    }

    [Fact]
    public async Task Blocking_again_closes_what_a_first_request_that_was_cut_off_left_open()
    {
        var person = await PersonAsync("Person", WorkspaceRole.Editor);
        await using var socket = await person.User.ConnectAsync();
        await socket.JoinAsync(Notebook);
        // As that request left it: committed, and nobody told.
        await UseDbAsync(db => db.Users.Where(u => u.Id == person.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.BlockedAt, Time.GetUtcNow())));

        await DoneAsync(BlockAsync(person.Id));

        (await socket.ExpectCloseAsync()).CloseStatus.ShouldBe((WebSocketCloseStatus)SyncClose.SessionEnded);
    }

    [Fact]
    public async Task A_socket_that_was_being_opened_during_the_block_closes_at_once()
    {
        // The request is let in, and then the account is blocked before the socket listens for the end of its session: here by a
        // trigger on the session's last use, which is written right after it was read. The next check is five minutes away.
        var person = await PersonAsync("Person", WorkspaceRole.Editor);
        await UseDbAsync(db => db.Sessions.Where(s => s.UserId == person.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, Time.GetUtcNow().AddHours(-1))));
        await UseDbAsync(db => db.Database.ExecuteSqlRawAsync("""
            create function test_block_on_use() returns trigger as $$
            begin
              update users set blocked_at = now() where id = new.user_id and not is_admin;
              return new;
            end;
            $$ language plpgsql;

            create trigger test_block_on_use_trigger after update on sessions
              for each row execute function test_block_on_use();
            """));

        await using var socket = await person.User.ConnectAsync();

        (await socket.ExpectCloseAsync()).CloseStatus.ShouldBe((WebSocketCloseStatus)SyncClose.SessionEnded);
    }

    // ---- blocking: what they made --------------------------------------------------------------------------------------

    [Fact]
    public async Task A_link_of_a_blocked_person_opens_nothing_until_they_are_unblocked()
    {
        var person = await PersonAsync("Person", WorkspaceRole.Editor);
        var theirs = await MakeLinkAsync(Notebook, "editor", by: person.User);
        var mine = await MakeLinkAsync(Notebook);
        var guest = await GuestAsync(theirs);
        var other = await GuestAsync(mine);
        async Task<bool> CountsAsync() =>
            (await Jos.Http.GetFromJsonAsync<List<Inkpact.Api.ShareLinks.LinkSummary>>($"/api/pages/{Notebook}/links"))!.Single(l => l.Id == theirs.Id).Counts;
        (await guest.GetAsync($"/api/links/{theirs.Id}/pages/{Notebook}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CountsAsync()).ShouldBeTrue();

        await DoneAsync(BlockAsync(person.Id));

        await ExpectAsync(guest.GetAsync($"/api/links/{theirs.Id}/pages/{Notebook}"), HttpStatusCode.Unauthorized, "link_session_invalid");
        (await OpenAsync(Factory.CreateClient(), theirs.Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CountsAsync()).ShouldBeFalse();
        (await other.GetAsync($"/api/links/{mine.Id}/pages/{Notebook}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await DoneAsync(UnblockAsync(person.Id));

        (await guest.GetAsync($"/api/links/{theirs.Id}/pages/{Notebook}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CountsAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task Blocking_closes_the_sockets_of_the_guests_of_their_links_at_once()
    {
        // The sessions are looked at every five minutes here, so what closes the socket is the news of the block.
        var person = await PersonAsync("Person", WorkspaceRole.Editor);
        var guest = await BrowserAsync(await MakeLinkAsync(Notebook, "editor", by: person.User));
        await using var socket = new SyncTestClient(await OpenSocketAsync(guest.LinkId, guest.CookieHeader));
        await socket.JoinAsync(Notebook);

        await DoneAsync(BlockAsync(person.Id));

        (await socket.ExpectCloseAsync()).CloseStatus.ShouldBe((WebSocketCloseStatus)SyncClose.SessionEnded);
    }

    [Fact]
    public async Task An_invite_of_a_blocked_person_cannot_be_read_or_taken_until_they_are_unblocked()
    {
        var owner = await PersonAsync("Owner");
        var friend = await PersonAsync("Friend");
        var token = await InviteFromAsync(owner, friend.Email);

        await DoneAsync(BlockAsync(owner.Id));

        await ExpectAsync(friend.User.Http.GetAsync($"/api/invites/{token}"), HttpStatusCode.NotFound, "invite_not_found");
        await ExpectAsync(friend.User.Http.PostJsonAsync($"/api/invites/{token}/accept"), HttpStatusCode.NotFound, "invite_not_found");
        await ExpectAsync(
            Factory.CreateClient().PostJsonAsync($"/api/invites/{token}/sign-up", new { displayName = "X", password = "a long new passphrase", workspaceName = "Y" }),
            HttpStatusCode.NotFound, "invite_not_found");
        (await UseDbAsync(db => db.WorkspaceMembers.CountAsync(m => m.UserId == friend.Id))).ShouldBe(0);

        await DoneAsync(UnblockAsync(owner.Id));

        (await friend.User.Http.PostJsonAsync($"/api/invites/{token}/accept")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_invite_that_was_being_taken_during_the_block_is_not_taken()
    {
        var owner = await PersonAsync("Owner");
        var friend = await PersonAsync("Friend");
        var token = await InviteFromAsync(owner, friend.Email);

        await UseDbAsync(async db =>
        {
            // The invite can be read, but not marked used: the request stands still between the two.
            await using var hold = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("lock table workspace_invites in share mode");
            var accept = friend.User.Http.PostJsonAsync($"/api/invites/{token}/accept");
            await Task.Delay(1000);
            accept.IsCompleted.ShouldBeFalse();
            await DoneAsync(BlockAsync(owner.Id));
            await hold.CommitAsync();
            await ExpectAsync(accept, HttpStatusCode.Conflict, "invite_not_open");
            return 0;
        });

        (await UseDbAsync(db => db.WorkspaceMembers.CountAsync(m => m.UserId == friend.Id))).ShouldBe(0);
    }

    [Fact]
    public async Task What_they_shared_with_people_who_have_an_account_goes_on_and_so_do_their_workspaces()
    {
        var owner = await PersonAsync("Owner", WorkspaceRole.Editor);
        var friend = await PersonAsync("Friend");
        (await owner.User.Http.PostJsonAsync($"/api/pages/{Notebook}/shares", new { email = friend.Email, role = "editor" })).IsSuccessStatusCode.ShouldBeTrue();
        await using var socket = await friend.User.ConnectAsync();
        await socket.JoinAsync(Child);

        await DoneAsync(BlockAsync(owner.Id));

        await socket.ExpectSilenceAsync();
        (await friend.User.Http.PostJsonAsync($"/api/workspaces/{WorkspaceId}/pages", new { title = "Still here", parentId = Notebook })).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await UseDbAsync(db => db.WorkspaceMembers.CountAsync(m => m.UserId == owner.Id))).ShouldBe(1);
    }
}
