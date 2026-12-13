using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Inkpact.Api.Attachments;
using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Security;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Attachments;

/// <summary>
/// A file pasted or dropped from another page gets a row of its own on the page it lands on (run 2.3): the same stored
/// file, a new id, shown to everyone who can read the new page, and kept when the first page goes.
/// </summary>
public class AttachmentAdoptTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];

    private InkpactFactory _factory = null!;
    private HttpClient _owner = null!;
    private Guid _workspaceId;
    private Guid _private;
    private Guid _notebook;

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        _owner = await _factory.SignedInClientAsync();
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        _private = await CreatePageAsync("Private");
        _notebook = await CreatePageAsync("Notebook");
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private async Task<Guid> CreatePageAsync(string title)
    {
        var response = await _owner.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
    }

    /// <summary>Someone signed in on their own client, with a role in the workspace or, without one, a stranger.</summary>
    private async Task<(HttpClient Client, Guid UserId)> SignedInAsAsync(WorkspaceRole? role)
    {
        var email = $"{role?.ToString() ?? "stranger"}-{Guid.NewGuid():N}@example.com".ToLowerInvariant();
        var userId = await UseDbAsync(async db =>
        {
            var user = new User { Email = email, DisplayName = "Someone", PasswordHash = new Argon2PasswordHasher().Hash(AuthTestExtensions.Password), CreatedAt = DateTimeOffset.UtcNow };
            db.Users.Add(user);
            if (role is { } member)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = member, CreatedAt = DateTimeOffset.UtcNow });
            }

            await db.SaveChangesAsync();
            return user.Id;
        });
        var client = _factory.CreateClient();
        (await client.LoginAsync(email)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return (client, userId);
    }

    /// <summary>Shares the page with the person, as the owner would have.</summary>
    private Task ShareAsync(Guid pageId, Guid userId, WorkspaceRole role) =>
        UseDbAsync(async db =>
        {
            var owner = await db.Users.Select(u => u.Id).FirstAsync(u => u != userId);
            var now = DateTimeOffset.UtcNow;
            db.PageShares.Add(new PageShare { PageId = pageId, UserId = userId, Role = role, CreatedById = owner, CreatedAt = now, UpdatedAt = now });
            await db.SaveChangesAsync();
            return 0;
        });

    private async Task<AttachmentDto> UploadAsync(Guid pageId, byte[] bytes, string name)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(AcceptsFileUpload.ContentType);
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/pages/{pageId}/attachments?name={Uri.EscapeDataString(name)}") { Content = content };
        request.Headers.Add(CsrfProtection.HeaderName, (await _owner.GetStateAsync()).CsrfToken);
        var response = await _owner.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<AttachmentDto>())!;
    }

    private static async Task<HttpResponseMessage> AdoptAsync(HttpClient client, Guid pageId, params Guid[] ids) =>
        await client.PostJsonAsync($"/api/pages/{pageId}/attachments/adopt", new { ids });

    private static async Task<Dictionary<Guid, Guid>> AdoptedOkAsync(HttpClient client, Guid pageId, params Guid[] ids)
    {
        var response = await AdoptAsync(client, pageId, ids);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<AdoptedAttachments>())!.Ids;
    }

    private Task<List<Attachment>> RowsAsync(Guid pageId) =>
        UseDbAsync(db => db.Attachments.AsNoTracking().Where(a => a.PageId == pageId).ToListAsync());

    // ---- what is adopted -----------------------------------------------------------------------------------------

    [Fact]
    public async Task An_id_that_is_on_the_page_already_answers_itself_and_makes_no_row()
    {
        var own = await UploadAsync(_notebook, Png, "own.png");

        var answer = await AdoptedOkAsync(_owner, _notebook, own.Id);

        answer.ShouldBe(new Dictionary<Guid, Guid> { [own.Id] = own.Id });
        (await RowsAsync(_notebook)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_file_from_a_page_the_caller_reads_gets_a_row_of_its_own_with_the_same_stored_file()
    {
        var first = await UploadAsync(_private, Png, "photo.png");

        var answer = await AdoptedOkAsync(_owner, _notebook, first.Id);

        answer.ShouldContainKey(first.Id);
        var copyId = answer[first.Id];
        copyId.ShouldNotBe(first.Id);
        var copy = (await RowsAsync(_notebook)).ShouldHaveSingleItem();
        copy.Id.ShouldBe(copyId);
        copy.AdoptedFromId.ShouldBe(first.Id);
        var source = (await RowsAsync(_private)).ShouldHaveSingleItem();
        (copy.FileName, copy.ContentType, copy.Size, copy.Sha256).ShouldBe((source.FileName, source.ContentType, source.Size, source.Sha256));
        copy.CreatedBy.ShouldNotBeNull();
        (await _owner.GetAsync($"/api/attachments/{copyId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_stored_file_is_not_stored_again()
    {
        var first = await UploadAsync(_private, Png, "photo.png");
        var before = Directory.EnumerateFiles(_factory.AttachmentsDirectory, "*", SearchOption.AllDirectories).Count();

        await AdoptedOkAsync(_owner, _notebook, first.Id);

        Directory.EnumerateFiles(_factory.AttachmentsDirectory, "*", SearchOption.AllDirectories).Count().ShouldBe(before);
    }

    [Fact]
    public async Task The_copy_shows_to_someone_who_reads_only_the_new_page_and_the_original_does_not()
    {
        var first = await UploadAsync(_private, Png, "photo.png");
        var copyId = (await AdoptedOkAsync(_owner, _notebook, first.Id))[first.Id];
        var (guest, guestId) = await SignedInAsAsync(null);
        await ShareAsync(_notebook, guestId, WorkspaceRole.Viewer);

        var seen = await guest.GetAsync($"/api/attachments/{copyId}");

        seen.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await seen.Content.ReadAsByteArrayAsync()).ShouldBe(Png);
        (await guest.GetAsync($"/api/attachments/{first.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_copy_stays_when_the_page_it_came_from_is_gone()
    {
        var first = await UploadAsync(_private, Png, "photo.png");
        var copyId = (await AdoptedOkAsync(_owner, _notebook, first.Id))[first.Id];

        // Deleting for good is not in the app yet (run 2.9b); the database does what it will do: the page and its rows go.
        await UseDbAsync(async db =>
        {
            await db.Pages.Where(p => p.Id == _private).ExecuteDeleteAsync();
            return 0;
        });

        var response = await _owner.GetAsync($"/api/attachments/{copyId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsByteArrayAsync()).ShouldBe(Png);
        (await _owner.GetAsync($"/api/attachments/{first.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_copy_stays_when_the_page_it_came_from_goes_to_the_trash()
    {
        var first = await UploadAsync(_private, Png, "photo.png");
        var copyId = (await AdoptedOkAsync(_owner, _notebook, first.Id))[first.Id];

        (await _owner.PostJsonAsync($"/api/pages/{_private}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await _owner.GetAsync($"/api/attachments/{copyId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---- once ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Adopting_twice_makes_one_row_and_answers_the_same_id()
    {
        var first = await UploadAsync(_private, Png, "photo.png");

        var once = await AdoptedOkAsync(_owner, _notebook, first.Id);
        var again = await AdoptedOkAsync(_owner, _notebook, first.Id, first.Id);

        again.ShouldBe(once);
        (await RowsAsync(_notebook)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Two_requests_at_once_for_the_same_id_make_one_row()
    {
        var first = await UploadAsync(_private, Png, "photo.png");

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => AdoptedOkAsync(_owner, _notebook, first.Id)));

        answers.Select(a => a[first.Id]).Distinct().Count().ShouldBe(1);
        (await RowsAsync(_notebook)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_copy_can_be_copied_on_to_a_third_page()
    {
        var first = await UploadAsync(_private, Png, "photo.png");
        var onNotebook = (await AdoptedOkAsync(_owner, _notebook, first.Id))[first.Id];
        var third = await CreatePageAsync("Third");

        var onThird = (await AdoptedOkAsync(_owner, third, onNotebook))[onNotebook];

        onThird.ShouldNotBe(onNotebook);
        (await RowsAsync(third)).ShouldHaveSingleItem().AdoptedFromId.ShouldBe(onNotebook);
    }

    [Fact]
    public async Task An_imported_files_external_id_is_not_copied_to_the_new_page()
    {
        var first = await UploadAsync(_private, Png, "photo.png");
        await UseDbAsync(async db =>
        {
            await db.Attachments.Where(a => a.Id == first.Id).ExecuteUpdateAsync(set => set
                .SetProperty(a => a.ExternalSourceType, "joplin").SetProperty(a => a.ExternalId, "abc"));
            return 0;
        });

        await AdoptedOkAsync(_owner, _notebook, first.Id);

        var copy = (await RowsAsync(_notebook)).ShouldHaveSingleItem();
        copy.ExternalId.ShouldBeNull();
        copy.ExternalSourceType.ShouldBeNull();
    }

    // ---- what is left out ----------------------------------------------------------------------------------------

    [Fact]
    public async Task An_unknown_id_is_left_out_while_the_others_are_adopted()
    {
        var first = await UploadAsync(_private, Png, "photo.png");

        var answer = await AdoptedOkAsync(_owner, _notebook, Guid.NewGuid(), first.Id);

        answer.Keys.ShouldBe([first.Id]);
    }

    [Fact]
    public async Task A_file_on_a_page_the_caller_cannot_read_is_left_out_like_an_unknown_one()
    {
        var (editor, editorId) = await SignedInAsAsync(null);
        await ShareAsync(_notebook, editorId, WorkspaceRole.Editor);
        var secret = await UploadAsync(_private, Png, "secret.png");

        var hidden = await editor.PostJsonAsync($"/api/pages/{_notebook}/attachments/adopt", new { ids = new[] { secret.Id } });
        var unknown = await editor.PostJsonAsync($"/api/pages/{_notebook}/attachments/adopt", new { ids = new[] { Guid.NewGuid() } });

        hidden.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await hidden.Content.ReadAsStringAsync()).ShouldBe(await unknown.Content.ReadAsStringAsync());
        (await RowsAsync(_notebook)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_viewer_share_on_the_other_page_is_enough_to_read_it()
    {
        var (person, personId) = await SignedInAsAsync(null);
        await ShareAsync(_notebook, personId, WorkspaceRole.Editor);
        await ShareAsync(_private, personId, WorkspaceRole.Viewer);
        var first = await UploadAsync(_private, Png, "photo.png");

        var answer = await AdoptedOkAsync(person, _notebook, first.Id);

        answer.ShouldContainKey(first.Id);
        (await RowsAsync(_notebook)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_person_who_lost_the_other_page_still_gets_the_copy_they_already_made_and_nothing_new()
    {
        var (person, personId) = await SignedInAsAsync(null);
        await ShareAsync(_notebook, personId, WorkspaceRole.Editor);
        await ShareAsync(_private, personId, WorkspaceRole.Viewer);
        var first = await UploadAsync(_private, Png, "photo.png");
        var second = await UploadAsync(_private, [.. Png, 0x01], "second.png");
        var copyId = (await AdoptedOkAsync(person, _notebook, first.Id))[first.Id];
        await UseDbAsync(async db =>
        {
            await db.PageShares.Where(s => s.PageId == _private && s.UserId == personId).ExecuteDeleteAsync();
            return 0;
        });

        var answer = await AdoptedOkAsync(person, _notebook, first.Id, second.Id);

        answer.ShouldBe(new Dictionary<Guid, Guid> { [first.Id] = copyId });
        (await RowsAsync(_notebook)).Count.ShouldBe(1);
    }

    // ---- who may ask, and how much -------------------------------------------------------------------------------

    [Fact]
    public async Task A_viewer_of_the_page_may_not_adopt()
    {
        var first = await UploadAsync(_private, Png, "photo.png");
        var (viewer, _) = await SignedInAsAsync(WorkspaceRole.Viewer);

        (await AdoptAsync(viewer, _notebook, first.Id)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await RowsAsync(_notebook)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_stranger_gets_not_found()
    {
        var first = await UploadAsync(_private, Png, "photo.png");
        var (stranger, _) = await SignedInAsAsync(null);

        (await AdoptAsync(stranger, _notebook, first.Id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Someone_signed_out_is_refused()
    {
        var response = await _factory.CreateClient().PostJsonAsync($"/api/pages/{_notebook}/attachments/adopt", new { ids = new[] { Guid.NewGuid() } });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task At_most_200_ids_are_taken_and_at_least_one()
    {
        var most = Enumerable.Range(0, AttachmentService.MaxAdoptIds).Select(_ => Guid.NewGuid()).ToArray();

        (await AdoptAsync(_owner, _notebook, most)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AdoptAsync(_owner, _notebook, [.. most, Guid.NewGuid()])).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await AdoptAsync(_owner, _notebook)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await _owner.PostJsonAsync($"/api/pages/{_notebook}/attachments/adopt", new { })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
