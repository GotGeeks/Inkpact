using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Tests.ShareLinks;

/// <summary>
/// Making, listing and revoking share links (run 2.4): who may, what each answer says, what is stored (a hash of the token and
/// of the password, never either) and the audit rows.
/// </summary>
public class LinkEndpointTests(PostgresFixture postgres) : LinkTestBase(postgres)
{
    // ---- making --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_link_is_made_and_the_token_is_in_the_fragment_of_its_address_once()
    {
        var expires = Time.GetUtcNow().AddDays(7);

        var link = await MakeLinkAsync(Notebook, "editor", expires, "correct horse");

        link.Created.Url.ShouldStartWith("http://localhost/s#");
        link.Token.Length.ShouldBe(43); // 32 bytes, base64url
        (link.Created.Link.PageId, link.Created.Link.Inherited, link.Created.Link.Role, link.Created.Link.HasPassword, link.Created.Link.Counts, link.Created.Link.CreatedBy)
            .ShouldBe((Notebook, false, "editor", true, true, "Jos"));
        link.Created.Link.ExpiresAt!.Value.ShouldBe(expires, TimeSpan.FromMilliseconds(1));
        link.Created.Link.Id.ShouldBe(link.Id);
    }

    [Fact]
    public async Task Only_the_hashes_of_the_token_and_of_the_password_are_stored()
    {
        var link = await MakeLinkAsync(Notebook, "viewer", password: "correct horse");

        var row = await UseDbAsync(db => db.LinkShares.SingleAsync());
        row.TokenHash.ShouldBe(HashOf(link.Token));
        row.PasswordHash!.ShouldStartWith("$argon2id$");
        row.PasswordHash.ShouldNotContain("correct horse");
        (row.PageId, row.Role, row.CreatedById, row.RevokedAt).ShouldBe((Notebook, WorkspaceRole.Viewer, Jos.UserId, null));
        // Nowhere else in the database either: no audit line, no session.
        (await UseDbAsync(db => db.AuditEvents.AnyAsync(e => e.Email != null && e.Email.Contains(link.Token)))).ShouldBeFalse();
    }

