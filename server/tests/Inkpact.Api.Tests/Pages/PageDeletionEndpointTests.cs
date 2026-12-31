using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Compaction;
using Inkpact.Api.Pages;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Pages;

/// <summary>Deleting pages in the trash for good (run 2.9b) through the API: who may, what goes with a page, and who hears about it.</summary>
public class PageDeletionEndpointTests(PostgresFixture postgres) : LinkTestBase(postgres)
{
    private async Task TrashAsync(Guid pageId, SyncUser? by = null) =>
        (await (by ?? Jos).Http.PostJsonAsync($"/api/pages/{pageId}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);

    private static Task<HttpResponseMessage> DeleteAsync(SyncUser by, Guid pageId) => by.Http.DeleteJsonAsync($"/api/pages/{pageId}");

    private Task<HttpResponseMessage> EmptyAsync(SyncUser by) => by.Http.DeleteJsonAsync($"/api/workspaces/{WorkspaceId}/trash");

    private static async Task<int> CountOfAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<DeletedPages>())!.Deleted;
    }

    private Task<List<Guid>> PagesAsync() => UseDbAsync(db => db.Pages.OrderBy(p => p.Id).Select(p => p.Id).ToListAsync());

    private Task<long> TreeVersionAsync() => UseDbAsync(db => db.Workspaces.Where(w => w.Id == WorkspaceId).Select(w => w.TreeVersion).SingleAsync());

    private async Task<List<PageDto>> TrashOfAsync(SyncUser by) =>
        (await by.Http.GetFromJsonAsync<List<PageDto>>($"/api/workspaces/{WorkspaceId}/trash"))!;

    /// <summary>A page that is gone is no error: nothing of the app or the database may say so in the log.</summary>
    private void ShouldHaveLoggedNothingWrong() =>
        Factory.Logs.WarningsAndErrors.Where(line => (line.Contains(" Inkpact.") && !line.Contains("SetupCode")) || line.Contains(" Microsoft.EntityFrameworkCore")).ShouldBeEmpty();

