using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inkpact.Api.Attachments;
using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Api.Security;
using Inkpact.Api.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.ShareLinks;

/// <summary>
/// What someone with a share link may do (run 2.4): read the page and what is below it, fetch its files, and with an edit
/// link add files; and that nothing else answers them, whoever else the browser is signed in as.
/// </summary>
public class LinkGuestTests(PostgresFixture postgres) : LinkTestBase(postgres)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(), Web)!;
    }

    private Task<HttpResponseMessage> GetAsync(HttpClient guest, MadeLink link, string path) => guest.GetAsync($"/api/links/{link.Id}/{path}");

    // ---- the tree and a page -------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_tree_is_the_links_page_and_the_live_pages_below_it_in_order_and_nothing_else()
    {
        var shelf = await PageAsync(Child, "Shelf", folder: true);
        var firstUnder = await PageAsync(shelf, "Milk");
        var second = await PageAsync(Child, "Frozen");
        var trashed = await PageAsync(Child, "Old list");
        (await Jos.Http.PostJsonAsync($"/api/pages/{trashed}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var link = await MakeLinkAsync(Child, "editor");
        using var guest = await GuestAsync(link);

        var response = await GetAsync(guest, link, "tree");

        var text = await response.Content.ReadAsStringAsync();
        var tree = JsonSerializer.Deserialize<GuestTree>(text, Web)!;
        tree.Role.ShouldBe("editor");
        tree.Pages.Select(p => (p.Id, p.ParentId, p.Title)).ShouldBe(
        [
            (Child, null, "Groceries"), // its parent, the notebook, is not theirs
            (Grandchild, Child, "Dairy"),
            (shelf, Child, "Shelf"),
            (firstUnder, shelf, "Milk"),
            (second, Child, "Frozen"),
        ]);
        // Nothing of the workspace, the pages above or beside it, or the trash.
        foreach (var hidden in new[] { "Household", "Private", "Old list", WorkspaceId.ToString(), Notebook.ToString(), Sibling.ToString(), trashed.ToString() })
        {
            text.ShouldNotContain(hidden);
        }
    }

    [Fact]
    public async Task The_tree_and_a_page_have_the_icons_a_guest_may_see()
    {
        (await Jos.Http.PatchJsonAsync($"/api/pages/{Grandchild}/icon", new { icon = "🥛" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var link = await MakeLinkAsync(Child, "viewer");
        using var guest = await GuestAsync(link);

        (await ReadAsync<GuestTree>(await GetAsync(guest, link, "tree"))).Pages.Select(p => p.Icon).ShouldBe([null, "🥛"]);
        (await ReadAsync<GuestPageDetail>(await GetAsync(guest, link, $"pages/{Grandchild}"))).Page.Icon.ShouldBe("🥛");
    }

    [Fact]
    public async Task A_page_comes_with_its_title_and_the_links_role()
    {
        var link = await MakeLinkAsync(Child, "viewer");
        using var guest = await GuestAsync(link);

        var detail = await ReadAsync<GuestPageDetail>(await GetAsync(guest, link, $"pages/{Grandchild}"));
        var root = await ReadAsync<GuestPageDetail>(await GetAsync(guest, link, $"pages/{Child}"));

        detail.Role.ShouldBe("viewer");
        (detail.Page.Id, detail.Page.ParentId, detail.Page.Title).ShouldBe((Grandchild, Child, "Dairy"));
        (root.Page.Id, root.Page.ParentId).ShouldBe((Child, null));
    }

    [Fact]
    public async Task A_guest_finds_no_page_above_beside_or_outside_the_link_nor_one_in_the_trash()
    {
        var below = await PageAsync(Child, "Milk");
        var link = await MakeLinkAsync(Child);
        using var guest = await GuestAsync(link);
        (await Jos.Http.PostJsonAsync($"/api/pages/{below}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);

        foreach (var hidden in new[] { Notebook, Sibling, below, Guid.NewGuid() })
        {
            (await GetAsync(guest, link, $"pages/{hidden}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        (await GetAsync(guest, link, "pages/not-an-id")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_page_moved_out_of_the_shared_page_is_gone_for_the_guest_and_one_moved_in_appears()
    {
        var elsewhere = await PageAsync(null, "Elsewhere", folder: true);
        var link = await MakeLinkAsync(Child);
        using var guest = await GuestAsync(link);

        (await Jos.Http.PostJsonAsync($"/api/pages/{Grandchild}/move", new { parentId = elsewhere, version = 1 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetAsync(guest, link, $"pages/{Grandchild}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ReadAsync<GuestTree>(await GetAsync(guest, link, "tree"))).Pages.Select(p => p.Id).ShouldBe([Child]);

        (await Jos.Http.PostJsonAsync($"/api/pages/{elsewhere}/move", new { parentId = Child, version = 1 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadAsync<GuestTree>(await GetAsync(guest, link, "tree"))).Pages.Select(p => p.Id).ShouldBe([Child, elsewhere, Grandchild]);
    }

    [Fact]
    public async Task What_the_guest_is_told_has_no_cache_and_is_not_for_search_engines()
    {
        var link = await MakeLinkAsync(Child);
        using var guest = await GuestAsync(link);

        var response = await GetAsync(guest, link, "tree");

        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        response.Headers.GetValues("X-Robots-Tag").ShouldBe(["noindex"]);
        // Also when it is refused.
        using var stranger = Factory.CreateClient();
        (await stranger.GetAsync($"/api/links/{link.Id}/tree")).Headers.GetValues("X-Robots-Tag").ShouldBe(["noindex"]);
    }

    [Fact]
    public async Task A_guest_is_told_the_largest_file_they_may_add()
    {
        var link = await MakeLinkAsync(Child, "editor");
        using var guest = await GuestAsync(link);

        var limits = await ReadAsync<AttachmentLimits>(await GetAsync(guest, link, "attachments/limits"));

        limits.MaxFileSize.ShouldBe(Factory.Services.GetRequiredService<AttachmentOptions>().MaxFileSize);
    }

    // ---- who is a guest ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Without_the_cookie_nothing_answers_and_no_one_is_told_why()
    {
        var link = await MakeLinkAsync(Child);
        using var stranger = Factory.CreateClient();

        foreach (var path in new[] { "tree", $"pages/{Child}", $"attachments/{Guid.NewGuid()}", "attachments/limits" })
        {
            var response = await GetAsync(stranger, link, path);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await response.ReadErrorAsync()).Code.ShouldBe("link_session_invalid");
        }

        (await UploadAsync(stranger, $"/api/links/{link.Id}/pages/{Grandchild}/attachments", [1, 2, 3])).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        // A link that does not exist answers the same.
        (await stranger.GetAsync($"/api/links/{Guid.NewGuid()}/tree")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await stranger.GetAsync("/api/links/not-an-id/tree")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_members_own_session_is_no_way_in()
    {
        var link = await MakeLinkAsync(Child);

        // Jos owns the workspace and has not opened the link: his cookie is of no use here, and the link is not his account.
        (await GetAsync(Jos.Http, link, "tree")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync(Jos.Http, link, $"pages/{Child}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_cookie_of_one_link_is_no_way_into_another()
    {
        var one = await MakeLinkAsync(Child);
        var two = await MakeLinkAsync(Sibling);
        using var opener = Factory.CreateClient();
        var set = (await OpenAsync(opener, one.Token)).SetCookies().Single(c => c.StartsWith("inkpact-link=", StringComparison.Ordinal));
        var pair = set[..set.IndexOf(';')];

        // A client with no cookie jar, sending the cookie by hand to any address, as a browser never would.
        using var bare = Factory.CreateDefaultClient(new Uri("http://localhost"));
        async Task<HttpStatusCode> StatusAsync(string path)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Cookie", pair);
            return (await bare.SendAsync(request)).StatusCode;
        }

        (await StatusAsync($"/api/links/{one.Id}/tree")).ShouldBe(HttpStatusCode.OK);
        (await StatusAsync($"/api/links/{two.Id}/tree")).ShouldBe(HttpStatusCode.Unauthorized);
        (await StatusAsync($"/api/pages/{Child}")).ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_cookie_goes_to_the_links_addresses_and_to_no_others()
    {
        var link = await MakeLinkAsync(Child);
        var other = await MakeLinkAsync(Sibling);
        var cookies = new System.Net.CookieContainer();
        using var guest = Factory.CreateDefaultClient(new Uri("http://localhost"), new CookieContainerHandler(cookies));
        (await OpenAsync(guest, link.Token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        cookies.GetCookieHeader(new Uri($"http://localhost/api/links/{link.Id}/tree")).ShouldContain("inkpact-link=");
        // (The CSRF cookie is the app's own and goes everywhere.)
        cookies.GetCookieHeader(new Uri($"http://localhost/api/links/{other.Id}/tree")).ShouldNotContain("inkpact-link");
        cookies.GetCookieHeader(new Uri("http://localhost/api/auth/state")).ShouldNotContain("inkpact-link");
        cookies.GetCookieHeader(new Uri($"http://localhost/api/pages/{Child}")).ShouldNotContain("inkpact-link");
        cookies.GetCookieHeader(new Uri("http://localhost/api/links/open")).ShouldNotContain("inkpact-link");
    }

    // ---- when the link ends --------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_revoked_link_stops_answering_at_once()
    {
        var link = await MakeLinkAsync(Child, "editor");
        using var guest = await GuestAsync(link);
        (await GetAsync(guest, link, "tree")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await Jos.Http.DeleteJsonAsync($"/api/pages/{Child}/links/{link.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await GetAsync(guest, link, "tree")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync(guest, link, $"pages/{Child}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_link_that_expires_stops_answering_when_it_does()
    {
        var link = await MakeLinkAsync(Child, expiresAt: Time.GetUtcNow().AddHours(1));
        using var guest = await GuestAsync(link);
        Time.Advance(TimeSpan.FromMinutes(59));
        (await GetAsync(guest, link, "tree")).StatusCode.ShouldBe(HttpStatusCode.OK);

        Time.Advance(TimeSpan.FromMinutes(1));

        (await GetAsync(guest, link, "tree")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_creator_who_loses_the_role_takes_an_edit_link_with_them()
    {
        var editor = await PersonAsync("Eddie", WorkspaceRole.Editor);
        var link = await MakeLinkAsync(Child, "editor", by: editor.User);
        using var guest = await GuestAsync(link);

        await UseDbAsync(db => db.WorkspaceMembers.Where(m => m.UserId == editor.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Viewer)));
        (await GetAsync(guest, link, "tree")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        await UseDbAsync(db => db.WorkspaceMembers.Where(m => m.UserId == editor.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Editor)));
        (await GetAsync(guest, link, "tree")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await UseDbAsync(db => db.WorkspaceMembers.Where(m => m.UserId == editor.Id).ExecuteDeleteAsync());
        (await GetAsync(guest, link, "tree")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_links_page_in_the_trash_ends_the_session_and_restoring_it_brings_it_back()
    {
        var link = await MakeLinkAsync(Child);
        using var guest = await GuestAsync(link);

        (await Jos.Http.PostJsonAsync($"/api/pages/{Child}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetAsync(guest, link, "tree")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await Jos.Http.PostJsonAsync($"/api/pages/{Child}/restore", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetAsync(guest, link, "tree")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_session_that_is_used_is_renewed_after_a_day_and_one_that_is_not_ends_after_thirty()
    {
        var link = await MakeLinkAsync(Child);
        using var guest = await GuestAsync(link);
        var first = await UseDbAsync(db => db.LinkSessions.SingleAsync());

        Time.Advance(TimeSpan.FromHours(12));
        var soon = await GetAsync(guest, link, "tree");
        soon.StatusCode.ShouldBe(HttpStatusCode.OK);
        soon.SetCookies().ShouldBeEmpty(); // not yet
        (await UseDbAsync(db => db.LinkSessions.Select(s => s.ExpiresAt).SingleAsync())).ShouldBe(first.ExpiresAt);

        Time.Advance(TimeSpan.FromDays(2));
        var later = await GetAsync(guest, link, "tree");
        later.StatusCode.ShouldBe(HttpStatusCode.OK);
        later.SetCookies().ShouldHaveSingleItem().ShouldContain("inkpact-link=");
        var renewed = await UseDbAsync(db => db.LinkSessions.SingleAsync());
        renewed.LastSeenAt.ShouldBe(Time.GetUtcNow(), TimeSpan.FromMilliseconds(1));
        renewed.ExpiresAt.ShouldBe(Time.GetUtcNow() + LinkCookies.Lifetime, TimeSpan.FromMilliseconds(1));

        Time.Advance(LinkCookies.Lifetime + TimeSpan.FromMinutes(1));
        (await GetAsync(guest, link, "tree")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---- files ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_guest_fetches_a_file_of_a_page_of_the_link_with_the_headers_of_any_download()
    {
        var picture = await AttachAsync(Grandchild, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3], "cow.png");
        var notes = await AttachAsync(Grandchild, "<script>alert(1)</script>"u8.ToArray(), "notes.html");
        var link = await MakeLinkAsync(Child);
        using var guest = await GuestAsync(link);

        var image = await GetAsync(guest, link, $"attachments/{picture}");
        var file = await GetAsync(guest, link, $"attachments/{notes}");

        image.StatusCode.ShouldBe(HttpStatusCode.OK);
        image.Content.Headers.ContentType!.MediaType.ShouldBe("image/png");
        image.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("inline");
        image.Headers.CacheControl!.Private.ShouldBeTrue();
        image.Headers.CacheControl.NoCache.ShouldBeTrue();
        image.Headers.GetValues("Content-Security-Policy").Single().ShouldBe(SecurityHeaders.UserFileContentSecurityPolicy);
        image.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        file.StatusCode.ShouldBe(HttpStatusCode.OK);
        file.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
        (await image.Content.ReadAsByteArrayAsync()).ShouldBe(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 });
    }

    [Fact]
    public async Task A_guest_finds_no_file_of_another_page_a_page_in_the_trash_or_that_does_not_exist()
    {
        var above = await AttachAsync(await PageAsync(Notebook, "Above"), [1, 2, 3], "above.bin");
        var onSibling = await AttachAsync(Sibling, [4, 5, 6], "beside.bin");
        var onGrandchild = await AttachAsync(Grandchild, [7, 8, 9], "below.bin");
        var link = await MakeLinkAsync(Child);
        using var guest = await GuestAsync(link);
        (await GetAsync(guest, link, $"attachments/{onGrandchild}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await Jos.Http.PostJsonAsync($"/api/pages/{Grandchild}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);

        foreach (var id in new[] { above, onSibling, onGrandchild, Guid.NewGuid() })
        {
            (await GetAsync(guest, link, $"attachments/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        (await GetAsync(guest, link, "attachments/not-an-id")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task With_an_edit_link_a_guest_adds_a_file_that_belongs_to_no_one()
    {
        var link = await MakeLinkAsync(Child, "editor");
        using var guest = await GuestAsync(link);

        var response = await UploadAsync(guest, $"/api/links/{link.Id}/pages/{Grandchild}/attachments", [1, 2, 3, 4], "photo.bin");

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var added = (await response.Content.ReadFromJsonAsync<AttachmentDto>())!;
        var row = await UseDbAsync(db => db.Attachments.SingleAsync(a => a.Id == added.Id));
        (row.PageId, row.CreatedBy, row.FileName, row.Size).ShouldBe((Grandchild, null, "photo.bin", 4L));
        // And it is the guest's to read back, and a member's.
        (await GetAsync(guest, link, $"attachments/{added.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Jos.Http.GetAsync($"/api/attachments/{added.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_file_a_guest_adds_is_not_attributed_to_whoever_else_the_browser_is_signed_in_as()
    {
        var link = await MakeLinkAsync(Child, "editor");
        var anna = await PersonAsync("Anna");
        (await OpenAsync(anna.User.Http, link.Token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var response = await UploadAsync(anna.User.Http, $"/api/links/{link.Id}/pages/{Grandchild}/attachments", [1, 2, 3], "mine.bin");

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await UseDbAsync(db => db.Attachments.Select(a => a.CreatedBy).SingleAsync())).ShouldBeNull();
    }

    [Fact]
    public async Task A_view_link_adds_no_file_and_no_link_adds_one_outside_its_pages()
    {
        var view = await MakeLinkAsync(Child, "viewer");
        var edit = await MakeLinkAsync(Child, "editor");
        using var viewer = await GuestAsync(view);
        using var editor = await GuestAsync(edit);

        await ExpectAsync(UploadAsync(viewer, $"/api/links/{view.Id}/pages/{Grandchild}/attachments", [1, 2, 3]), HttpStatusCode.Forbidden, "forbidden");
        (await UploadAsync(editor, $"/api/links/{edit.Id}/pages/{Sibling}/attachments", [1, 2, 3])).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await UploadAsync(editor, $"/api/links/{edit.Id}/pages/{Notebook}/attachments", [1, 2, 3])).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await UseDbAsync(db => db.Attachments.CountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task An_upload_by_a_guest_needs_the_csrf_token_and_is_refused_after_the_link_ends()
    {
        var link = await MakeLinkAsync(Child, "editor");
        using var guest = await GuestAsync(link);

        await ExpectAsync(UploadAsync(guest, $"/api/links/{link.Id}/pages/{Grandchild}/attachments", [1, 2, 3], withToken: false), HttpStatusCode.BadRequest, "csrf_invalid");

        (await Jos.Http.DeleteJsonAsync($"/api/pages/{Child}/links/{link.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await UploadAsync(guest, $"/api/links/{link.Id}/pages/{Grandchild}/attachments", [1, 2, 3])).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await UseDbAsync(db => db.Attachments.CountAsync())).ShouldBe(0);
    }

    // ---- nothing else --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_cookie_is_read_by_no_endpoint_of_the_ordinary_api()
    {
        var link = await MakeLinkAsync(Child, "editor");
        using var guest = await GuestAsync(link);

        foreach (var path in new[] { $"/api/pages/{Child}", $"/api/workspaces/{WorkspaceId}/pages", $"/api/workspaces/{WorkspaceId}", $"/api/attachments/{Guid.NewGuid()}", "/api/workspaces", "/api/shared" })
        {
            (await guest.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, path);
        }

        (await guest.GetStateAsync()).User.ShouldBeNull();
    }

    [Fact]
    public async Task Every_endpoint_under_a_link_asks_for_a_guest_with_a_role_and_names_the_route_parameter()
    {
        _ = Factory.CreateClient();
        var endpoints = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/links/{linkId}"))
            .ToList();

        endpoints.Count.ShouldBe(7); // tree, page, file, the file size limit, whether a file fits, upload, socket
        foreach (var endpoint in endpoints)
        {
            var name = endpoint.RoutePattern.RawText;
            endpoint.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>().Select(a => a.Policy).ShouldBe([Policies.LinkGuest], name);
            endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>().ShouldBeNull(name);
            var requirement = endpoint.Metadata.GetMetadata<LinkRoleRequirement>().ShouldNotBeNull(name);
            if (requirement.RouteParameter is { } parameter)
            {
                endpoint.RoutePattern.Parameters.Select(p => p.Name).ShouldContain(parameter, name);
            }
        }
    }
}
