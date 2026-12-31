using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Compaction;
using Inkpact.Api.Export;
using Inkpact.Api.Import;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Pages;

/// <summary>Deleting a workspace for good (run 2.9c) through the API: who may, when not, and who hears about it.</summary>
public class WorkspaceDeletionTests(PostgresFixture postgres) : LinkTestBase(postgres)
{
    private const string Name = "Personal";

    private string Address => $"/api/workspaces/{WorkspaceId}";

    private Task<HttpResponseMessage> DeleteAsync(SyncUser by, string? name = Name) => by.Http.DeleteJsonAsync(Address, new { name });

    private static async Task<Guid> SecondAsync(SyncUser by, string name = "Second")
    {
        var response = await by.Http.PostJsonAsync("/api/workspaces", new { name });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<WorkspaceSummary>())!.Id;
    }

    private Task<List<Guid>> WorkspacesAsync() => UseDbAsync(db => db.Workspaces.Select(w => w.Id).ToListAsync());

    private Task NameItAsync() => UseDbAsync(db => db.Workspaces.Where(w => w.Id == WorkspaceId).ExecuteUpdateAsync(set => set.SetProperty(w => w.Name, Name)));

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!await condition())
        {
            clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(15));
            await Task.Delay(20);
        }
    }

    private void ShouldHaveLoggedNothingWrong() =>
        Factory.Logs.WarningsAndErrors.Where(line => (line.Contains(" Inkpact.") && !line.Contains("SetupCode")) || line.Contains(" Microsoft.EntityFrameworkCore")).ShouldBeEmpty();

    [Fact]
    public async Task The_owner_deletes_a_workspace_with_live_and_trashed_pages_and_the_other_one_stays()
    {
        await NameItAsync();
        var second = await SecondAsync(Jos);
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        (await Jos.Http.PostJsonAsync($"/api/pages/{Sibling}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var failures = Factory.Services.GetRequiredService<CompactionFailures>();
        failures.Failed(Child, certain: true);

        // Spaces around it are no reason to refuse: the name itself has none.
        (await DeleteAsync(Jos, $" {Name} ")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await WorkspacesAsync()).ShouldBe([second]);
        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(0);
        failures.Current.ShouldBeEmpty();
        (await Jos.Http.GetAsync(Address)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await robin.User.Http.GetFromJsonAsync<List<WorkspaceSummary>>("/api/workspaces"))!.ShouldBeEmpty();
        (await DeleteAsync(Jos)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        ShouldHaveLoggedNothingWrong();
    }

    [Theory]
    [InlineData("personal")]
    [InlineData("Second")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Without_its_exact_name_nothing_is_deleted(string? typed)
    {
        await NameItAsync();
        await SecondAsync(Jos);

        await ExpectAsync(DeleteAsync(Jos, typed), HttpStatusCode.BadRequest, "workspace_name_wrong");

        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(4);
    }

    [Fact]
    public async Task The_last_workspace_someone_owns_stays_also_when_they_are_a_member_of_others()
    {
        await NameItAsync();
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var own = await SecondAsync(robin.User, "Robin's");

        await ExpectAsync(robin.User.Http.DeleteJsonAsync($"/api/workspaces/{own}", new { name = "Robin's" }), HttpStatusCode.Conflict, "last_workspace");
        await ExpectAsync(DeleteAsync(Jos), HttpStatusCode.Conflict, "last_workspace");

        (await WorkspacesAsync()).Count.ShouldBe(2);
        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(4);
    }

    [Fact]
    public async Task Of_the_last_two_deleted_at_once_one_stays()
    {
        await NameItAsync();
        var second = await SecondAsync(Jos);

        var answers = await Task.WhenAll(DeleteAsync(Jos), Jos.Http.DeleteJsonAsync($"/api/workspaces/{second}", new { name = "Second" }));

        answers.Select(a => a.StatusCode).Order().ShouldBe([HttpStatusCode.NoContent, HttpStatusCode.Conflict]);
        (await WorkspacesAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Nobody_but_the_owner_deletes_it()
    {
        await NameItAsync();
        await SecondAsync(Jos);
        var editor = await PersonAsync("Robin", WorkspaceRole.Editor);
        var viewer = await PersonAsync("Kim", WorkspaceRole.Viewer);
        var stranger = await PersonAsync("Sam");
        var guest = await GuestAsync(await MakeLinkAsync(Notebook, "editor"));

        await ExpectAsync(DeleteAsync(editor.User), HttpStatusCode.Forbidden, "forbidden");
        await ExpectAsync(DeleteAsync(viewer.User), HttpStatusCode.Forbidden, "forbidden");
        (await DeleteAsync(stranger.User)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await guest.DeleteJsonAsync(Address, new { name = Name })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(4);
    }

    [Fact]
    public async Task An_import_that_is_at_work_keeps_the_workspace_and_one_that_was_left_behind_does_not()
    {
        await NameItAsync();
        await SecondAsync(Jos);
        var import = new ImportRun { WorkspaceId = WorkspaceId, UserId = Jos.UserId, SourceType = "joplin", FileName = "a.jex", State = ImportStates.Running, CreatedAt = Time.GetUtcNow() };
        await UseDbAsync(db =>
        {
            db.Imports.Add(import);
            return db.SaveChangesAsync();
        });
        var queue = Factory.Services.GetRequiredService<ImportQueue>();
        queue.Claim(import.Id);

        await ExpectAsync(DeleteAsync(Jos), HttpStatusCode.Conflict, "import_in_progress");
        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(4);

        queue.Release(import.Id);
        (await DeleteAsync(Jos)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await UseDbAsync(db => db.Imports.CountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task The_owners_own_export_of_it_ends_first_and_another_one_holds_nothing_back()
    {
        await NameItAsync();
        var second = await SecondAsync(Jos);
        var editor = await PersonAsync("Robin", WorkspaceRole.Editor);
        var slots = Factory.Services.GetRequiredService<ExportSlots>();

        using (slots.TryTake(Jos.UserId, WorkspaceId))
        {
            await ExpectAsync(DeleteAsync(Jos), HttpStatusCode.Conflict, "export_in_progress");
        }

        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(4);
        using var elsewhere = slots.TryTake(Jos.UserId, second);
        using var ofAnother = slots.TryTake(editor.Id, WorkspaceId);
        (await DeleteAsync(Jos)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task The_security_log_says_who_and_not_what()
    {
        await NameItAsync();
        await SecondAsync(Jos);

        (await DeleteAsync(Jos)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await AuditAsync("workspace_deleted")).ShouldBe([(AuditEventTypes.WorkspaceDeleted, (Guid?)Jos.UserId, null, null, null)]);
        (await Jos.Http.GetStringAsync("/api/admin/audit?kind=workspaces")).ShouldContain(AuditEventTypes.WorkspaceDeleted);
    }

    [Fact]
    public async Task Members_people_with_a_share_and_guests_who_have_a_page_open_are_told()
    {
        await NameItAsync();
        var second = await SecondAsync(Jos);
        var editor = await PersonAsync("Robin", WorkspaceRole.Editor);
        var shared = await PersonAsync("Sam");
        (await Jos.Http.PostJsonAsync($"/api/pages/{Notebook}/shares", new { email = shared.Email, role = "viewer" })).IsSuccessStatusCode.ShouldBeTrue();
        var link = await MakeLinkAsync(Notebook, "editor");
        var browser = await BrowserAsync(link);
        await using var member = await editor.User.ConnectAsync();
        await using var other = await shared.User.ConnectAsync();
        // A guest's socket looks at its session at once, beside everything else. If that look came after the workspace went, it
        // would close the socket (session_ended) before the page is told about. The look shows as the session being seen again.
        var longAgo = DateTimeOffset.UtcNow.AddHours(-1);
        await UseDbAsync(db => db.LinkSessions.ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, longAgo)));
        await using var guest = new SyncTestClient(await OpenSocketAsync(link.Id, browser.CookieHeader));
        await member.JoinAsync(Sibling);
        await other.JoinAsync(Grandchild);
        await guest.JoinAsync(Grandchild);
        await WaitUntilAsync(() => UseDbAsync(db => db.LinkSessions.AllAsync(s => s.LastSeenAt > longAgo.AddMinutes(30))));

        (await DeleteAsync(Jos)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        foreach (var (socket, page) in new[] { (member, Sibling), (other, Grandchild), (guest, Grandchild) })
        {
            var told = await socket.ReceiveAsync(MessageType.Error);
            (told.PageId, told.Code).ShouldBe((page, SyncErrors.PageNotFound), told.ToString());
        }

        // The socket itself goes on: the owner's other workspace is not touched.
        await using var jos = await Jos.ConnectAsync();
        var page2 = await Jos.Http.PostJsonAsync($"/api/workspaces/{second}/pages", new { title = "There" });
        await jos.JoinAsync((await page2.Content.ReadFromJsonAsync<Inkpact.Api.Pages.PageChange>())!.Page.Id);
        ShouldHaveLoggedNothingWrong();
    }
}