    // ---- what goes --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_owner_deletes_a_trashed_page_with_everything_below_it_and_nothing_else()
    {
        await TrashAsync(Notebook);
        var version = await TreeVersionAsync();

        (await CountOfAsync(DeleteAsync(Jos, Notebook))).ShouldBe(3);

        (await PagesAsync()).ShouldBe([Sibling]);
        (await TreeVersionAsync()).ShouldBeGreaterThan(version, "a client that has the tree has to read it again");
        (await TrashOfAsync(Jos)).ShouldBeEmpty();
        (await Jos.Http.GetAsync($"/api/pages/{Child}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // Restoring it is over.
        (await Jos.Http.PostJsonAsync($"/api/pages/{Notebook}/restore", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_page_that_could_not_be_compacted_is_no_longer_a_problem_once_it_is_gone()
    {
        var failures = Factory.Services.GetRequiredService<CompactionFailures>();
        failures.Failed(Child, certain: true);
        failures.Failed(Sibling, certain: true);
        await TrashAsync(Notebook);

        (await CountOfAsync(DeleteAsync(Jos, Notebook))).ShouldBe(3);

        failures.Current.Select(f => f.PageId).ShouldBe([Sibling]);
    }

    [Fact]
    public async Task A_page_below_a_trashed_one_can_go_on_its_own()
    {
        await TrashAsync(Notebook);

        (await CountOfAsync(DeleteAsync(Jos, Child))).ShouldBe(2);

        (await PagesAsync()).ShouldBe(new[] { Notebook, Sibling }.Order());
        (await TrashOfAsync(Jos)).Single().PagesBelow.ShouldBe(0);
    }

    [Fact]
    public async Task Emptying_the_trash_takes_every_trashed_page_and_no_other()
    {
        // One trashed on its own below another that was trashed later, and one beside them.
        await TrashAsync(Grandchild);
        await TrashAsync(Notebook);
        var kept = await PageAsync(null, "Kept");
        await TrashAsync(Sibling);

        (await CountOfAsync(EmptyAsync(Jos))).ShouldBe(4);

        (await PagesAsync()).ShouldBe([kept]);
        (await CountOfAsync(EmptyAsync(Jos))).ShouldBe(0);
    }

    [Fact]
    public async Task Emptying_the_trash_leaves_the_trash_of_another_workspace()
    {
        var other = await UseDbAsync(async db =>
        {
            var workspace = new Workspace { Name = "Other", OwnerId = Jos.UserId, CreatedAt = Time.GetUtcNow() };
            var page = new Page
            {
                WorkspaceId = workspace.Id,
                Title = "Theirs",
                SortKey = "a0",
                CreatedAt = Time.GetUtcNow(),
                UpdatedAt = Time.GetUtcNow(),
                DeletedAt = Time.GetUtcNow(),
            };
            db.AddRange(workspace, page);
            await db.SaveChangesAsync();
            return page.Id;
        });
        await TrashAsync(Sibling);

        (await CountOfAsync(EmptyAsync(Jos))).ShouldBe(1);

        (await PagesAsync()).ShouldContain(other);
    }

    [Fact]
    public async Task A_page_that_is_not_in_the_trash_is_not_deleted()
    {
        var version = await TreeVersionAsync();

        await ExpectAsync(DeleteAsync(Jos, Notebook), HttpStatusCode.Conflict, "page_not_in_trash");
        (await CountOfAsync(EmptyAsync(Jos))).ShouldBe(0);
        await ExpectAsync(DeleteAsync(Jos, Guid.CreateVersion7()), HttpStatusCode.NotFound, "not_found");

        (await PagesAsync()).Count.ShouldBe(4);
        (await TreeVersionAsync()).ShouldBe(version);
        (await AuditAsync("pages_")).ShouldBeEmpty();
    }

    // ---- who may ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Nobody_but_the_owner_deletes_for_good()
    {
        await TrashAsync(Notebook);
        var editor = await PersonAsync("Editor", WorkspaceRole.Editor);
        var viewer = await PersonAsync("Viewer", WorkspaceRole.Viewer);
        var stranger = await PersonAsync("Stranger");
        var shared = await PersonAsync("Shared");
        (await Jos.Http.PostJsonAsync($"/api/pages/{Sibling}/shares", new { email = shared.Email, role = "editor" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        await TrashAsync(Sibling);

        foreach (var member in new[] { editor, viewer })
        {
            await ExpectAsync(DeleteAsync(member.User, Notebook), HttpStatusCode.Forbidden, "forbidden");
            await ExpectAsync(EmptyAsync(member.User), HttpStatusCode.Forbidden, "forbidden");
        }

        await ExpectAsync(DeleteAsync(shared.User, Sibling), HttpStatusCode.Forbidden, "forbidden");
        (await EmptyAsync(shared.User)).StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        await ExpectAsync(DeleteAsync(stranger.User, Notebook), HttpStatusCode.NotFound, "not_found");
        await ExpectAsync(EmptyAsync(stranger.User), HttpStatusCode.NotFound, "not_found");
        using var anonymous = Factory.CreateClient();
        (await anonymous.DeleteJsonAsync($"/api/pages/{Notebook}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.DeleteJsonAsync($"/api/workspaces/{WorkspaceId}/trash")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        // Without the token that proves the request is the app's own.
        (await Jos.Http.DeleteAsync($"/api/pages/{Notebook}")).IsSuccessStatusCode.ShouldBeFalse();

        (await PagesAsync()).Count.ShouldBe(4);
        (await AuditAsync("pages_")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_guest_of_a_link_cannot_delete_and_the_link_ends_with_its_page()
    {
        var link = await MakeLinkAsync(Notebook, "editor");
        var guest = await GuestAsync(link);
        await TrashAsync(Notebook);
        (await guest.DeleteJsonAsync($"/api/pages/{Notebook}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await CountOfAsync(DeleteAsync(Jos, Notebook))).ShouldBe(3);

        (await guest.GetAsync($"/api/links/{link.Id}/tree")).IsSuccessStatusCode.ShouldBeFalse();
        (await UseDbAsync(db => db.LinkShares.CountAsync())).ShouldBe(0);
        (await UseDbAsync(db => db.LinkSessions.CountAsync())).ShouldBe(0);
    }

    // ---- the security log, and what the trash says ---------------------------------------------------------------------------

    [Fact]
    public async Task The_security_log_says_who_and_which_workspace_and_not_what()
    {
        await TrashAsync(Notebook);
        await TrashAsync(Sibling);

        (await CountOfAsync(DeleteAsync(Jos, Notebook))).ShouldBe(3);
        (await CountOfAsync(EmptyAsync(Jos))).ShouldBe(1);
        // Nothing is left, so nothing happened.
        (await CountOfAsync(EmptyAsync(Jos))).ShouldBe(0);

        (await AuditAsync("pages_")).ShouldBe(Enumerable.Repeat((AuditEventTypes.PagesDeleted, (Guid?)Jos.UserId, (string?)null, (Guid?)WorkspaceId, (Guid?)null), 2));
        (await Jos.Http.GetStringAsync("/api/admin/audit?kind=workspaces")).ShouldContain(AuditEventTypes.PagesDeleted);
    }

    [Fact]
    public async Task The_trash_says_when_a_page_goes_and_how_many_go_with_it()
    {
        await TrashAsync(Notebook);
        var trashed = await UseDbAsync(db => db.Pages.Where(p => p.Id == Notebook).Select(p => p.DeletedAt!.Value).SingleAsync());

        var row = (await TrashOfAsync(Jos)).Single();
        (row.Id, row.PagesBelow, row.DeletesAt).ShouldBe((Notebook, 2, trashed.AddDays(30)));

        // Trashed before the update that began to empty the trash: the days count from the update.
        var update = trashed.AddDays(3);
        await UseDbAsync(db => db.Pages.Where(p => p.Id == Notebook).ExecuteUpdateAsync(set => set.SetProperty(p => p.TrashCountsFrom, update)));
        (await TrashOfAsync(Jos)).Single().DeletesAt!.Value.ShouldBe(update.AddDays(30), TimeSpan.FromMilliseconds(1));

        // And the tree says neither.
        (await Jos.Http.GetStringAsync($"/api/workspaces/{WorkspaceId}/pages")).ShouldNotContain("pagesBelow");
    }

    // ---- open pages -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Whoever_has_a_deleted_page_open_is_told_and_the_other_pages_go_on()
    {
        var chores = await PageAsync(Notebook, "Chores");
        await using var socket = await Jos.ConnectAsync();
        foreach (var pageId in new[] { chores, Grandchild, Sibling })
        {
            await socket.JoinAsync(pageId);
        }

        await TrashAsync(Notebook);
        (await CountOfAsync(DeleteAsync(Jos, Notebook))).ShouldBe(4);

        var told = new[] { await socket.ReceiveAsync(MessageType.Error), await socket.ReceiveAsync(MessageType.Error) };
        told.Select(t => t.PageId).Order().ShouldBe(new[] { chores, Grandchild }.Order());
        told.ShouldAllBe(t => t.Code == SyncErrors.PageNotFound);

        // The socket is alive, and what is sent for a page that is gone is not stored.
        await socket.SendUpdateAsync(Grandchild, [1, 2, 3]);
        await using var another = await Jos.ConnectAsync();
        await another.JoinAsync(Sibling);
        await socket.SendUpdateAsync(Sibling, [4, 5, 6]);
        (await another.ReceiveAsync(MessageType.Update)).PageId.ShouldBe(Sibling);
        (await UseDbAsync(db => db.PageUpdates.Select(u => u.PageId).ToListAsync())).ShouldBe([Sibling]);
        ShouldHaveLoggedNothingWrong();
    }

    [Fact]
    public async Task An_update_for_a_page_that_was_just_deleted_is_answered_and_not_stored()
    {
        await using var writer = await Jos.ConnectAsync();
        await using var reader = await Jos.ConnectAsync();
        await writer.JoinAsync(Sibling);
        await reader.JoinAsync(Sibling);
        // Gone, and the hub has not heard of it: the moment between the commit and the look at the open pages.
        await UseDbAsync(db => db.Pages.Where(p => p.Id == Sibling).ExecuteDeleteAsync());

        await writer.SendUpdateAsync(Sibling, [1, 2, 3]);

        var answer = await writer.ReceiveAsync(MessageType.Error);
        (answer.PageId, answer.Code).ShouldBe((Sibling, SyncErrors.PageNotFound));
        await reader.ExpectSilenceAsync();
        await Factory.Services.GetRequiredService<SyncHub>().RecheckDeletedAsync([Sibling]);
        (await reader.ReceiveAsync(MessageType.Error)).Code.ShouldBe(SyncErrors.PageNotFound);
        // Told once: it was out of the room already.
        await writer.ExpectSilenceAsync();
        ShouldHaveLoggedNothingWrong();
    }
}
