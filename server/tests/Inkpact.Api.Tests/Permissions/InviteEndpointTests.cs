using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Permissions;

/// <summary>Invites (run 2.1, decisions 2 and 3): making, listing and revoking them, reading a link, signing up and accepting.</summary>
public class InviteEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string NewPassword = "a long new passphrase";
    private InkpactFactory _factory = null!;
    private HttpClient _admin = null!;
    private Guid _workspaceId;

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        _admin = await _factory.SignedInClientAsync();
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    /// <summary>An account that is not the administrator, signed in on a client of its own, with a private workspace.</summary>
    private async Task<(Guid Id, Guid WorkspaceId, HttpClient Client)> PersonAsync(string email)
    {
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        var (id, workspaceId) = await UseDbAsync(async db =>
        {
            var user = new User { Email = email, DisplayName = "Person", PasswordHash = hasher.Hash(AuthTestExtensions.Password), CreatedAt = DateTimeOffset.UtcNow };
            var own = new Workspace { Name = "Their own", OwnerId = user.Id, CreatedAt = DateTimeOffset.UtcNow };
            db.AddRange(user, own);
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = own.Id, UserId = user.Id, Role = WorkspaceRole.Owner, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return (user.Id, own.Id);
        });
        var client = _factory.CreateClient();
        (await client.LoginAsync(email, AuthTestExtensions.Password)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return (id, workspaceId, client);
    }

    private static async Task<HttpResponseMessage> InviteAsync(HttpClient client, Guid workspaceId, string email, string role = "editor") =>
        await client.PostJsonAsync($"/api/workspaces/{workspaceId}/invites", new { email, role });

    /// <summary>Makes an invite as the administrator and returns its link's token.</summary>
    private async Task<string> TokenAsync(string email = "new@example.com", string role = "editor")
    {
        var response = await InviteAsync(_admin, _workspaceId, email, role);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var created = (await response.Content.ReadFromJsonAsync<InviteCreated>())!;
        return InviteLinks.TokenOf(created.Link);
    }

    private async Task<HttpResponseMessage> SignUpAsync(HttpClient client, string token, string password = NewPassword) =>
        await client.PostJsonAsync("/api/invites/sign-up", new { token, displayName = "Anna", password, workspaceName = "Anna's notes" });

    private Task<List<string>> AuditTypesAsync() => UseDbAsync(db => db.AuditEvents.OrderBy(e => e.Id).Select(e => e.Type).ToListAsync());

    // ---- making an invite ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_invite_answers_its_link_once_and_the_database_keeps_only_the_hash()
    {
        var response = await InviteAsync(_admin, _workspaceId, " New@Example.com ", "viewer");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var answer = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var created = System.Text.Json.JsonSerializer.Deserialize<InviteCreated>(answer, System.Text.Json.JsonSerializerOptions.Web)!;
        created.Link.ShouldStartWith("http://localhost/invite#"); // a browser keeps to itself what stands after the #
        var token = InviteLinks.TokenOf(created.Link);
        // A web app from before run 2.10a would hand out what it finds here without the key.
        answer.TryGetProperty("url", out _).ShouldBeFalse();
        var invite = await UseDbAsync(db => db.WorkspaceInvites.SingleAsync());
        (invite.Id, invite.Email, invite.Role).ShouldBe((created.Id, "new@example.com", WorkspaceRole.Viewer));
        invite.TokenHash.ShouldBe(SHA256.HashData(Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/') + "=")));
        (invite.ExpiresAt - invite.CreatedAt).ShouldBe(TimeSpan.FromDays(7));
        created.ExpiresAt.ShouldBe(invite.ExpiresAt);
        var audit = await UseDbAsync(db => db.AuditEvents.SingleAsync(e => e.Type == AuditEventTypes.InviteCreated));
        (audit.Email, audit.WorkspaceId).ShouldBe(("new@example.com", _workspaceId));
    }

    [Fact]
    public async Task A_new_invite_for_the_same_address_revokes_the_open_one()
    {
        var first = await TokenAsync();

        var second = await TokenAsync();

        (await UseDbAsync(db => db.WorkspaceInvites.CountAsync(i => i.RevokedAt == null))).ShouldBe(1);
        (await _admin.OpenInviteAsync(first)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _admin.OpenInviteAsync(second)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("not an address", "editor", "email_invalid", "email")]
    [InlineData("new@example.com", "owner", "invite_role_invalid", "role")]
    [InlineData("new@example.com", null, "invite_role_invalid", "role")]
    [InlineData("JOS@example.com", "editor", "invite_self", "email")]
    public async Task An_invite_needs_an_address_a_role_and_someone_else(string email, string? role, string code, string field)
    {
        var response = await _admin.PostJsonAsync($"/api/workspaces/{_workspaceId}/invites", new { email, role });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadErrorAsync()).ShouldBe(new ApiError(code, field));
        (await UseDbAsync(db => db.WorkspaceInvites.CountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task A_member_already_is_not_invited()
    {
        var (personId, _, _) = await PersonAsync("member@example.com");
        await UseDbAsync(async db =>
        {
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = personId, Role = WorkspaceRole.Viewer, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });

        var response = await InviteAsync(_admin, _workspaceId, "member@example.com");

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.ReadErrorAsync()).Code.ShouldBe("already_member");
    }

    [Fact]
    public async Task A_workspace_has_at_most_fifty_open_invites_and_expired_ones_do_not_count()
    {
        for (var i = 0; i < InviteEndpoints.MaxOpen; i++)
        {
            (await InviteAsync(_admin, _workspaceId, $"person{i}@example.com")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var response = await InviteAsync(_admin, _workspaceId, "one-more@example.com");
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.ReadErrorAsync()).Code.ShouldBe("too_many_invites");
        // A new invite for an address that has one replaces it, so it does not count twice.
        (await InviteAsync(_admin, _workspaceId, "person0@example.com")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await UseDbAsync(db => db.WorkspaceInvites.Where(i => i.Email == "person1@example.com").ExecuteUpdateAsync(set => set.SetProperty(i => i.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        (await InviteAsync(_admin, _workspaceId, "one-more@example.com")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_owner_who_is_not_the_administrator_invites_an_account_but_not_a_new_address()
    {
        await PersonAsync("friend@example.com");
        var (_, ownId, owner) = await PersonAsync("owner@example.com");

        (await InviteAsync(owner, ownId, "friend@example.com")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var refused = await InviteAsync(owner, ownId, "stranger@example.com");

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await refused.ReadErrorAsync()).ShouldBe(new ApiError("invite_needs_admin", "email"));
        (await UseDbAsync(db => db.WorkspaceInvites.Select(i => i.Email).ToListAsync())).ShouldBe(["friend@example.com"]);
    }

    [Theory]
    [InlineData(WorkspaceRole.Editor)]
    [InlineData(WorkspaceRole.Viewer)]
    public async Task Only_the_owner_makes_lists_and_revokes_invites(WorkspaceRole role)
    {
        var token = await TokenAsync();
        var inviteId = await UseDbAsync(db => db.WorkspaceInvites.Select(i => i.Id).SingleAsync());
        var (personId, _, person) = await PersonAsync("member@example.com");
        await UseDbAsync(async db =>
        {
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = personId, Role = role, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });

        (await InviteAsync(person, _workspaceId, "other@example.com")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await person.GetAsync($"/api/workspaces/{_workspaceId}/invites")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await person.DeleteJsonAsync($"/api/workspaces/{_workspaceId}/invites/{inviteId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _admin.OpenInviteAsync(token)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_stranger_does_not_learn_that_the_workspace_exists()
    {
        var (_, _, stranger) = await PersonAsync("stranger@example.com");

        (await InviteAsync(stranger, _workspaceId, "other@example.com")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.GetAsync($"/api/workspaces/{_workspaceId}/invites")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- listing and revoking ------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_owner_sees_the_open_invites_without_their_tokens()
    {
        await TokenAsync("first@example.com", "viewer");
        await TokenAsync("second@example.com");
        await TokenAsync("expired@example.com");
        await UseDbAsync(db => db.WorkspaceInvites.Where(i => i.Email == "expired@example.com").ExecuteUpdateAsync(set => set.SetProperty(i => i.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));

        var response = await _admin.GetAsync($"/api/workspaces/{_workspaceId}/invites");

        var text = await response.Content.ReadAsStringAsync();
        text.ShouldNotContain("token", Case.Insensitive);
        text.ShouldNotContain("/invite");
        var list = (await response.Content.ReadFromJsonAsync<List<OpenInvite>>())!;
        list.Select(i => (i.Email, i.Role, i.InvitedBy)).ShouldBe([("first@example.com", "viewer", "Jos"), ("second@example.com", "editor", "Jos")]);
        list.ShouldAllBe(i => i.Counts);
    }

    /// <summary>It stays in the list, as it opens again when its maker is back; but the owner sees that it does nothing now.</summary>
    [Fact]
    public async Task The_owner_sees_which_invites_do_not_count_any_more()
    {
        var (friendId, _, _) = await PersonAsync("friend@example.com");
        await TokenAsync("first@example.com");
        await TokenAsync("second@example.com");
        await UseDbAsync(db => db.WorkspaceInvites.Where(i => i.Email == "second@example.com").ExecuteUpdateAsync(set => set.SetProperty(i => i.CreatedById, friendId)));

        var list = await _admin.GetFromJsonAsync<List<OpenInvite>>($"/api/workspaces/{_workspaceId}/invites");

        list!.Select(i => (i.Email, i.Counts)).ShouldBe([("first@example.com", true), ("second@example.com", false)]);
    }

    [Fact]
    public async Task The_owner_revokes_an_invite_and_its_link_stops_working()
    {
        var token = await TokenAsync();
        var inviteId = await UseDbAsync(db => db.WorkspaceInvites.Select(i => i.Id).SingleAsync());

        (await _admin.DeleteJsonAsync($"/api/workspaces/{_workspaceId}/invites/{inviteId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await _admin.OpenInviteAsync(token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SignUpAsync(_factory.CreateClient(), token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await AuditTypesAsync()).ShouldContain(AuditEventTypes.InviteRevoked);
        var again = await _admin.DeleteJsonAsync($"/api/workspaces/{_workspaceId}/invites/{inviteId}");
        again.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await again.ReadErrorAsync()).Code.ShouldBe("invite_not_found");
    }

    [Fact]
    public async Task An_invite_of_another_workspace_cannot_be_revoked_through_this_one()
    {
        await TokenAsync();
        var inviteId = await UseDbAsync(db => db.WorkspaceInvites.Select(i => i.Id).SingleAsync());
        var (_, ownId, owner) = await PersonAsync("owner@example.com");

        (await owner.DeleteJsonAsync($"/api/workspaces/{ownId}/invites/{inviteId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await UseDbAsync(db => db.WorkspaceInvites.SingleAsync())).RevokedAt.ShouldBeNull();
    }

    // ---- reading a link ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_open_link_says_where_it_leads_to_anyone_who_has_it()
    {
        var token = await TokenAsync("new@example.com", "viewer");

        var details = (await _factory.CreateClient().ReadInviteAsync(token));

        details.State.ShouldBe("open");
        (details.WorkspaceName, details.InvitedBy, details.Role, details.Email, details.HasAccount).ShouldBe(("Private", "Jos", "viewer", "new@example.com", false));
        details.ExpiresAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_link_for_an_address_with_an_account_says_so()
    {
        await PersonAsync("friend@example.com");
        var token = await TokenAsync("friend@example.com");

        var details = (await _factory.CreateClient().ReadInviteAsync(token));

        details.HasAccount.ShouldBe(true);
    }

    [Fact]
    public async Task An_expired_or_used_link_says_only_that()
    {
        var expired = await TokenAsync("late@example.com");
        await UseDbAsync(db => db.WorkspaceInvites.ExecuteUpdateAsync(set => set.SetProperty(i => i.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        var used = await TokenAsync("new@example.com");
        (await SignUpAsync(_factory.CreateClient(), used)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var anonymous = _factory.CreateClient();
        (await anonymous.ReadInviteAsync(expired)).ShouldBe(new InviteDetails("expired", null, null, null, null, null, null));
        (await anonymous.ReadInviteAsync(used)).ShouldBe(new InviteDetails("used", null, null, null, null, null, null));
    }

    [Theory]
    [InlineData("not-a-token")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA*")]
    public async Task An_unknown_or_malformed_link_is_not_found(string token)
    {
        var response = await _factory.CreateClient().OpenInviteAsync(token);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.ReadErrorAsync()).Code.ShouldBe("invite_not_found");
    }

    [Fact]
    public async Task The_token_is_not_taken_from_the_address()
    {
        // Every proxy on the way logs an address (run 2.10a).
        var (_, _, friend) = await PersonAsync("friend@example.com");
        var token = await TokenAsync("friend@example.com");
        var account = new { displayName = "Anna", password = NewPassword, workspaceName = "notes" };

        foreach (var response in new[]
        {
            await friend.GetAsync($"/api/invites/{token}"),
            await friend.PostJsonAsync($"/api/invites/{token}/sign-up", account),
            await friend.PostJsonAsync($"/api/invites/{token}/oidc", account),
            await friend.PostJsonAsync($"/api/invites/{token}/accept"),
            await friend.PostJsonAsync($"/api/invites/open?token={token}", new { }),
            await friend.PostJsonAsync($"/api/invites/sign-up?token={token}", account),
            await friend.PostJsonAsync($"/api/invites/accept?token={token}", new { }),
        })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, response.RequestMessage!.RequestUri!.ToString());
        }

        (await friend.ReadInviteAsync(token)).State.ShouldBe("open");
    }

    [Fact]
    public async Task Reading_links_is_limited_per_address_as_login_is_and_counted_apart()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), perAddressPerMinute: 3);
        var client = factory.CreateClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add((await client.OpenInviteAsync(new string('A', 43))).StatusCode);
        }

        statuses.ShouldContain(HttpStatusCode.TooManyRequests);
        // Counted apart from login: someone else behind the same router can still sign in.
        (await client.PostJsonAsync("/api/auth/login", new { })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---- signing up through a link -------------------------------------------------------------------------------------

    [Fact]
    public async Task Signing_up_makes_the_account_its_own_workspace_and_the_membership_and_signs_in()
    {
        var token = await TokenAsync("new@example.com", "viewer");
        var anna = _factory.CreateClient();

        var response = await SignUpAsync(anna, token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<InviteJoined>())!.WorkspaceId.ShouldBe(_workspaceId);
        var user = await UseDbAsync(db => db.Users.SingleAsync(u => u.NormalizedEmail == "new@example.com"));
        (user.DisplayName, user.IsAdmin).ShouldBe(("Anna", false));
        var roles = await UseDbAsync(db => db.WorkspaceMembers.Where(m => m.UserId == user.Id).Select(m => new { m.Workspace!.Name, m.Role, m.Workspace.OwnerId }).ToListAsync());
        roles.Select(r => (r.Name, r.Role)).OrderBy(r => r.Name).ShouldBe([("Anna's notes", WorkspaceRole.Owner), ("Private", WorkspaceRole.Viewer)]);
        roles.Single(r => r.Role == WorkspaceRole.Owner).OwnerId.ShouldBe(user.Id);
        var invite = await UseDbAsync(db => db.WorkspaceInvites.SingleAsync());
        invite.AcceptedById.ShouldBe(user.Id);
        invite.AcceptedAt.ShouldNotBeNull();
        (await anna.GetStateAsync()).User!.Email.ShouldBe("new@example.com");
        var audit = await UseDbAsync(db => db.AuditEvents.Where(e => e.UserId == user.Id).OrderBy(e => e.Id).Select(e => new { e.Type, e.Email, e.WorkspaceId }).ToListAsync());
        // One batch: the identity column doesn't promise the order of the rows inside it.
        audit.Select(e => e.Type).ShouldBe([AuditEventTypes.AccountCreated, AuditEventTypes.WorkspaceCreated, AuditEventTypes.InviteAccepted], ignoreOrder: true);
        var created = audit.Single(e => e.Type == AuditEventTypes.AccountCreated);
        (created.Email, created.WorkspaceId).ShouldBe(("new@example.com", _workspaceId));
        (await anna.GetAsync($"/api/workspaces/{_workspaceId}/pages")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anna.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = "Not mine to make" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Signing_up_is_all_or_nothing()
    {
        var token = await TokenAsync();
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
        var anna = _factory.CreateClient();

        var response = await SignUpAsync(anna, token);

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        (await UseDbAsync(db => db.Users.CountAsync())).ShouldBe(1);
        (await UseDbAsync(db => db.Workspaces.CountAsync())).ShouldBe(1);
        (await UseDbAsync(db => db.WorkspaceMembers.CountAsync())).ShouldBe(1);
        (await UseDbAsync(db => db.WorkspaceInvites.SingleAsync())).AcceptedAt.ShouldBeNull();
        (await anna.GetStateAsync()).User.ShouldBeNull();
    }

    [Theory]
    [InlineData("", "a long new passphrase", "notes", "display_name_invalid", "displayName")]
    [InlineData("Anna", "short", "notes", "password_too_short", "password")]
    [InlineData("Anna", "a long new passphrase", " ", "workspace_name_invalid", "workspaceName")]
    public async Task Signing_up_takes_setups_rules(string displayName, string password, string workspaceName, string code, string field)
    {
        var token = await TokenAsync();

        var response = await _factory.CreateClient().PostJsonAsync("/api/invites/sign-up", new { token, displayName, password, workspaceName });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadErrorAsync()).ShouldBe(new ApiError(code, field));
        (await UseDbAsync(db => db.Users.CountAsync())).ShouldBe(1);
    }

    [Fact]
    public async Task A_password_that_is_the_invited_address_is_refused()
    {
        var token = await TokenAsync("long-enough-address@example.com");

        var response = await SignUpAsync(_factory.CreateClient(), token, "long-enough-address@example.com");

        (await response.ReadErrorAsync()).Code.ShouldBe("password_same_as_email");
    }

    [Fact]
    public async Task An_expired_or_used_link_makes_no_account()
    {
        var token = await TokenAsync();
        (await SignUpAsync(_factory.CreateClient(), token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var used = await SignUpAsync(_factory.CreateClient(), token);
        used.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await used.ReadErrorAsync()).Code.ShouldBe("invite_not_open");

        var late = await TokenAsync("late@example.com");
        await UseDbAsync(db => db.WorkspaceInvites.Where(i => i.Email == "late@example.com").ExecuteUpdateAsync(set => set.SetProperty(i => i.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        var expired = await SignUpAsync(_factory.CreateClient(), late);
        expired.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await expired.ReadErrorAsync()).Code.ShouldBe("invite_not_open");
        (await UseDbAsync(db => db.Users.CountAsync())).ShouldBe(2);
    }

    [Fact]
    public async Task Two_sign_ups_with_one_link_at_once_make_one_account()
    {
        var token = await TokenAsync();

        var responses = await Task.WhenAll(
            SignUpAsync(_factory.CreateClient(), token),
            SignUpAsync(_factory.CreateClient(), token));

        responses.Select(r => r.StatusCode).OrderBy(s => s).ShouldBe([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        (await responses.Single(r => r.StatusCode == HttpStatusCode.Conflict).ReadErrorAsync()).Code.ShouldBe("invite_not_open");
        (await UseDbAsync(db => db.Users.CountAsync(u => u.NormalizedEmail == "new@example.com"))).ShouldBe(1);
    }

    [Fact]
    public async Task Sign_ups_with_different_links_at_once_all_make_their_account()
    {
        // Each sign-up claims its own invite row. Serializable transactions here stopped each other on shared index pages,
        // and a stopped one was refused as if its link were used (found by invites.spec, which signs up in parallel).
        var emails = Enumerable.Range(1, 8).Select(i => $"person{i}@example.com").ToList();
        var tokens = new List<string>();
        foreach (var email in emails)
        {
            tokens.Add(await TokenAsync(email));
        }

        var responses = await Task.WhenAll(tokens.Select(token => SignUpAsync(_factory.CreateClient(), token)));

        responses.Select(r => r.StatusCode).ShouldAllBe(status => status == HttpStatusCode.OK);
        (await UseDbAsync(db => db.Users.CountAsync(u => emails.Contains(u.NormalizedEmail)))).ShouldBe(emails.Count);
    }

    [Fact]
    public async Task An_address_that_got_an_account_meanwhile_is_not_taken_twice()
    {
        var token = await TokenAsync("friend@example.com");
        await PersonAsync("friend@example.com");

        var response = await SignUpAsync(_factory.CreateClient(), token);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.ReadErrorAsync()).Code.ShouldBe("invite_not_open");
    }

    [Fact]
    public async Task An_invite_whose_maker_is_no_longer_the_administrator_makes_no_account()
    {
        var token = await TokenAsync();
        await UseDbAsync(db => db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.IsAdmin, false)));

        var response = await SignUpAsync(_factory.CreateClient(), token);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.ReadErrorAsync()).Code.ShouldBe("invite_not_open");
        (await UseDbAsync(db => db.Users.CountAsync())).ShouldBe(1);
    }

    // ---- accepting with an account -------------------------------------------------------------------------------------

    [Fact]
    public async Task The_account_the_invite_is_for_accepts_it_and_is_in_the_workspace()
    {
        var (personId, _, friend) = await PersonAsync("friend@example.com");
        var token = await TokenAsync("FRIEND@example.com", "editor");

        var response = await friend.AcceptInviteAsync(token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<InviteJoined>())!.WorkspaceId.ShouldBe(_workspaceId);
        (await UseDbAsync(db => db.WorkspaceMembers.SingleAsync(m => m.WorkspaceId == _workspaceId && m.UserId == personId))).Role.ShouldBe(WorkspaceRole.Editor);
        (await AuditTypesAsync()).ShouldContain(AuditEventTypes.InviteAccepted);
        (await friend.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = "Mine to make" })).StatusCode.ShouldBe(HttpStatusCode.Created);

        var again = await friend.AcceptInviteAsync(token);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.ReadErrorAsync()).Code.ShouldBe("invite_not_open");
    }

    [Fact]
    public async Task Another_account_cannot_accept_it()
    {
        var (otherId, _, other) = await PersonAsync("other@example.com");
        await PersonAsync("friend@example.com");
        var token = await TokenAsync("friend@example.com");

        var response = await other.AcceptInviteAsync(token);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await response.ReadErrorAsync()).Code.ShouldBe("invite_other_account");
        (await UseDbAsync(db => db.WorkspaceMembers.AnyAsync(m => m.WorkspaceId == _workspaceId && m.UserId == otherId))).ShouldBeFalse();
        (await UseDbAsync(db => db.WorkspaceInvites.SingleAsync())).AcceptedAt.ShouldBeNull();
    }

    [Fact]
    public async Task Accepting_needs_signing_in()
    {
        var token = await TokenAsync();
        var anonymous = _factory.CreateClient();

        (await anonymous.AcceptInviteAsync(token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(WorkspaceRole.Viewer, "editor", WorkspaceRole.Editor)]
    [InlineData(WorkspaceRole.Editor, "viewer", WorkspaceRole.Editor)]
    public async Task A_member_already_keeps_the_higher_role_and_the_invite_is_used(WorkspaceRole had, string invited, WorkspaceRole expected)
    {
        var (personId, _, friend) = await PersonAsync("friend@example.com");
        var token = await TokenAsync("friend@example.com", invited);
        await UseDbAsync(async db =>
        {
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = personId, Role = had, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });

        (await friend.AcceptInviteAsync(token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await UseDbAsync(db => db.WorkspaceMembers.SingleAsync(m => m.WorkspaceId == _workspaceId && m.UserId == personId))).Role.ShouldBe(expected);
        (await UseDbAsync(db => db.WorkspaceInvites.SingleAsync())).AcceptedById.ShouldBe(personId);
    }

    /// <summary>
    /// An invite rests on what its maker may do, as a share does (run 2.9c). Otherwise a former owner who was removed could come
    /// back through a link they made for another address of theirs.
    /// </summary>
    [Theory]
    [InlineData(null, "viewer", false)]
    [InlineData(null, "editor", false)]
    [InlineData(WorkspaceRole.Viewer, "editor", false)]
    [InlineData(WorkspaceRole.Viewer, "viewer", true)]
    [InlineData(WorkspaceRole.Editor, "editor", true)]
    public async Task An_invite_stands_while_its_maker_has_the_role_it_gives(WorkspaceRole? maker, string invited, bool stands)
    {
        var (friendId, _, friend) = await PersonAsync("friend@example.com");
        var token = await TokenAsync("friend@example.com", invited);
        var newcomer = await TokenAsync("new@example.com", invited);
        await UseDbAsync(async db =>
        {
            var members = db.WorkspaceMembers.Where(m => m.WorkspaceId == _workspaceId);
            return maker is { } role ? await members.ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, role)) : await members.ExecuteDeleteAsync();
        });

        var read = await _factory.CreateClient().OpenInviteAsync(token);
        var accepted = await friend.AcceptInviteAsync(token);
        var signedUp = await SignUpAsync(_factory.CreateClient(), newcomer);

        // As one that never was, not as one that is used up.
        var expected = stands ? HttpStatusCode.OK : HttpStatusCode.NotFound;
        (read.StatusCode, accepted.StatusCode, signedUp.StatusCode).ShouldBe((expected, expected, expected));
        (await UseDbAsync(db => db.WorkspaceMembers.AnyAsync(m => m.WorkspaceId == _workspaceId && m.UserId == friendId))).ShouldBe(stands);
    }

    [Fact]
    public async Task A_revoked_link_is_not_found_when_accepted()
    {
        var (_, _, friend) = await PersonAsync("friend@example.com");
        var token = await TokenAsync("friend@example.com");
        await UseDbAsync(db => db.WorkspaceInvites.ExecuteUpdateAsync(set => set.SetProperty(i => i.RevokedAt, DateTimeOffset.UtcNow)));

        var response = await friend.AcceptInviteAsync(token);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.ReadErrorAsync()).Code.ShouldBe("invite_not_found");
    }
}
