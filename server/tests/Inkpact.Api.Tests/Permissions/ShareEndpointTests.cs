using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Permissions;

/// <summary>
/// Sharing a page with one person (run 2.2): who may share, list and take a share away, what each answer says, the audit
/// rows, and that a change reaches the pages the person has open.
/// </summary>
public class ShareEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private InkpactFactory _factory = null!;
    private SyncUser _jos = null!;
    private Guid _workspaceId;
    private Guid _notebook;
    private Guid _child;
    private readonly List<IAsyncDisposable> _sockets = [];

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        _jos = await SyncUser.SetUpAdministratorAsync(_factory);
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        _notebook = await PageAsync(null, "Household", folder: true);
        _child = await PageAsync(_notebook, "Groceries");
    }

    public async Task DisposeAsync()
    {
        foreach (var socket in _sockets)
        {
            await socket.DisposeAsync();
        }

        await _factory.DisposeAsync();
    }

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private async Task<Guid> PageAsync(Guid? parentId, string title, bool folder = false)
    {
        var response = await _jos.Http.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title, parentId, kind = folder ? "folder" : "page" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
    }

    private sealed record Person(Guid Id, string Email, SyncUser User);

    /// <summary>Someone with an account, with this role in Jos's workspace, or none.</summary>
    private async Task<Person> PersonAsync(string name, WorkspaceRole? role = null)
    {
        var email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com";
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        var id = await UseDbAsync(async db =>
        {
            var user = new User { Email = email, DisplayName = name, PasswordHash = hasher.Hash(AuthTestExtensions.Password), CreatedAt = DateTimeOffset.UtcNow };
            db.Users.Add(user);
            if (role is { } given)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = given, CreatedAt = DateTimeOffset.UtcNow });
            }

            await db.SaveChangesAsync();
            return user.Id;
        });
        return new Person(id, email, await SyncUser.LogInAsync(_factory, email));
    }

    private static Task<HttpResponseMessage> ShareAsync(SyncUser by, Guid pageId, string? email, string? role) =>
        by.Http.PostJsonAsync($"/api/pages/{pageId}/shares", new { email, role });

    private static async Task<ShareSummary> SharedAsync(SyncUser by, Guid pageId, string email, string role, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var response = await ShareAsync(by, pageId, email, role);
        response.StatusCode.ShouldBe(expected);
        return (await response.Content.ReadFromJsonAsync<ShareSummary>())!;
    }

    private static async Task ExpectAsync(Task<HttpResponseMessage> request, HttpStatusCode status, string code)
    {
        var response = await request;
        response.StatusCode.ShouldBe(status);
        (await response.ReadErrorAsync()).Code.ShouldBe(code);
    }

    private Task<List<(string Type, Guid? UserId, string? Email, Guid? WorkspaceId, Guid? PageId)>> AuditAsync() =>
        UseDbAsync(async db => (await db.AuditEvents.Where(e => e.Type.StartsWith("share_")).OrderBy(e => e.Id)
                .Select(e => new { e.Type, e.UserId, e.Email, e.WorkspaceId, e.PageId }).ToListAsync())
            .Select(e => (e.Type, e.UserId, e.Email, e.WorkspaceId, e.PageId)).ToList());

    private async Task<SyncTestClient> ConnectAsync(SyncUser user)
    {
        var client = await user.ConnectAsync();
        _sockets.Add(client);
        return client;
    }

    // ---- sharing -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_owner_shares_a_page_with_an_account_which_then_has_the_role_on_its_subtree()
    {
        var anna = await PersonAsync("Anna");

        var share = await SharedAsync(_jos, _notebook, $"  {anna.Email.ToUpperInvariant()} ", "editor");

        (share.UserId, share.DisplayName, share.Email, share.Role, share.SharedBy, share.Inherited, share.Counts, share.PageId)
            .ShouldBe((anna.Id, "Anna", anna.Email, "editor", "Jos", false, true, _notebook));
        (await anna.User.Http.GetFromJsonAsync<PageDetail>($"/api/pages/{_child}"))!.Role.ShouldBe("editor");
        (await AuditAsync()).ShouldBe([(AuditEventTypes.ShareCreated, _jos.UserId, anna.Email, _workspaceId, _notebook)]);
    }

    [Fact]
    public async Task Sharing_with_the_same_person_again_changes_the_role_and_the_same_role_writes_nothing()
    {
        var anna = await PersonAsync("Anna");
        var first = await SharedAsync(_jos, _notebook, anna.Email, "viewer");

        var again = await SharedAsync(_jos, _notebook, anna.Email, "viewer", HttpStatusCode.OK);
        var changed = await SharedAsync(_jos, _notebook, anna.Email, "editor", HttpStatusCode.OK);

        again.Id.ShouldBe(first.Id);
        changed.Id.ShouldBe(first.Id);
        changed.Role.ShouldBe("editor");
        (await UseDbAsync(db => db.PageShares.CountAsync())).ShouldBe(1);
        (await AuditAsync()).Select(a => a.Type).ShouldBe([AuditEventTypes.ShareCreated, AuditEventTypes.ShareChanged]);
    }

    [Fact]
    public async Task An_editor_shares_and_the_share_then_rests_on_them()
    {
        var editor = await PersonAsync("Editor", WorkspaceRole.Editor);
        var anna = await PersonAsync("Anna");
        var share = await SharedAsync(_jos, _notebook, anna.Email, "viewer");

        await SharedAsync(editor.User, _notebook, anna.Email, "editor", HttpStatusCode.OK);

        (await UseDbAsync(db => db.PageShares.Select(s => s.CreatedById).SingleAsync())).ShouldBe(editor.Id);
        (await _jos.Http.PatchJsonAsync($"/api/workspaces/{_workspaceId}/members/{editor.Id}", new { role = "viewer" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var listed = (await _jos.Http.GetFromJsonAsync<List<ShareSummary>>($"/api/pages/{_notebook}/shares"))!;
        listed.ShouldHaveSingleItem().Id.ShouldBe(share.Id);
        listed[0].Counts.ShouldBeFalse();
        (await anna.User.Http.GetAsync($"/api/pages/{_notebook}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Sharing_again_with_the_same_role_makes_a_share_that_stopped_counting_count_again()
    {
        var editor = await PersonAsync("Editor", WorkspaceRole.Editor);
        var anna = await PersonAsync("Anna");
        var share = await SharedAsync(editor.User, _notebook, anna.Email, "editor");
        (await _jos.Http.PatchJsonAsync($"/api/workspaces/{_workspaceId}/members/{editor.Id}", new { role = "viewer" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await anna.User.Http.GetAsync($"/api/pages/{_notebook}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var again = await SharedAsync(_jos, _notebook, anna.Email, "editor", HttpStatusCode.OK);

        (again.Id, again.Counts, again.SharedBy).ShouldBe((share.Id, true, "Jos"));
        (await anna.User.Http.GetFromJsonAsync<PageDetail>($"/api/pages/{_notebook}"))!.Role.ShouldBe("editor");
        (await AuditAsync()).Select(a => a.Type).ShouldBe([AuditEventTypes.ShareCreated, AuditEventTypes.ShareChanged]);
    }

    [Fact]
    public async Task A_viewer_member_may_be_given_editor_on_one_notebook()
    {
        var viewer = await PersonAsync("Viewer", WorkspaceRole.Viewer);

        await SharedAsync(_jos, _notebook, viewer.Email, "editor");

        (await viewer.User.Http.GetFromJsonAsync<PageDetail>($"/api/pages/{_child}"))!.Role.ShouldBe("editor");
    }

    [Fact]
    public async Task An_address_without_an_account_yourself_and_a_bad_role_or_address_are_refused_and_nothing_is_stored()
    {
        await ExpectAsync(ShareAsync(_jos, _notebook, "nobody@example.com", "viewer"), HttpStatusCode.NotFound, "share_no_account");
        await ExpectAsync(ShareAsync(_jos, _notebook, AuthTestExtensions.Email, "viewer"), HttpStatusCode.BadRequest, "share_self");
        var anna = await PersonAsync("Anna");
        await ExpectAsync(ShareAsync(_jos, _notebook, anna.Email, "owner"), HttpStatusCode.BadRequest, "share_role_invalid");
        await ExpectAsync(ShareAsync(_jos, _notebook, anna.Email, null), HttpStatusCode.BadRequest, "share_role_invalid");
        await ExpectAsync(ShareAsync(_jos, _notebook, "not an address", "viewer"), HttpStatusCode.BadRequest, "email_invalid");

        (await UseDbAsync(db => db.PageShares.CountAsync())).ShouldBe(0);
        (await AuditAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_page_can_be_shared_with_so_many_people()
    {
        var anna = await PersonAsync("Anna");
        await UseDbAsync(async db =>
        {
            for (var i = 0; i < ShareEndpoints.MaxPerPage; i++)
            {
                var user = new User { Email = $"filler-{i}@example.com", DisplayName = "Filler", CreatedAt = DateTimeOffset.UtcNow };
                db.Users.Add(user);
                db.PageShares.Add(new PageShare { PageId = _notebook, UserId = user.Id, Role = WorkspaceRole.Viewer, CreatedById = _jos.UserId, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            }

            return await db.SaveChangesAsync();
        });

        await ExpectAsync(ShareAsync(_jos, _notebook, anna.Email, "viewer"), HttpStatusCode.Conflict, "too_many_shares");
        // Another page is not full.
        await SharedAsync(_jos, _child, anna.Email, "viewer");
    }

    [Fact]
    public async Task Only_workspace_editors_and_owners_share_a_viewer_or_someone_with_a_share_gets_403_and_a_stranger_404()
    {
        var viewer = await PersonAsync("Viewer", WorkspaceRole.Viewer);
        var guest = await PersonAsync("Guest");
        var stranger = await PersonAsync("Stranger");
        var anna = await PersonAsync("Anna");
        await SharedAsync(_jos, _notebook, guest.Email, "editor");

        foreach (var who in new[] { viewer, guest })
        {
            await ExpectAsync(ShareAsync(who.User, _child, anna.Email, "viewer"), HttpStatusCode.Forbidden, "forbidden");
            (await who.User.Http.GetAsync($"/api/pages/{_child}/shares")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        (await ShareAsync(stranger.User, _child, anna.Email, "viewer")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.User.Http.GetAsync($"/api/pages/{_child}/shares")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _factory.CreateClient().GetAsync($"/api/pages/{_child}/shares")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---- listing -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_list_has_the_pages_own_shares_first_then_those_above_it()
    {
        var anna = await PersonAsync("Anna");
        var bob = await PersonAsync("Bob");
        var zoe = await PersonAsync("Zoe");
        await SharedAsync(_jos, _notebook, zoe.Email, "viewer");
        await SharedAsync(_jos, _notebook, anna.Email, "editor");
        await SharedAsync(_jos, _child, bob.Email, "viewer");

        var listed = (await _jos.Http.GetFromJsonAsync<List<ShareSummary>>($"/api/pages/{_child}/shares"))!;

        listed.Select(s => (s.DisplayName, s.Inherited, s.PageId)).ShouldBe([("Bob", false, _child), ("Anna", true, _notebook), ("Zoe", true, _notebook)]);
        (await _jos.Http.GetFromJsonAsync<List<ShareSummary>>($"/api/pages/{_notebook}/shares"))!.Select(s => s.DisplayName).ShouldBe(["Anna", "Zoe"]);
    }

    // ---- taking a share away -------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_editor_takes_a_share_away_and_the_person_loses_the_page()
    {
        var editor = await PersonAsync("Editor", WorkspaceRole.Editor);
        var anna = await PersonAsync("Anna");
        var share = await SharedAsync(_jos, _notebook, anna.Email, "viewer");

        (await editor.User.Http.DeleteJsonAsync($"/api/pages/{_notebook}/shares/{share.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await anna.User.Http.GetAsync($"/api/pages/{_child}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await AuditAsync()).Last().ShouldBe((AuditEventTypes.ShareRevoked, editor.Id, anna.Email, _workspaceId, _notebook));
    }

    [Fact]
    public async Task The_person_a_page_is_shared_with_may_remove_their_own_share()
    {
        var anna = await PersonAsync("Anna");
        var share = await SharedAsync(_jos, _notebook, anna.Email, "viewer");

        (await anna.User.Http.DeleteJsonAsync($"/api/pages/{_notebook}/shares/{share.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await UseDbAsync(db => db.PageShares.CountAsync())).ShouldBe(0);
        (await AuditAsync()).Last().ShouldBe((AuditEventTypes.ShareLeft, anna.Id, (string?)null, _workspaceId, _notebook));
    }

    [Fact]
    public async Task The_person_may_remove_their_own_share_after_it_stopped_counting()
    {
        var editor = await PersonAsync("Editor", WorkspaceRole.Editor);
        var anna = await PersonAsync("Anna");
        var share = await SharedAsync(editor.User, _notebook, anna.Email, "editor");
        (await _jos.Http.PatchJsonAsync($"/api/workspaces/{_workspaceId}/members/{editor.Id}", new { role = "viewer" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await anna.User.Http.DeleteJsonAsync($"/api/pages/{_notebook}/shares/{share.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await UseDbAsync(db => db.PageShares.CountAsync())).ShouldBe(0);
        (await AuditAsync()).Last().Type.ShouldBe(AuditEventTypes.ShareLeft);
    }

    [Fact]
    public async Task Someone_who_may_not_take_a_share_away_learns_nothing_about_it()
    {
        var anna = await PersonAsync("Anna");
        var bob = await PersonAsync("Bob");
        var viewer = await PersonAsync("Viewer", WorkspaceRole.Viewer);
        var stranger = await PersonAsync("Stranger");
        var share = await SharedAsync(_jos, _notebook, anna.Email, "viewer");
        await SharedAsync(_jos, _notebook, bob.Email, "editor");

        await ExpectAsync(stranger.User.Http.DeleteJsonAsync($"/api/pages/{_notebook}/shares/{share.Id}"), HttpStatusCode.NotFound, "share_not_found");
        await ExpectAsync(bob.User.Http.DeleteJsonAsync($"/api/pages/{_notebook}/shares/{share.Id}"), HttpStatusCode.NotFound, "share_not_found");
        await ExpectAsync(viewer.User.Http.DeleteJsonAsync($"/api/pages/{_notebook}/shares/{share.Id}"), HttpStatusCode.NotFound, "share_not_found");

        (await UseDbAsync(db => db.PageShares.CountAsync())).ShouldBe(2);
    }

    [Fact]
    public async Task A_share_on_a_page_above_is_removed_on_its_own_page_only()
    {
        var anna = await PersonAsync("Anna");
        var share = await SharedAsync(_jos, _notebook, anna.Email, "viewer");

        await ExpectAsync(_jos.Http.DeleteJsonAsync($"/api/pages/{_child}/shares/{share.Id}"), HttpStatusCode.NotFound, "share_not_found");
        await ExpectAsync(_jos.Http.DeleteJsonAsync($"/api/pages/{_notebook}/shares/not-an-id"), HttpStatusCode.NotFound, "share_not_found");
        await ExpectAsync(_jos.Http.DeleteJsonAsync($"/api/pages/{_notebook}/shares/{Guid.NewGuid()}"), HttpStatusCode.NotFound, "share_not_found");

        (await UseDbAsync(db => db.PageShares.CountAsync())).ShouldBe(1);
    }

    // ---- open pages ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Taking_a_share_away_ends_the_persons_open_pages_below_it_at_once()
    {
        var anna = await PersonAsync("Anna");
        var share = await SharedAsync(_jos, _notebook, anna.Email, "editor");
        var client = await ConnectAsync(anna.User);
        await client.JoinAsync(_child);

        (await _jos.Http.DeleteJsonAsync($"/api/pages/{_notebook}/shares/{share.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var end = await client.ReceiveAsync();
        (end.Code, end.PageId).ShouldBe((SyncErrors.PageNotFound, _child));
    }

    [Fact]
    public async Task Giving_a_viewer_member_editor_on_a_notebook_lets_their_open_page_store_at_once()
    {
        var viewer = await PersonAsync("Viewer", WorkspaceRole.Viewer);
        var client = await ConnectAsync(viewer.User);
        await client.JoinAsync(_child);

        await SharedAsync(_jos, _notebook, viewer.Email, "editor");

        (await client.ReceiveAsync()).Code.ShouldBe(SyncErrors.AccessChanged);
    }

    [Fact]
    public async Task A_restore_to_the_top_level_ends_what_a_share_above_the_old_place_gave()
    {
        var anna = await PersonAsync("Anna");
        await SharedAsync(_jos, _notebook, anna.Email, "editor");
        var client = await ConnectAsync(anna.User);
        await client.JoinAsync(_child);
        (await _jos.Http.PostJsonAsync($"/api/pages/{_child}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _jos.Http.PostJsonAsync($"/api/pages/{_notebook}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Its notebook is in the trash, so it goes to the top level, which the share does not reach.
        var restored = await _jos.Http.PostJsonAsync($"/api/pages/{_child}/restore");
        restored.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await UseDbAsync(db => db.Pages.Where(p => p.Id == _child).Select(p => p.ParentId).SingleAsync())).ShouldBeNull();

        var end = await client.ReceiveAsync();
        (end.Code, end.PageId).ShouldBe((SyncErrors.PageNotFound, _child));
    }

    [Fact]
    public async Task A_former_member_who_comes_back_through_an_invite_makes_their_shares_count_at_once()
    {
        var editor = await PersonAsync("Editor", WorkspaceRole.Editor);
        var viewer = await PersonAsync("Viewer", WorkspaceRole.Viewer);
        await SharedAsync(editor.User, _notebook, viewer.Email, "editor");
        (await _jos.Http.DeleteJsonAsync($"/api/workspaces/{_workspaceId}/members/{editor.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        // Removing a member takes away the shares given to them, not those they gave: this one stops counting.
        (await viewer.User.Http.GetFromJsonAsync<PageDetail>($"/api/pages/{_child}"))!.Role.ShouldBe("viewer");
        var client = await ConnectAsync(viewer.User);
        await client.JoinAsync(_child);

        var invite = await _jos.Http.PostJsonAsync($"/api/workspaces/{_workspaceId}/invites", new { email = editor.Email, role = "editor" });
        invite.StatusCode.ShouldBe(HttpStatusCode.OK);
        var url = (await invite.Content.ReadFromJsonAsync<InviteCreated>())!.Link;
        (await editor.User.Http.AcceptInviteAsync(InviteLinks.TokenOf(url))).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await client.ReceiveAsync()).Code.ShouldBe(SyncErrors.AccessChanged);
    }
}
