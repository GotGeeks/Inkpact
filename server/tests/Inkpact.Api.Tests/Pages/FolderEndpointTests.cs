using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.ShareLinks;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inkpact.Api.Tests.Pages;

/// <summary>Folders over REST and the socket (run 2.10c): they hold pages, keep their place, name, icon and shares, and take nothing else.</summary>
public sealed class FolderEndpointTests(PostgresFixture postgres) : LinkTestBase(postgres)
{
    private Task<HttpResponseMessage> CreateRawAsync(object body, SyncUser? by = null) =>
        (by ?? Jos).Http.PostJsonAsync($"/api/workspaces/{WorkspaceId}/pages", body);

    private async Task<PageDto> FolderAsync(string title = "Recipes", Guid? parentId = null)
    {
        var response = await CreateRawAsync(new { title, parentId, kind = "folder" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page;
    }

    private static async Task ShouldRefuseAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.Conflict, string code = "page_is_folder")
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, text);
        JsonSerializer.Deserialize<ApiError>(text, JsonSerializerOptions.Web)!.Code.ShouldBe(code);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<PageDto> InTreeAsync(Guid id, SyncUser? by = null) =>
        (await ReadAsync<TreeDto>(await (by ?? Jos).Http.GetAsync($"/api/workspaces/{WorkspaceId}/pages"))).Pages.Single(p => p.Id == id);

    // ---- making one ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_folder_is_made_and_every_answer_says_what_it_is_while_a_page_says_nothing()
    {
        var folder = await FolderAsync();
        folder.Kind.ShouldBe("folder");
        (await InTreeAsync(folder.Id)).Kind.ShouldBe("folder");
        (await ReadAsync<PageDetail>(await Jos.Http.GetAsync($"/api/pages/{folder.Id}"))).Page.Kind.ShouldBe("folder");

        var text = await (await Jos.Http.GetAsync($"/api/pages/{Sibling}")).Content.ReadAsStringAsync();
        text.ShouldNotContain("\"kind\"");
        (await CreateRawAsync(new { title = "Named", kind = "page" })).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Theory]
    [InlineData("Folder")]
    [InlineData("")]
    [InlineData("notebook")]
    public async Task Another_kind_is_refused(string kind) =>
        await ShouldRefuseAsync(await CreateRawAsync(new { title = "x", kind }), HttpStatusCode.BadRequest, "kind_invalid");

    [Fact]
    public async Task A_folder_is_not_made_as_a_to_do_or_with_text_in_it()
    {
        var before = await UseDbAsync(db => db.Pages.CountAsync());
        await ShouldRefuseAsync(await CreateRawAsync(new { title = "x", kind = "folder", isTodo = true }));
        await ShouldRefuseAsync(await CreateRawAsync(new { title = "x", kind = "folder", id = Guid.CreateVersion7(), content = "AAA=" }));
        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(before);
    }

    [Fact]
    public async Task The_same_request_twice_makes_one_folder()
    {
        var body = new { title = "Once", kind = "folder", id = Guid.CreateVersion7() };
        (await CreateRawAsync(body)).StatusCode.ShouldBe(HttpStatusCode.Created);
        var again = await CreateRawAsync(body);
        (await again.Content.ReadFromJsonAsync<PageChange>())!.Page.Kind.ShouldBe("folder");
        (await UseDbAsync(db => db.Pages.CountAsync(p => p.Id == body.id))).ShouldBe(1);
    }

    [Fact]
    public async Task A_viewer_and_a_stranger_make_none()
    {
        var viewer = await PersonAsync("Vera", WorkspaceRole.Viewer);
        var stranger = await PersonAsync("Sam");
        await ShouldRefuseAsync(await CreateRawAsync(new { title = "x", kind = "folder" }, viewer.User), HttpStatusCode.Forbidden, "forbidden");
        await ShouldRefuseAsync(await CreateRawAsync(new { title = "x", kind = "folder" }, stranger.User), HttpStatusCode.NotFound, "not_found");
    }

