using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.History;
using Inkpact.Api.Pages;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Pages;

/// <summary>A page's icon over REST (issue 54): set, changed and taken away by the rules of a title.</summary>
public sealed class IconEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private InkpactFactory _factory = null!;
    private HttpClient _owner = null!;
    private Guid _ownerId;
    private Guid _workspaceId;

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        _owner = await _factory.SignedInClientAsync();
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        _ownerId = await UseDbAsync(db => db.Users.Select(u => u.Id).SingleAsync());
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        response.IsSuccessStatusCode.ShouldBeTrue();
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<PageDto> CreateAsync(string title, Guid? parentId = null, bool folder = false) =>
        (await ReadAsync<PageChange>(await _owner.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title, parentId, kind = folder ? "folder" : "page" }))).Page;

    private Task<HttpResponseMessage> SetAsync(Guid pageId, string? icon, int? expectedVersion = null, HttpClient? client = null) =>
        (client ?? _owner).PatchJsonAsync($"/api/pages/{pageId}/icon", new { icon, expectedVersion });

    private async Task<TreeDto> TreeAsync() => await ReadAsync<TreeDto>(await _owner.GetAsync($"/api/workspaces/{_workspaceId}/pages"));

    private async Task<HttpClient> PersonAsync(WorkspaceRole? member = null, (Guid PageId, WorkspaceRole Role)? share = null)
    {
        var email = $"person-{Guid.NewGuid():N}@example.com";
        await UseDbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var user = new User { Email = email, DisplayName = "Person", PasswordHash = new Argon2PasswordHasher().Hash(AuthTestExtensions.Password), CreatedAt = now };
            db.Users.Add(user);
            if (member is { } role)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = role, CreatedAt = now });
            }

            if (share is { } given)
            {
                db.PageShares.Add(new PageShare { PageId = given.PageId, UserId = user.Id, Role = given.Role, CreatedById = _ownerId, CreatedAt = now, UpdatedAt = now });
            }

            return await db.SaveChangesAsync();
        });
        var client = _factory.CreateClient();
        (await client.LoginAsync(email)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return client;
    }

    [Fact]
    public async Task An_icon_is_set_changed_and_taken_away_and_the_tree_and_the_page_have_it()
    {
        var page = await CreateAsync("Household");
        page.Icon.ShouldBeNull();
        var treeVersion = (await TreeAsync()).TreeVersion;

        var set = await ReadAsync<PageChange>(await SetAsync(page.Id, " 📁 ", page.Version));

        (set.Page.Icon, set.Page.Version, set.Conflict).ShouldBe(("📁", page.Version + 1, false));
        var tree = await TreeAsync();
        tree.Pages.ShouldHaveSingleItem().Icon.ShouldBe("📁");
        tree.TreeVersion.ShouldBeGreaterThan(treeVersion);
        (await ReadAsync<PageDetail>(await _owner.GetAsync($"/api/pages/{page.Id}"))).Page.Icon.ShouldBe("📁");

        (await ReadAsync<PageChange>(await SetAsync(page.Id, "🏠"))).Page.Icon.ShouldBe("🏠");

        var cleared = await _owner.PatchJsonAsync($"/api/pages/{page.Id}/icon", new { icon = (string?)null });
        (await cleared.Content.ReadAsStringAsync()).ShouldNotContain("icon");
        (await TreeAsync()).Pages.ShouldHaveSingleItem().Icon.ShouldBeNull();
    }

    [Fact]
    public async Task An_icon_set_on_an_old_version_is_applied_and_said_to_be_a_conflict()
    {
        var page = await CreateAsync("Household");
        await ReadAsync<PageChange>(await SetAsync(page.Id, "📁", page.Version));

        var late = await ReadAsync<PageChange>(await SetAsync(page.Id, "🏠", page.Version));

        (late.Conflict, late.Page.Icon).ShouldBe((true, "🏠"));
    }

    [Fact]
    public async Task The_icon_a_page_has_already_changes_nothing()
    {
        var page = await CreateAsync("Household");
        var set = await ReadAsync<PageChange>(await SetAsync(page.Id, "📁"));

        var again = await ReadAsync<PageChange>(await SetAsync(page.Id, "📁"));

        (again.Page.Icon, again.Page.Version, again.Conflict).ShouldBe(("📁", set.Page.Version, false));
        (await UseDbAsync(db => db.PageActivities.CountAsync(a => a.PageId == page.Id))).ShouldBe(1);
    }

    [Fact]
    public async Task A_rename_and_a_move_leave_the_icon_and_the_trash_shows_it()
    {
        var notebook = await CreateAsync("Notebook", folder: true);
        var page = await CreateAsync("Household");
        await ReadAsync<PageChange>(await SetAsync(page.Id, "📁"));

        (await ReadAsync<PageChange>(await _owner.PatchJsonAsync($"/api/pages/{page.Id}", new { title = "House" }))).Page.Icon.ShouldBe("📁");
        (await ReadAsync<PageChange>(await _owner.PostJsonAsync($"/api/pages/{page.Id}/move", new { parentId = notebook.Id }))).Page.Icon.ShouldBe("📁");
        await ReadAsync<PageChange>(await _owner.PostJsonAsync($"/api/pages/{page.Id}/trash"));
        (await ReadAsync<PageDto[]>(await _owner.GetAsync($"/api/workspaces/{_workspaceId}/trash"))).ShouldHaveSingleItem().Icon.ShouldBe("📁");

        var refused = await SetAsync(page.Id, "🏠");
        (refused.StatusCode, await refused.ReadErrorAsync()).ShouldBe((HttpStatusCode.Conflict, new ApiError("page_in_trash")));
    }

    [Theory]
    [InlineData("""{"icon":""}""")]
    [InlineData("""{"icon":"folder"}""")]
    [InlineData("""{"icon":"📁📁"}""")]
    [InlineData("""{"icon":"\ud83d"}""")]
    [InlineData("""{"icon":5}""")]
    [InlineData("""{"icon":{}}""")]
    [InlineData("""{"expectedVersion":1}""")]
    [InlineData("{}")]
    public async Task What_is_not_one_emoji_is_refused_and_the_icon_stays(string body)
    {
        var page = await CreateAsync("Household");
        await ReadAsync<PageChange>(await SetAsync(page.Id, "📁"));
        var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/pages/{page.Id}/icon")
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(CsrfProtection.HeaderName, (await _owner.GetStateAsync()).CsrfToken);

        var response = await _owner.SendAsync(request);

        (response.StatusCode, await response.ReadErrorAsync()).ShouldBe((HttpStatusCode.BadRequest, new ApiError("icon_invalid", "icon")));
        (await TreeAsync()).Pages.ShouldHaveSingleItem().Icon.ShouldBe("📁");
    }

    [Fact]
    public async Task A_viewer_is_refused_someone_without_a_role_is_not_told_and_an_editor_through_a_share_may()
    {
        var page = await CreateAsync("Household");
        var outside = await CreateAsync("Private");

        (await SetAsync(page.Id, "📁", client: await PersonAsync(WorkspaceRole.Viewer))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var editor = await PersonAsync(share: (page.Id, WorkspaceRole.Editor));
        (await SetAsync(outside.Id, "📁", client: editor)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SetAsync(page.Id, "📁", client: editor)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The list of what is shared with them is of other workspaces, whose tree they do not have: it says the icon itself.
        var shared = await ReadAsync<JsonElement>(await editor.GetAsync("/api/shared"));
        shared[0].GetProperty("icon").GetString().ShouldBe("📁");
    }

    [Fact]
    public async Task The_pages_history_says_who_set_and_removed_it()
    {
        var page = await CreateAsync("Household");
        await ReadAsync<PageChange>(await SetAsync(page.Id, "📁"));
        await ReadAsync<PageChange>(await SetAsync(page.Id, null));

        var list = await ReadAsync<JsonElement>(await _owner.GetAsync($"/api/pages/{page.Id}/versions"));

        list.GetProperty("activity").EnumerateArray()
            .Select(a => (a.GetProperty("kind").GetString(), a.GetProperty("icon").GetString(), a.GetProperty("by").GetProperty("id").GetGuid()))
            .ShouldBe([(PageActivityKinds.IconRemoved, null, _ownerId), (PageActivityKinds.IconSet, "📁", _ownerId)]);
    }
}
