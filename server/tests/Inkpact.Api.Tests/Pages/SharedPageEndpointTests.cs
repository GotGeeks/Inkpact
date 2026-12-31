using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Links;
using Inkpact.Api.History;
using Inkpact.Api.Pages;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Pages;

/// <summary>
/// The tree for someone who has a page through a share (run 2.2): they work inside the shared notebook, but changing where
/// a page is needs editor on every parent involved, so they cannot move the notebook itself or put it in the trash, nor take
/// a page out of it. The shares are put in the database directly; their endpoints have tests of their own.
/// </summary>
public class SharedPageEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private InkpactFactory _factory = null!;
    private HttpClient _admin = null!;
    private Guid _adminId;
    private Guid _workspaceId;
    private Guid _notebook;
    private Guid _child;
    private Guid _outside;

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        _admin = await _factory.SignedInClientAsync();
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        _adminId = await UseDbAsync(db => db.Users.Select(u => u.Id).SingleAsync());
        _notebook = await PageAsync(_admin, null, "Household", folder: true);
        _child = await PageAsync(_admin, _notebook, "Groceries");
        _outside = await PageAsync(_admin, null, "Private", folder: true);
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private async Task<Guid> PageAsync(HttpClient client, Guid? parentId, string title, bool folder = false)
    {
        var response = await client.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title, parentId, kind = folder ? "folder" : "page" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
    }

    /// <summary>Someone signed in on a client of their own, with a share on the notebook and, if given, a workspace role.</summary>
    private async Task<HttpClient> GuestAsync(WorkspaceRole share, WorkspaceRole? member = null) => (await GuestWithIdAsync(share, member)).Client;

    private async Task<(HttpClient Client, Guid Id)> GuestWithIdAsync(WorkspaceRole share, WorkspaceRole? member = null)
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

            db.PageShares.Add(new PageShare
            {
                PageId = _notebook,
                UserId = user.Id,
                Role = share,
                CreatedById = _adminId,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
            return user.Id;
        });
        var client = _factory.CreateClient();
        (await client.LoginAsync(email, AuthTestExtensions.Password)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return (client, id);
    }

    /// <summary>A share of one more page with someone, made by the administrator.</summary>
    private Task ShareAsync(Guid pageId, Guid userId, WorkspaceRole role) => UseDbAsync(db =>
    {
        db.PageShares.Add(new PageShare
        {
            PageId = pageId,
            UserId = userId,
            Role = role,
            CreatedById = _adminId,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        });
        return db.SaveChangesAsync();
    });

    private Task<HttpResponseMessage> CreateAsync(HttpClient client, Guid? parentId) =>
        client.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = "New", parentId });

    private static Task<HttpResponseMessage> MoveAsync(HttpClient client, Guid pageId, Guid? parentId) =>
        client.PostJsonAsync($"/api/pages/{pageId}/move", new { parentId });

    private Task<Guid?> ParentOfAsync(Guid pageId) => UseDbAsync(db => db.Pages.Where(p => p.Id == pageId).Select(p => p.ParentId).SingleAsync());

    // ---- the history (run 2.7b) ---------------------------------------------------------------------------------------------

    private static readonly ActivityPlace Household = new("page", "Household");

    /// <summary>Where each move and restore in a page's history says it was and went, oldest first.</summary>
    private static async Task<(ActivityPlace? From, ActivityPlace? To)[]> PlacesAsync(HttpClient client, Guid pageId)
    {
        var response = await client.GetAsync($"/api/pages/{pageId}/versions");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldNotContain("parentId", Case.Insensitive);
        var list = (await response.Content.ReadFromJsonAsync<VersionList>())!;
        return
        [
            .. list.Activity.Where(a => a.Kind is PageActivityKinds.Moved or PageActivityKinds.Restored).OrderBy(a => a.At).Select(a => (a.From, a.To)),
        ];
    }

    [Fact]
    public async Task A_page_s_history_names_only_the_places_the_reader_may_see()
    {
        var (guest, guestId) = await GuestWithIdAsync(WorkspaceRole.Viewer);
        var gone = await PageAsync(_admin, null, "Gone", folder: true);
        foreach (var parent in new Guid?[] { _outside, null, gone, _notebook })
        {
            (await MoveAsync(_admin, _child, parent)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await UseDbAsync(db => db.Pages.Where(p => p.Id == gone).ExecuteDeleteAsync());

        var (hidden, top) = (ActivityPlace.Hidden, ActivityPlace.Top);
        var outside = new ActivityPlace("page", "Private");
        (await PlacesAsync(_admin, _child)).ShouldBe([(Household, outside), (outside, top), (top, hidden), (hidden, Household)]);
        // Someone with the notebook only: its title, and not that the page was at the top level or under another page.
        (await PlacesAsync(guest, _child)).ShouldBe([(Household, hidden), (hidden, hidden), (hidden, hidden), (hidden, Household)]);

        // And with the page alone: nothing about where it is.
        await UseDbAsync(db => db.PageShares.Where(s => s.UserId == guestId).ExecuteDeleteAsync());
        await ShareAsync(_child, guestId, WorkspaceRole.Editor);
        (await PlacesAsync(guest, _child)).ShouldAllBe(p => p.From == hidden && p.To == hidden);
        await UseDbAsync(db => db.PageShares.Where(s => s.UserId == guestId).ExecuteDeleteAsync());
        (await guest.GetAsync($"/api/pages/{_child}/versions")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_restore_says_where_to_only_when_that_is_not_where_the_page_was()
    {
        var (guest, guestId) = await GuestWithIdAsync(WorkspaceRole.Viewer);
        await ShareAsync(_child, guestId, WorkspaceRole.Viewer);
        async Task Do(Guid page, string what) => (await _admin.PostJsonAsync($"/api/pages/{page}/{what}", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Do(_child, "trash");
        await Do(_child, "restore");
        await Do(_child, "trash");
        await Do(_notebook, "trash");
        await Do(_child, "restore");

        (await PlacesAsync(_admin, _child)).ShouldBe([(null, null), (null, ActivityPlace.Top)]);
        (await PlacesAsync(guest, _child)).ShouldBe([(null, null), (null, ActivityPlace.Hidden)]);
        var list = (await _admin.GetFromJsonAsync<VersionList>($"/api/pages/{_child}/versions"))!;
        list.Activity.Count.ShouldBe(4);
        list.Activity.ShouldAllBe(a => a.By!.Id == _adminId);
    }

    // ---- reading -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_page_says_the_callers_role_on_it()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor);
        var viewer = await GuestAsync(WorkspaceRole.Viewer);

        (await guest.GetFromJsonAsync<PageDetail>($"/api/pages/{_child}"))!.Role.ShouldBe("editor");
        (await viewer.GetFromJsonAsync<PageDetail>($"/api/pages/{_child}"))!.Role.ShouldBe("viewer");
        (await _admin.GetFromJsonAsync<PageDetail>($"/api/pages/{_child}"))!.Role.ShouldBe("owner");
        (await guest.GetAsync($"/api/pages/{_outside}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_share_gives_no_workspace_level_access()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor);

        // The workspace itself, its members and what is for members only stay closed; the lists of pages open, and show the
        // guest what the share reaches (run 2.3, VisiblePagesEndpointTests).
        foreach (var path in new[] { "", "/members", "/export", "/export/check", "/imports/open" })
        {
            (await guest.GetAsync($"/api/workspaces/{_workspaceId}{path}")).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }

        foreach (var path in new[] { "/pages", "/trash", "/tags", "/favorites", "/recent", "/search?q=a" })
        {
            (await guest.GetAsync($"/api/workspaces/{_workspaceId}{path}")).StatusCode.ShouldBe(HttpStatusCode.OK, path);
        }
    }

    [Fact]
    public async Task A_viewer_share_on_a_notebook_makes_a_viewer_member_an_editor_of_that_notebook_only()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor, member: WorkspaceRole.Viewer);
        var drawer = await PageAsync(_admin, _notebook, "Drawer", folder: true);

        (await guest.GetFromJsonAsync<PageDetail>($"/api/pages/{_child}"))!.Role.ShouldBe("editor");
        (await guest.GetFromJsonAsync<PageDetail>($"/api/pages/{_outside}"))!.Role.ShouldBe("viewer");
        (await CreateAsync(guest, drawer)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await CreateAsync(guest, _outside)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await CreateAsync(guest, null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---- making pages --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_editor_share_makes_pages_inside_the_notebook_and_nowhere_else()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor);
        var drawer = await PageAsync(_admin, _notebook, "Drawer", folder: true);

        (await CreateAsync(guest, _notebook)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await CreateAsync(guest, drawer)).StatusCode.ShouldBe(HttpStatusCode.Created);
        // No role at the top level or on that page: as if neither were there.
        (await CreateAsync(guest, null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CreateAsync(guest, _outside)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Making_a_page_does_not_touch_the_tree_for_someone_without_a_role_there()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor);
        var before = await UseDbAsync(db => db.Workspaces.Select(w => w.TreeVersion).SingleAsync());

        (await CreateAsync(guest, null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await UseDbAsync(db => db.Workspaces.Select(w => w.TreeVersion).SingleAsync())).ShouldBe(before);
    }

    [Fact]
    public async Task A_parent_in_a_workspace_of_ones_own_does_not_open_another_workspace()
    {
        var (stranger, strangerId) = await GuestWithIdAsync(WorkspaceRole.Viewer);
        var own = await UseDbAsync(async db =>
        {
            var workspace = new Workspace { Name = "Own", OwnerId = strangerId, CreatedAt = DateTimeOffset.UtcNow };
            db.Workspaces.Add(workspace);
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = workspace.Id, UserId = strangerId, Role = WorkspaceRole.Owner, CreatedAt = DateTimeOffset.UtcNow });
            var page = new Page { WorkspaceId = workspace.Id, Title = "Mine", SortKey = "a0", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            db.Pages.Add(page);
            await db.SaveChangesAsync();
            return page.Id;
        });
        var before = await UseDbAsync(db => db.Workspaces.Where(w => w.Id == _workspaceId).Select(w => w.TreeVersion).SingleAsync());

        // Owner of that page, and an id of this workspace's: no title of it comes back, and the tree is not touched.
        var response = await stranger.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = "x", parentId = own, id = _outside });

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await UseDbAsync(db => db.Workspaces.Where(w => w.Id == _workspaceId).Select(w => w.TreeVersion).SingleAsync())).ShouldBe(before);
    }

    [Fact]
    public async Task A_request_made_again_answers_only_with_a_page_the_caller_may_see()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor);
        var id = Guid.NewGuid();
        var made = await guest.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = "Mine", parentId = _notebook, id });
        made.StatusCode.ShouldBe(HttpStatusCode.Created);

        var again = await guest.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = "Mine", parentId = _notebook, id });
        var outside = await guest.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = "x", parentId = _notebook, id = _outside });

        again.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await again.Content.ReadFromJsonAsync<PageChange>())!.Page.Id.ShouldBe(id);
        outside.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await outside.ReadErrorAsync()).Code.ShouldBe("page_exists");
    }

    [Fact]
    public async Task A_backlink_shows_its_parents_title_only_to_someone_who_may_see_the_parent()
    {
        var (guest, guestId) = await GuestWithIdAsync(WorkspaceRole.Viewer);
        var salaries = await PageAsync(_admin, null, "Salaries", folder: true);
        var linking = await PageAsync(_admin, salaries, "Linking");
        var visible = await PageAsync(_admin, _notebook, "Seen");
        await ShareAsync(linking, guestId, WorkspaceRole.Viewer);
        await UseDbAsync(db =>
        {
            db.PageLinks.Add(new PageLink { SourcePageId = linking, TargetPageId = _child });
            db.PageLinks.Add(new PageLink { SourcePageId = visible, TargetPageId = _child });
            return db.SaveChangesAsync();
        });

        var seen = (await guest.GetFromJsonAsync<BacklinksDto>($"/api/pages/{_child}/backlinks"))!.Items;
        var all = (await _admin.GetFromJsonAsync<BacklinksDto>($"/api/pages/{_child}/backlinks"))!.Items;

        seen.Select(p => (p.Id, p.ParentTitle)).ShouldBe([(linking, (string?)null), (visible, "Household")]);
        all.Select(p => (p.Id, p.ParentTitle)).ShouldBe([(linking, "Salaries"), (visible, "Household")]);
    }

    [Fact]
    public async Task A_viewer_share_makes_nothing()
    {
        var viewer = await GuestAsync(WorkspaceRole.Viewer);

        (await CreateAsync(viewer, _notebook)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---- moving --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_editor_share_moves_pages_inside_the_notebook()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor);
        var second = await PageAsync(_admin, _notebook, "Chores");
        var drawer = await PageAsync(_admin, _notebook, "Drawer", folder: true);

        (await MoveAsync(guest, second, drawer)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ParentOfAsync(second)).ShouldBe(drawer);
        (await MoveAsync(guest, second, _notebook)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_editor_share_cannot_move_the_notebook_itself_nor_take_a_page_out_of_it()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor);

        (await MoveAsync(guest, _notebook, null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await MoveAsync(guest, _notebook, _outside)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await MoveAsync(guest, _child, null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var outOfReach = await MoveAsync(guest, _child, _outside);
        outOfReach.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await outOfReach.ReadErrorAsync()).Code.ShouldBe("parent_invalid");

        (await ParentOfAsync(_notebook)).ShouldBeNull();
        (await ParentOfAsync(_child)).ShouldBe(_notebook);
    }

    [Fact]
    public async Task Someone_who_may_not_see_a_page_does_not_hear_that_it_is_no_folder()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor);
        var page = await PageAsync(_admin, _outside, "Diary");

        // The same answers as for a folder there, and as for nothing at all.
        foreach (var target in new[] { page, _outside, Guid.NewGuid() })
        {
            var moved = await MoveAsync(guest, _child, target);
            moved.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await moved.ReadErrorAsync()).Code.ShouldBe("parent_invalid");
            (await CreateAsync(guest, target)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task Someone_who_may_only_read_a_page_is_told_that_and_not_that_it_is_no_folder()
    {
        var viewer = await GuestAsync(WorkspaceRole.Viewer);

        (await CreateAsync(viewer, _child)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_member_moves_anywhere_as_before()
    {
        (await MoveAsync(_admin, _child, _outside)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await MoveAsync(_admin, _child, null)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---- the trash -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_editor_share_trashes_and_restores_inside_the_notebook_but_not_the_notebook()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor);

        (await guest.PostJsonAsync($"/api/pages/{_child}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await guest.PostJsonAsync($"/api/pages/{_child}/restore")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await guest.PostJsonAsync($"/api/pages/{_notebook}/trash")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await UseDbAsync(db => db.Pages.Where(p => p.Id == _notebook).Select(p => p.DeletedAt).SingleAsync())).ShouldBeNull();
    }

    [Fact]
    public async Task A_restore_that_would_go_to_the_top_level_is_refused_to_an_editor_share()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor);
        var drawer = await PageAsync(_admin, _notebook, "Drawer", folder: true);
        var deeper = await PageAsync(_admin, drawer, "List");
        (await guest.PostJsonAsync($"/api/pages/{deeper}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);
        // Its parent goes to the trash too: restored, it would go to the top level, which the share does not reach.
        (await _admin.PostJsonAsync($"/api/pages/{drawer}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await guest.PostJsonAsync($"/api/pages/{deeper}/restore")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _admin.PostJsonAsync($"/api/pages/{deeper}/restore")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_viewer_share_changes_nothing_in_the_tree()
    {
        var viewer = await GuestAsync(WorkspaceRole.Viewer);

        (await MoveAsync(viewer, _child, _notebook)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.PostJsonAsync($"/api/pages/{_child}/trash")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.PatchJsonAsync($"/api/pages/{_child}", new { title = "Mine" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_editor_share_renames_the_notebook()
    {
        var guest = await GuestAsync(WorkspaceRole.Editor);

        (await guest.PatchJsonAsync($"/api/pages/{_notebook}", new { title = "Home" })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