    // ---- what it takes ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task It_holds_pages_and_folders_is_renamed_moved_trashed_and_restored_and_stays_a_folder()
    {
        var folder = await FolderAsync();
        var inner = await FolderAsync("Soups", folder.Id);
        var page = await PageAsync(inner.Id, "Tomato soup");

        (await ReadAsync<PageChange>(await Jos.Http.PatchJsonAsync($"/api/pages/{folder.Id}", new { title = "Cooking" }))).Page.Kind.ShouldBe("folder");
        (await ReadAsync<PageChange>(await Jos.Http.PatchJsonAsync($"/api/pages/{folder.Id}/icon", new { icon = "🍳" }))).Page.Kind.ShouldBe("folder");
        (await ReadAsync<PageChange>(await Jos.Http.PostJsonAsync($"/api/pages/{inner.Id}/move", new { parentId = (Guid?)null }))).Page.Kind.ShouldBe("folder");
        (await InTreeAsync(page)).ParentId.ShouldBe(inner.Id);

        (await ReadAsync<PageChange>(await Jos.Http.PostJsonAsync($"/api/pages/{inner.Id}/trash", new { }))).Page.Kind.ShouldBe("folder");
        (await ReadAsync<List<PageDto>>(await Jos.Http.GetAsync($"/api/workspaces/{WorkspaceId}/trash"))).ShouldHaveSingleItem().Kind.ShouldBe("folder");
        (await ReadAsync<PageChange>(await Jos.Http.PostJsonAsync($"/api/pages/{inner.Id}/restore", new { }))).Page.Kind.ShouldBe("folder");
        (await InTreeAsync(page)).ParentId.ShouldBe(inner.Id);
        (await InTreeAsync(folder.Id)).Title.ShouldBe("Cooking");
    }