    [Fact]
    public async Task A_link_without_a_password_or_an_expiry_has_neither()
    {
        var link = await MakeLinkAsync(Child);

        (link.Created.Link.HasPassword, link.Created.Link.ExpiresAt).ShouldBe((false, null));
        (await UseDbAsync(db => db.LinkShares.Select(l => l.PasswordHash).SingleAsync())).ShouldBeNull();

        // An empty password is no password.
        var empty = await MakeLinkRawAsync(Jos, Child, new { role = "viewer", password = "" });
        empty.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await empty.Content.ReadFromJsonAsync<LinkCreated>())!.Link.HasPassword.ShouldBeFalse();
    }

    [Fact]
    public async Task Making_a_link_is_in_the_audit_log_without_the_token()
    {
        var link = await MakeLinkAsync(Child, "viewer", password: "correct horse");

        (await AuditAsync()).ShouldBe([(AuditEventTypes.LinkCreated, Jos.UserId, null, WorkspaceId, Child)]);
        var all = await UseDbAsync(db => db.AuditEvents.Select(e => e.Email + "|" + e.UserAgent).ToListAsync());
        all.ShouldAllBe(line => !line.Contains(link.Token) && !line.Contains("correct horse"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("owner")]
    [InlineData("admin")]
    [InlineData("Editor ")]
    public async Task A_role_other_than_viewer_or_editor_is_refused(string? role)
    {
        var response = await MakeLinkRawAsync(Jos, Notebook, new { role });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var error = await response.ReadErrorAsync();
        (error.Code, error.Field).ShouldBe(("link_role_invalid", "role"));
        (await UseDbAsync(db => db.LinkShares.CountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task An_expiry_that_is_not_in_the_future_or_is_more_than_a_year_away_is_refused()
    {
        foreach (var expiresAt in new[] { Time.GetUtcNow().AddMinutes(-1), Time.GetUtcNow(), Time.GetUtcNow().AddDays(367) })
        {
            var response = await MakeLinkRawAsync(Jos, Notebook, new { role = "viewer", expiresAt });
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            var error = await response.ReadErrorAsync();
            (error.Code, error.Field).ShouldBe(("link_expiry_invalid", "expiresAt"));
        }

        (await MakeLinkRawAsync(Jos, Notebook, new { role = "viewer", expiresAt = Time.GetUtcNow().AddDays(365) })).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task An_expiry_in_another_time_zone_is_the_same_moment_stored_in_utc()
    {
        var moment = Time.GetUtcNow().AddDays(3);

        var response = await MakeLinkRawAsync(Jos, Notebook, new { role = "viewer", expiresAt = moment.ToOffset(TimeSpan.FromHours(1)) });

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var stored = await UseDbAsync(db => db.LinkShares.Select(l => l.ExpiresAt).SingleAsync());
        stored!.Value.ShouldBe(moment, TimeSpan.FromMilliseconds(1));
        stored.Value.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public async Task A_password_is_8_to_128_characters()
    {
        await ExpectAsync(MakeLinkRawAsync(Jos, Notebook, new { role = "viewer", password = "short" }), HttpStatusCode.BadRequest, "link_password_too_short");
        await ExpectAsync(MakeLinkRawAsync(Jos, Notebook, new { role = "viewer", password = new string('x', 129) }), HttpStatusCode.BadRequest, "link_password_too_long");

        (await MakeLinkRawAsync(Jos, Notebook, new { role = "viewer", password = "12345678" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await MakeLinkRawAsync(Jos, Notebook, new { role = "viewer", password = new string('x', 128) })).StatusCode.ShouldBe(HttpStatusCode.Created);
        // Characters, not bytes: eight letters with accents are eight.
        (await MakeLinkRawAsync(Jos, Notebook, new { role = "viewer", password = "ééééééée" })).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_page_in_the_trash_or_below_one_cannot_be_given_a_link()
    {
        (await Jos.Http.PostJsonAsync($"/api/pages/{Child}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);

        await ExpectAsync(MakeLinkRawAsync(Jos, Child, new { role = "viewer" }), HttpStatusCode.Conflict, "page_in_trash");
        await ExpectAsync(MakeLinkRawAsync(Jos, Grandchild, new { role = "viewer" }), HttpStatusCode.Conflict, "page_in_trash");
        (await MakeLinkRawAsync(Jos, Notebook, new { role = "viewer" })).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_page_has_at_most_20_links_that_work_and_ones_that_ended_do_not_count()
    {
        for (var i = 0; i < LinkShareEndpoints.MaxPerPage; i++)
        {
            await MakeLinkAsync(Notebook, "viewer", Time.GetUtcNow().AddHours(1));
        }

        await ExpectAsync(MakeLinkRawAsync(Jos, Notebook, new { role = "viewer" }), HttpStatusCode.Conflict, "too_many_links");
        // Another page has its own 20.
        (await MakeLinkRawAsync(Jos, Child, new { role = "viewer" })).StatusCode.ShouldBe(HttpStatusCode.Created);

        // A revoked link frees a place, and so does one that has expired.
        var first = (await Jos.Http.GetFromJsonAsync<List<LinkSummary>>($"/api/pages/{Notebook}/links"))![0];
        (await Jos.Http.DeleteJsonAsync($"/api/pages/{Notebook}/links/{first.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await MakeLinkRawAsync(Jos, Notebook, new { role = "viewer" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        await ExpectAsync(MakeLinkRawAsync(Jos, Notebook, new { role = "viewer" }), HttpStatusCode.Conflict, "too_many_links");

        Time.Advance(TimeSpan.FromHours(2));
        (await MakeLinkRawAsync(Jos, Notebook, new { role = "viewer" })).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    // ---- who may -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_editor_of_the_workspace_makes_lists_and_revokes_links_and_a_viewer_does_none_of_it()
    {
        var editor = await PersonAsync("Eddie", WorkspaceRole.Editor);
        var viewer = await PersonAsync("Vera", WorkspaceRole.Viewer);

        var made = await MakeLinkAsync(Child, "editor", by: editor.User);
        made.Created.Link.CreatedBy.ShouldBe("Eddie");
        (await editor.User.Http.GetFromJsonAsync<List<LinkSummary>>($"/api/pages/{Child}/links"))!.Select(l => l.Id).ShouldBe([made.Id]);

        await ExpectAsync(MakeLinkRawAsync(viewer.User, Child, new { role = "viewer" }), HttpStatusCode.Forbidden, "forbidden");
        await ExpectAsync(viewer.User.Http.GetAsync($"/api/pages/{Child}/links"), HttpStatusCode.Forbidden, "forbidden");
        await ExpectAsync(viewer.User.Http.DeleteJsonAsync($"/api/pages/{Child}/links/{made.Id}"), HttpStatusCode.Forbidden, "forbidden");

        // The owner may revoke the editor's link, and the editor the owner's.
        var owners = await MakeLinkAsync(Child);
        (await Jos.Http.DeleteJsonAsync($"/api/pages/{Child}/links/{made.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await editor.User.Http.DeleteJsonAsync($"/api/pages/{Child}/links/{owners.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Someone_who_has_the_page_only_through_a_share_does_not_make_links_and_a_stranger_finds_no_page()
    {
        var guest = await PersonAsync("Anna");
        (await Jos.Http.PostJsonAsync($"/api/pages/{Notebook}/shares", new { email = guest.Email, role = "editor" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        var stranger = await PersonAsync("Stan");

        // With an editor share Anna may read and write the notebook, but not hand it out further.
        await ExpectAsync(MakeLinkRawAsync(guest.User, Notebook, new { role = "viewer" }), HttpStatusCode.Forbidden, "forbidden");
        await ExpectAsync(guest.User.Http.GetAsync($"/api/pages/{Notebook}/links"), HttpStatusCode.Forbidden, "forbidden");
        (await MakeLinkRawAsync(stranger.User, Notebook, new { role = "viewer" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.User.Http.GetAsync($"/api/pages/{Notebook}/links")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Someone_not_signed_in_is_refused_and_so_is_a_request_without_the_csrf_token()
    {
        using var anonymous = Factory.CreateClient();

        (await anonymous.GetAsync($"/api/pages/{Notebook}/links")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PostJsonAsync($"/api/pages/{Notebook}/links", new { role = "viewer" })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await ExpectAsync(Jos.Http.PostJsonWithoutTokenAsync($"/api/pages/{Notebook}/links", new { role = "viewer" }), HttpStatusCode.BadRequest, "csrf_invalid");
        (await UseDbAsync(db => db.LinkShares.CountAsync())).ShouldBe(0);
    }

    // ---- listing -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_list_holds_the_links_on_the_page_and_above_it_and_no_token_or_hash()
    {
        var onChild = await MakeLinkAsync(Child, "viewer");
        var onNotebook = await MakeLinkAsync(Notebook, "editor", password: "correct horse");
        await MakeLinkAsync(Sibling);

        var response = await Jos.Http.GetAsync($"/api/pages/{Grandchild}/links");
        var text = await response.Content.ReadAsStringAsync();
        var list = JsonSerializer.Deserialize<List<LinkSummary>>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        // Nearest page first.
        list.Select(l => (l.Id, l.PageId, l.Inherited)).ShouldBe([(onChild.Id, Child, true), (onNotebook.Id, Notebook, true)]);
        list[1].HasPassword.ShouldBeTrue();
        text.ShouldNotContain(onChild.Token);
        text.ShouldNotContain(onNotebook.Token);
        text.ToLowerInvariant().ShouldNotContain("hash");
        text.ToLowerInvariant().ShouldNotContain("url");
        (await Jos.Http.GetFromJsonAsync<List<LinkSummary>>($"/api/pages/{Child}/links"))!.Select(l => l.Id).ShouldBe([onChild.Id, onNotebook.Id]);
        (await Jos.Http.GetFromJsonAsync<List<LinkSummary>>($"/api/pages/{Notebook}/links"))!.Select(l => l.Id).ShouldBe([onNotebook.Id]);
    }

    [Fact]
    public async Task A_link_that_stopped_working_is_listed_as_not_counting_and_a_revoked_one_is_not_listed()
    {
        var expiring = await MakeLinkAsync(Child, "viewer", Time.GetUtcNow().AddHours(1));
        var editorLink = await MakeLinkAsync(Child, "editor");
        var revoked = await MakeLinkAsync(Child);
        (await Jos.Http.DeleteJsonAsync($"/api/pages/{Child}/links/{revoked.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ListAsync(Child)).Select(l => (l.Id, l.Counts)).OrderBy(l => l.Id).ShouldBe(
            new[] { (expiring.Id, true), (editorLink.Id, true) }.OrderBy(l => l.Item1));

        Time.Advance(TimeSpan.FromHours(2));
        (await ListAsync(Child)).Single(l => l.Id == expiring.Id).Counts.ShouldBeFalse();

        // The creator made a viewer: the edit link they made stops counting, the view link does not.
        var editor = await PersonAsync("Eddie", WorkspaceRole.Editor);
        var theirs = await MakeLinkAsync(Child, "editor", by: editor.User);
        var theirsView = await MakeLinkAsync(Child, "viewer", by: editor.User);
        await UseDbAsync(db => db.WorkspaceMembers.Where(m => m.UserId == editor.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Viewer)));
        var list = await ListAsync(Child);
        list.Single(l => l.Id == theirs.Id).Counts.ShouldBeFalse();
        list.Single(l => l.Id == theirsView.Id).Counts.ShouldBeTrue();
    }

    [Fact]
    public async Task A_link_on_a_page_in_the_trash_or_below_one_is_listed_as_not_counting()
    {
        var onNotebook = await MakeLinkAsync(Notebook);
        var onChild = await MakeLinkAsync(Child);

        // The grandchild in the trash: the links above it still work.
        (await Jos.Http.PostJsonAsync($"/api/pages/{Grandchild}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ListAsync(Grandchild)).Select(l => (l.Id, l.Counts)).ShouldBe([(onChild.Id, true), (onNotebook.Id, true)]);

        // The child in the trash: its link gives nothing, the notebook's still does.
        (await Jos.Http.PostJsonAsync($"/api/pages/{Child}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ListAsync(Child)).Select(l => (l.Id, l.Counts)).ShouldBe([(onChild.Id, false), (onNotebook.Id, true)]);

        // The notebook in the trash too: neither does.
        (await Jos.Http.PostJsonAsync($"/api/pages/{Notebook}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ListAsync(Child)).Select(l => (l.Id, l.Counts)).ShouldBe([(onChild.Id, false), (onNotebook.Id, false)]);
        await ExpectAsync(OpenAsync(Factory.CreateClient(), onNotebook.Token), HttpStatusCode.NotFound, "link_not_found");
    }

    private async Task<List<LinkSummary>> ListAsync(Guid pageId) =>
        (await Jos.Http.GetFromJsonAsync<List<LinkSummary>>($"/api/pages/{pageId}/links"))!;

    // ---- revoking ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Revoking_a_link_ends_it_deletes_its_sessions_and_is_in_the_audit_log()
    {
        var link = await MakeLinkAsync(Child, "editor");
        using var guest = await GuestAsync(link);
        (await UseDbAsync(db => db.LinkSessions.CountAsync())).ShouldBe(1);

        (await Jos.Http.DeleteJsonAsync($"/api/pages/{Child}/links/{link.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await UseDbAsync(db => db.LinkSessions.CountAsync())).ShouldBe(0);
        (await UseDbAsync(db => db.LinkShares.Select(l => l.RevokedAt).SingleAsync())).ShouldNotBeNull();
        (await ListAsync(Child)).ShouldBeEmpty();
        (await guest.GetAsync($"/api/links/{link.Id}/tree")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await ExpectAsync(OpenAsync(Factory.CreateClient(), link.Token), HttpStatusCode.NotFound, "link_not_found");
        (await AuditAsync()).Select(a => a.Type).ShouldBe(
            [AuditEventTypes.LinkCreated, AuditEventTypes.LinkOpened, AuditEventTypes.LinkRevoked]);
        (await AuditAsync(AuditEventTypes.LinkRevoked)).ShouldBe([(AuditEventTypes.LinkRevoked, Jos.UserId, null, WorkspaceId, Child)]);
    }

    [Fact]
    public async Task Revoking_a_link_that_is_gone_is_on_another_page_or_is_no_id_finds_nothing()
    {
        var onChild = await MakeLinkAsync(Child);
        var onNotebook = await MakeLinkAsync(Notebook);
        (await Jos.Http.DeleteJsonAsync($"/api/pages/{Child}/links/{onChild.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await ExpectAsync(Jos.Http.DeleteJsonAsync($"/api/pages/{Child}/links/{onChild.Id}"), HttpStatusCode.NotFound, "link_not_found");
        // A link of the notebook is not the child's to revoke, though the child is below it.
        await ExpectAsync(Jos.Http.DeleteJsonAsync($"/api/pages/{Child}/links/{onNotebook.Id}"), HttpStatusCode.NotFound, "link_not_found");
        await ExpectAsync(Jos.Http.DeleteJsonAsync($"/api/pages/{Child}/links/not-an-id"), HttpStatusCode.NotFound, "link_not_found");
        await ExpectAsync(Jos.Http.DeleteJsonAsync($"/api/pages/{Child}/links/{Guid.NewGuid()}"), HttpStatusCode.NotFound, "link_not_found");
        (await ListAsync(Notebook)).Select(l => l.Id).ShouldBe([onNotebook.Id]);
    }

    [Fact]
    public async Task A_link_goes_with_its_page_when_the_page_is_deleted_for_good()
    {
        await MakeLinkAsync(Child);

        await UseDbAsync(db => db.Pages.Where(p => p.Id == Grandchild).ExecuteDeleteAsync());
        await UseDbAsync(db => db.Pages.Where(p => p.Id == Child).ExecuteDeleteAsync());

        (await UseDbAsync(db => db.LinkShares.CountAsync())).ShouldBe(0);
    }
}
