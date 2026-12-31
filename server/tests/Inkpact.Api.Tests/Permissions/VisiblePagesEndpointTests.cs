using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Favorites;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Search;
using Inkpact.Api.Tags;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Permissions;

/// <summary>
/// Who sees what of a workspace (run 2.3): a member sees all of it, someone who has only shares in it sees the pages those
/// shares reach, in the tree, the trash, search, tags, favorites and recent, and a stranger sees nothing. The shares are put
/// in the database directly; their endpoints have tests of their own.
/// <code>
/// Home base
///   Kitchen        a folder, shared with the guest
///     Pantry                                    (tag Home)
///   Plans                                       (tag Secret)
/// Private          (top level)                  (tag Secret)
/// </code>
/// </summary>
public class VisiblePagesEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private InkpactFactory _factory = null!;
    private HttpClient _admin = null!;
    private Guid _adminId;
    private Guid _workspaceId;
    private Guid _homeBase;
    private Guid _kitchen;
    private Guid _pantry;
    private Guid _plans;
    private Guid _private;

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        _admin = await _factory.SignedInClientAsync();
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        _adminId = await UseDbAsync(db => db.Users.Select(u => u.Id).SingleAsync());
        _homeBase = await PageAsync(null, "Home base", folder: true);
        _kitchen = await PageAsync(_homeBase, "Kitchen", folder: true);
        _pantry = await PageAsync(_kitchen, "Pantry");
        _plans = await PageAsync(_homeBase, "Plans");
        _private = await PageAsync(null, "Private notes");
        await TagAsync(_pantry, "Home");
        await TagAsync(_plans, "Secret");
        await TagAsync(_private, "Secret");
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private async Task<Guid> PageAsync(Guid? parentId, string title, Guid? workspaceId = null, HttpClient? client = null, bool folder = false)
    {
        var response = await (client ?? _admin).PostJsonAsync($"/api/workspaces/{workspaceId ?? _workspaceId}/pages", new { title, parentId, kind = folder ? "folder" : "page" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
    }

    private async Task TagAsync(Guid pageId, string name) =>
        (await _admin.PostJsonAsync($"/api/pages/{pageId}/tags", new { add = new[] { name } })).StatusCode.ShouldBe(HttpStatusCode.OK);

    /// <summary>A person who is not a member, signed in on a client of their own, with no share yet.</summary>
    private async Task<(HttpClient Client, Guid Id)> PersonAsync(WorkspaceRole? member = null)
    {
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        var email = $"guest-{Guid.NewGuid():N}@example.com";
        var id = await UseDbAsync(async db =>
        {
            var user = new User { Email = email, DisplayName = "Guest", PasswordHash = hasher.Hash(AuthTestExtensions.Password), CreatedAt = DateTimeOffset.UtcNow };
            db.Users.Add(user);
            if (member is { } role)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = role, CreatedAt = DateTimeOffset.UtcNow });
            }

            await db.SaveChangesAsync();
            return user.Id;
        });
        var client = _factory.CreateClient();
        (await client.LoginAsync(email, AuthTestExtensions.Password)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return (client, id);
    }

    private Task<Guid> ShareAsync(Guid pageId, Guid userId, WorkspaceRole role, Guid? by = null, DateTimeOffset? at = null) => UseDbAsync(async db =>
    {
        var share = new PageShare
        {
            PageId = pageId,
            UserId = userId,
            Role = role,
            CreatedById = by ?? _adminId,
            CreatedAt = at ?? DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        db.PageShares.Add(share);
        await db.SaveChangesAsync();
        return share.Id;
    });

    /// <summary>A guest with a share on the kitchen.</summary>
    private async Task<(HttpClient Client, Guid Id)> GuestAsync(WorkspaceRole role = WorkspaceRole.Viewer)
    {
        var guest = await PersonAsync();
        await ShareAsync(_kitchen, guest.Id, role);
        return guest;
    }

    private async Task<T> GetAsync<T>(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, path);
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private string Ws(string path = "") => $"/api/workspaces/{_workspaceId}{path}";

    private static readonly string[] ListPaths = ["/pages", "/trash", "/tags", "/favorites", "/recent", "/search?q=pantry"];

    // ---- the tree --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_guest_sees_the_shared_page_and_what_is_below_it_as_a_top_level_tree()
    {
        var (guest, _) = await GuestAsync();

        var tree = await GetAsync<TreeDto>(guest, Ws("/pages"));

        tree.Pages.Select(p => (p.Id, p.ParentId)).ShouldBe([(_kitchen, (Guid?)null), (_pantry, _kitchen)]);
        tree.Shares.ShouldBe([new TreeShareDto(_kitchen, "viewer")]);
    }

    [Fact]
    public async Task A_member_sees_the_whole_tree_and_an_editor_gets_no_shares()
    {
        var editor = await PersonAsync(WorkspaceRole.Editor);
        await ShareAsync(_kitchen, editor.Id, WorkspaceRole.Viewer); // gives an editor nothing, and is not reported

        var seenByOwner = await GetAsync<TreeDto>(_admin, Ws("/pages"));
        var seenByEditor = await GetAsync<TreeDto>(editor.Client, Ws("/pages"));

        seenByOwner.Pages.Count.ShouldBe(5);
        seenByOwner.Shares.ShouldBeEmpty();
        seenByEditor.Pages.Select(p => p.Id).ShouldBe(seenByOwner.Pages.Select(p => p.Id));
        seenByEditor.Shares.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_viewer_member_with_an_editor_share_gets_the_share()
    {
        var viewer = await PersonAsync(WorkspaceRole.Viewer);
        await ShareAsync(_kitchen, viewer.Id, WorkspaceRole.Editor);

        var tree = await GetAsync<TreeDto>(viewer.Client, Ws("/pages"));

        tree.Pages.Count.ShouldBe(5);
        tree.Shares.ShouldBe([new TreeShareDto(_kitchen, "editor")]);
    }

    [Fact]
    public async Task Shares_in_two_notebooks_show_both_and_the_page_between_them_is_not_shown()
    {
        var (guest, id) = await GuestAsync(WorkspaceRole.Editor);
        await ShareAsync(_private, id, WorkspaceRole.Viewer);

        var tree = await GetAsync<TreeDto>(guest, Ws("/pages"));

        tree.Pages.Select(p => p.Id).ShouldBe([_kitchen, _pantry, _private], ignoreOrder: true);
        tree.Shares.OrderBy(s => s.Role).Select(s => (s.PageId, s.Role)).ShouldBe([(_kitchen, "editor"), (_private, "viewer")], ignoreOrder: true);
    }

    [Fact]
    public async Task A_share_whose_creator_no_longer_has_the_role_shows_nothing()
    {
        var sharer = await PersonAsync(WorkspaceRole.Editor);
        var guest = await PersonAsync();
        await ShareAsync(_kitchen, guest.Id, WorkspaceRole.Editor, by: sharer.Id);
        (await GetAsync<TreeDto>(guest.Client, Ws("/pages"))).Pages.Count.ShouldBe(2);

        await UseDbAsync(db => db.WorkspaceMembers.Where(m => m.UserId == sharer.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Viewer)));

        foreach (var path in ListPaths)
        {
            (await guest.Client.GetAsync(Ws(path))).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }
    }

    [Fact]
    public async Task A_stranger_gets_a_404_from_every_list()
    {
        var stranger = await PersonAsync();

        foreach (var path in ListPaths)
        {
            (await stranger.Client.GetAsync(Ws(path))).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }

        (await stranger.Client.GetAsync($"/api/workspaces/{Guid.NewGuid()}/pages")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_share_on_a_page_that_moves_out_of_reach_follows_the_page()
    {
        var (guest, _) = await GuestAsync();
        var elsewhere = await PageAsync(_homeBase, "Elsewhere", folder: true);
        (await _admin.PostJsonAsync($"/api/pages/{_pantry}/move", new { parentId = elsewhere })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var tree = await GetAsync<TreeDto>(guest, Ws("/pages"));

        tree.Pages.Select(p => p.Id).ShouldBe([_kitchen]);
    }

    // ---- the trash -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_trash_of_a_guest_has_the_trashed_pages_below_the_share_and_not_the_others()
    {
        var (guest, _) = await GuestAsync();
        (await _admin.PostJsonAsync($"/api/pages/{_pantry}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _admin.PostJsonAsync($"/api/pages/{_private}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var seenByGuest = await GetAsync<PageDto[]>(guest, Ws("/trash"));
        var seenByOwner = await GetAsync<PageDto[]>(_admin, Ws("/trash"));

        seenByGuest.Select(p => (p.Id, p.ParentId)).ShouldBe([(_pantry, (Guid?)_kitchen)]);
        seenByOwner.Select(p => p.Id).ShouldBe([_private, _pantry], ignoreOrder: true);
    }

    [Fact]
    public async Task A_shared_page_in_the_trash_shows_there_with_no_parent_and_what_is_below_it_does_not()
    {
        var (guest, _) = await GuestAsync();
        (await _admin.PostJsonAsync($"/api/pages/{_kitchen}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await GetAsync<TreeDto>(guest, Ws("/pages"))).Pages.ShouldBeEmpty();
        (await GetAsync<PageDto[]>(guest, Ws("/trash"))).Select(p => (p.Id, p.ParentId)).ShouldBe([(_kitchen, (Guid?)null)]);
    }

    // ---- search ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Search_finds_what_the_guest_may_see_and_nothing_else()
    {
        var (guest, _) = await GuestAsync();

        (await GetAsync<SearchResponse>(guest, Ws("/search?q=pantry"))).Results.Select(r => r.Id).ShouldBe([_pantry]);
        (await GetAsync<SearchResponse>(guest, Ws("/search?q=private"))).Results.ShouldBeEmpty();
        (await GetAsync<SearchResponse>(guest, Ws("/search?q=plans"))).Results.ShouldBeEmpty();
        (await GetAsync<SearchResponse>(_admin, Ws("/search?q=private"))).Results.Select(r => r.Id).ShouldBe([_private]);
    }

    [Fact]
    public async Task Search_does_not_find_a_page_in_the_trash_for_a_guest()
    {
        var (guest, _) = await GuestAsync();
        (await _admin.PostJsonAsync($"/api/pages/{_pantry}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await GetAsync<SearchResponse>(guest, Ws("/search?q=pantry"))).Results.ShouldBeEmpty();
    }

    // ---- tags ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_tags_of_a_guest_are_those_of_the_pages_they_see_with_the_count_of_those_pages()
    {
        var (guest, _) = await GuestAsync();

        var tags = await GetAsync<WorkspaceTagDto[]>(guest, Ws("/tags"));
        var ownerTags = await GetAsync<WorkspaceTagDto[]>(_admin, Ws("/tags"));

        tags.Select(t => (t.Name, t.PageCount)).ShouldBe([("Home", 1)]);
        ownerTags.Select(t => (t.Name, t.PageCount)).ShouldBe([("Home", 1), ("Secret", 2)]);
    }

    [Fact]
    public async Task A_count_leaves_out_pages_the_guest_may_not_see()
    {
        var (guest, id) = await GuestAsync();
        await TagAsync(_plans, "Home"); // beside the share: not theirs

        (await GetAsync<WorkspaceTagDto[]>(guest, Ws("/tags"))).Single().PageCount.ShouldBe(1);
        (await GetAsync<WorkspaceTagDto[]>(_admin, Ws("/tags"))).Single(t => t.Name == "Home").PageCount.ShouldBe(2);
        id.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task The_pages_of_a_tag_are_those_the_guest_sees_and_a_tag_none_of_them_has_is_not_found()
    {
        var (guest, id) = await GuestAsync();
        var shared = await PageAsync(_homeBase, "Menu"); // shared by itself: the guest does not see what it is in
        await ShareAsync(shared, id, WorkspaceRole.Viewer);
        await TagAsync(shared, "Home");
        var tags = await GetAsync<WorkspaceTagDto[]>(_admin, Ws("/tags"));
        var home = tags.Single(t => t.Name == "Home").Id;
        var secret = tags.Single(t => t.Name == "Secret").Id;

        var pages = await GetAsync<TagPagesDto>(guest, Ws($"/tags/{home}/pages"));

        pages.Items.Select(i => (i.Title, i.ParentTitle)).ShouldBe([("Menu", null), ("Pantry", "Kitchen")]);
        (await guest.GetAsync(Ws($"/tags/{secret}/pages"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetAsync<TagPagesDto>(_admin, Ws($"/tags/{secret}/pages"))).Items.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_guest_cannot_rename_a_tag()
    {
        var (guest, _) = await GuestAsync(WorkspaceRole.Editor);
        var home = (await GetAsync<WorkspaceTagDto[]>(guest, Ws("/tags"))).Single().Id;

        (await guest.PatchJsonAsync(Ws($"/tags/{home}"), new { name = "Kitchen things" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- favorites and recent --------------------------------------------------------------------------------------

    [Fact]
    public async Task Favorites_and_recent_of_a_guest_drop_a_page_when_its_share_goes_and_return_when_it_does()
    {
        var (guest, id) = await GuestAsync();
        var plansShare = await ShareAsync(_plans, id, WorkspaceRole.Viewer);
        foreach (var page in new[] { _pantry, _plans })
        {
            (await guest.PutJsonAsync($"/api/pages/{page}/favorite")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            (await guest.PostJsonAsync($"/api/pages/{page}/visit")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await GetAsync<Guid[]>(guest, Ws("/favorites"))).ShouldBe([_pantry, _plans]);
        (await GetAsync<RecentPageDto[]>(guest, Ws("/recent"))).Select(r => r.PageId).ShouldBe([_plans, _pantry]);

        (await guest.DeleteJsonAsync($"/api/pages/{_plans}/shares/{plansShare}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await GetAsync<Guid[]>(guest, Ws("/favorites"))).ShouldBe([_pantry]);
        (await GetAsync<RecentPageDto[]>(guest, Ws("/recent"))).Select(r => r.PageId).ShouldBe([_pantry]);

        await ShareAsync(_plans, id, WorkspaceRole.Viewer);

        (await GetAsync<Guid[]>(guest, Ws("/favorites"))).ShouldBe([_pantry, _plans]);
    }

    [Fact]
    public async Task A_guest_cannot_star_or_open_a_page_they_have_no_role_on()
    {
        var (guest, _) = await GuestAsync();

        (await guest.PutJsonAsync($"/api/pages/{_private}/favorite")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await guest.PostJsonAsync($"/api/pages/{_private}/visit")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- what stays closed -----------------------------------------------------------------------------------------

    [Fact]
    public async Task The_workspace_itself_its_members_and_its_export_stay_closed_to_a_guest()
    {
        var (guest, _) = await GuestAsync(WorkspaceRole.Editor);

        foreach (var path in new[] { "", "/members", "/export", "/export/check", "/imports/open" })
        {
            (await guest.GetAsync(Ws(path))).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }
    }

    [Fact]
    public async Task A_guest_cannot_make_a_top_level_page()
    {
        var (guest, _) = await GuestAsync(WorkspaceRole.Editor);

        // No role at the top level of the workspace at all: as for a workspace that is not there.
        (await guest.PostJsonAsync(Ws("/pages"), new { title = "Mine" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- the list of workspaces ------------------------------------------------------------------------------------

    [Fact]
    public async Task A_workspace_with_only_shares_is_listed_without_a_role_and_goes_with_the_last_share()
    {
        var (guest, id) = await GuestAsync();
        var second = await ShareAsync(_plans, id, WorkspaceRole.Viewer);

        var listed = await GetAsync<WorkspaceSummary[]>(guest, "/api/workspaces");
        listed.ShouldHaveSingleItem().ShouldBe(listed[0] with { Id = _workspaceId, Name = "Private", Role = null, Shared = true });

        var owner = await GetAsync<WorkspaceSummary[]>(_admin, "/api/workspaces");
        owner.ShouldHaveSingleItem().Role.ShouldBe("owner");
        owner[0].Shared.ShouldBeFalse();

        await UseDbAsync(db => db.PageShares.Where(s => s.UserId == id).ExecuteDeleteAsync());
        (await GetAsync<WorkspaceSummary[]>(guest, "/api/workspaces")).ShouldBeEmpty();
        second.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task A_member_is_listed_once_with_their_role_even_with_a_share()
    {
        var viewer = await PersonAsync(WorkspaceRole.Viewer);
        await ShareAsync(_kitchen, viewer.Id, WorkspaceRole.Editor);

        var listed = await GetAsync<WorkspaceSummary[]>(viewer.Client, "/api/workspaces");

        listed.ShouldHaveSingleItem().Role.ShouldBe("viewer");
        listed[0].Shared.ShouldBeFalse();
    }

    [Fact]
    public async Task A_share_that_does_not_count_does_not_list_the_workspace()
    {
        var sharer = await PersonAsync(WorkspaceRole.Viewer);
        var guest = await PersonAsync();
        await ShareAsync(_kitchen, guest.Id, WorkspaceRole.Editor, by: sharer.Id);

        (await GetAsync<WorkspaceSummary[]>(guest.Client, "/api/workspaces")).ShouldBeEmpty();
    }

    // ---- shared with me --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Shared_with_me_lists_the_pages_of_every_workspace_the_person_is_not_in_newest_first()
    {
        var guest = await PersonAsync();
        var other = await _admin.PostJsonAsync("/api/workspaces", new { name = "Club" });
        var club = (await other.Content.ReadFromJsonAsync<WorkspaceSummary>())!.Id;
        var minutes = await PageAsync(null, "Minutes", club);
        var now = DateTimeOffset.UtcNow;
        await ShareAsync(_kitchen, guest.Id, WorkspaceRole.Editor, at: now.AddHours(-2));
        await ShareAsync(minutes, guest.Id, WorkspaceRole.Viewer, at: now.AddHours(-1));
        await ShareAsync(_private, guest.Id, WorkspaceRole.Viewer, at: now.AddHours(-3));

        var shared = await GetAsync<SharedWithMe[]>(guest.Client, "/api/shared");

        shared.Select(s => (s.PageId, s.Title, s.WorkspaceName, s.Role, s.SharedBy))
            .ShouldBe([(minutes, "Minutes", "Club", "viewer", "Jos"), (_kitchen, "Kitchen", "Private", "editor", "Jos"), (_private, "Private notes", "Private", "viewer", "Jos")]);
        shared[0].WorkspaceId.ShouldBe(club);
        shared.Select(s => s.ShareId).Distinct().Count().ShouldBe(3);
    }

    [Fact]
    public async Task Shared_with_me_leaves_out_the_trash_workspaces_the_person_belongs_to_and_shares_that_do_not_count()
    {
        var guest = await PersonAsync();
        await ShareAsync(_kitchen, guest.Id, WorkspaceRole.Viewer);
        await ShareAsync(_private, guest.Id, WorkspaceRole.Viewer);
        (await _admin.PostJsonAsync($"/api/pages/{_private}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetAsync<SharedWithMe[]>(guest.Client, "/api/shared")).Select(s => s.PageId).ShouldBe([_kitchen]);

        await UseDbAsync(db =>
        {
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = guest.Id, Role = WorkspaceRole.Viewer, CreatedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });
        (await GetAsync<SharedWithMe[]>(guest.Client, "/api/shared")).ShouldBeEmpty();

        var weak = await PersonAsync();
        var sharer = await PersonAsync(WorkspaceRole.Viewer);
        await ShareAsync(_kitchen, weak.Id, WorkspaceRole.Editor, by: sharer.Id);
        (await GetAsync<SharedWithMe[]>(weak.Client, "/api/shared")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Shared_with_me_needs_a_session_and_is_empty_for_everyone_else()
    {
        (await _factory.CreateClient().GetAsync("/api/shared")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync<SharedWithMe[]>(_admin, "/api/shared")).ShouldBeEmpty();
    }
}