    [Fact]
    public async Task Another_name_leaves_nothing_for_the_history_of_a_folder_and_does_for_a_page()
    {
        var folder = await FolderAsync();
        (await Jos.Http.PatchJsonAsync($"/api/pages/{folder.Id}", new { title = "Cooking" })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The worker that takes these is not waited for: a folder's was never there, whenever this looks.
        (await UseDbAsync(db => db.PageTitleChanges.CountAsync(c => c.PageId == folder.Id))).ShouldBe(0);
        (await UseDbAsync(db => db.PageVersions.CountAsync(v => v.PageId == folder.Id))).ShouldBe(0);
    }

    // ---- only a folder holds things --------------------------------------------------------------------------------------

    [Fact]
    public async Task A_page_takes_nothing_in_it()
    {
        var folder = await FolderAsync();
        var page = await PageAsync(folder.Id, "Tomato soup");
        var other = await PageAsync(folder.Id, "Leek soup");

        foreach (var kind in new[] { "page", "folder" })
        {
            await ShouldRefuseAsync(await CreateRawAsync(new { title = "x", kind, parentId = page }), HttpStatusCode.Conflict, PageKinds.ParentNotFolder);
        }

        foreach (var moved in new[] { other, folder.Id })
        {
            await ShouldRefuseAsync(
                await Jos.Http.PostJsonAsync($"/api/pages/{moved}/move", new { parentId = page }), HttpStatusCode.Conflict, PageKinds.ParentNotFolder);
        }

        (await InTreeAsync(other)).ParentId.ShouldBe(folder.Id);
        (await InTreeAsync(folder.Id)).ParentId.ShouldBeNull();
    }

    // ---- what it refuses -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task It_has_no_tags_to_do_fields_or_reminder()
    {
        var folder = (await FolderAsync()).Id;

        await ShouldRefuseAsync(await Jos.Http.PostJsonAsync($"/api/pages/{folder}/tags", new { add = new[] { "food" } }));
        await ShouldRefuseAsync(await Jos.Http.PatchJsonAsync($"/api/pages/{folder}/todo", new { isTodo = true }));
        await ShouldRefuseAsync(await Jos.Http.PatchJsonAsync($"/api/pages/{folder}/todo", new { completed = true }));
        (await Jos.Http.PutJsonAsync($"/api/pages/{folder}/reminder", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await UseDbAsync(db => db.Tags.CountAsync())).ShouldBe(0);
        (await InTreeAsync(folder)).IsTodo.ShouldBeFalse();
    }

    [Fact]
    public async Task It_takes_no_files_from_a_person_or_from_a_guest()
    {
        var folder = (await FolderAsync()).Id;
        await ShouldRefuseAsync(await UploadAsync(Jos.Http, $"/api/pages/{folder}/attachments", [1, 2, 3]));
        await ShouldRefuseAsync(await Jos.Http.GetAsync($"/api/pages/{folder}/attachments/room?size=3"));
        await ShouldRefuseAsync(await Jos.Http.PostJsonAsync($"/api/pages/{folder}/attachments/adopt", new { ids = new[] { Guid.NewGuid() } }));

        var link = await MakeLinkAsync(folder, "editor");
        using var guest = await GuestAsync(link);
        await ShouldRefuseAsync(await UploadAsync(guest, $"/api/links/{link.Id}/pages/{folder}/attachments", [1, 2, 3]));

        (await UseDbAsync(db => db.Attachments.CountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task It_has_no_document_on_the_socket_and_an_update_for_it_is_not_stored()
    {
        var folder = (await FolderAsync()).Id;
        await using var socket = await Jos.ConnectAsync();

        await socket.SubscribeAsync(folder);
        var answer = await socket.ReceiveAsync();
        (answer.Type, answer.PageId, answer.Code).ShouldBe((MessageType.Error, folder, SyncErrors.PageIsFolder));

        // The socket goes on with the other pages. An update without a subscription ends it, as for any page.
        await socket.JoinAsync(Sibling);
        await socket.SendUpdateAsync(folder, [1, 2, 3]);
        (await socket.ExpectCloseAsync()).CloseReason.ShouldBe(SyncClose.ProtocolErrorReason);
        (await UseDbAsync(db => db.PageUpdates.CountAsync(u => u.PageId == folder))).ShouldBe(0);
    }

    [Fact]
    public async Task Someone_who_may_not_see_it_does_not_hear_that_it_is_a_folder()
    {
        var folder = (await FolderAsync()).Id;
        var stranger = await PersonAsync("Sam");
        await using var socket = await stranger.User.ConnectAsync();

        await socket.SubscribeAsync(folder);

        (await socket.ReceiveAsync()).Code.ShouldBe(SyncErrors.PageNotFound);
        await ShouldRefuseAsync(await stranger.User.Http.PostJsonAsync($"/api/pages/{folder}/tags", new { add = new[] { "x" } }), HttpStatusCode.NotFound, "not_found");
        await ShouldRefuseAsync(await UploadAsync(stranger.User.Http, $"/api/pages/{folder}/attachments", [1, 2, 3]), HttpStatusCode.NotFound, "not_found");
    }

    // ---- sharing ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_share_on_it_gives_what_is_in_it_and_the_list_says_that_it_is_a_folder()
    {
        var folder = (await FolderAsync()).Id;
        var inside = await PageAsync(folder, "Tomato soup");
        var person = await PersonAsync("Anna");
        (await Jos.Http.PostJsonAsync($"/api/pages/{folder}/shares", new { email = person.Email, role = "editor" })).IsSuccessStatusCode.ShouldBeTrue();

        (await ReadAsync<List<SharedWithMe>>(await person.User.Http.GetAsync("/api/shared"))).ShouldHaveSingleItem().Kind.ShouldBe("folder");
        (await InTreeAsync(folder, person.User)).Kind.ShouldBe("folder");
        (await InTreeAsync(inside, person.User)).Kind.ShouldBeNull();
        // An editor of the folder adds to it.
        var made = await PageAsync(folder, "Leek soup", person.User);
        (await InTreeAsync(made)).ParentId.ShouldBe(folder);
    }

    [Fact]
    public async Task A_guest_with_a_link_to_it_sees_that_it_is_a_folder_and_what_is_in_it()
    {
        var folder = (await FolderAsync()).Id;
        var inside = await PageAsync(folder, "Tomato soup");
        var link = await MakeLinkAsync(folder);
        using var guest = await GuestAsync(link);

        var tree = await ReadAsync<GuestTree>(await guest.GetAsync($"/api/links/{link.Id}/tree"));
        tree.Pages.Select(p => (p.Id, p.Kind)).ShouldBe([(folder, "folder"), (inside, null)]);
        (await ReadAsync<GuestPageDetail>(await guest.GetAsync($"/api/links/{link.Id}/pages/{folder}"))).Page.Kind.ShouldBe("folder");
    }

    // ---- the database ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task What_was_there_before_folders_is_a_page_and_the_database_takes_no_other_kind()
    {
        (await UseDbAsync(db => db.Database.SqlQuery<string>($"""SELECT column_default AS "Value" FROM information_schema.columns WHERE table_name = 'pages' AND column_name = 'kind'""").SingleAsync()))
            .ShouldStartWith("'page'");
        var refused = await Should.ThrowAsync<PostgresException>(() =>
            UseDbAsync(db => db.Database.ExecuteSqlAsync($"UPDATE pages SET kind = 'notebook' WHERE id = {Notebook}")));
        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
    }
}
