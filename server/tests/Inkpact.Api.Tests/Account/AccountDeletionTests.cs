using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Account;
using Inkpact.Api.Auth;
using Inkpact.Api.Export;
using Inkpact.Api.Import;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Account;

/// <summary>
/// An account that is deleted for good (run 2.9c), by the person and by the administrator: what goes, what stays and whose it is
/// then. What happens at the same moment is in <see cref="AccountDeletionRaceTests"/>.
/// </summary>
public class AccountDeletionTests(PostgresFixture postgres) : LinkTestBase(postgres)
{
    private static Task<HttpResponseMessage> DeleteOwnAsync(SyncUser by, string? password = AuthTestExtensions.Password) =>
        by.Http.PostJsonAsync("/api/account/delete", new { password });

    private Task<HttpResponseMessage> DeleteAsync(Guid id, SyncUser? by = null) => (by ?? Jos).Http.DeleteJsonAsync($"/api/admin/people/{id}");

    private static async Task<Guid> WorkspaceAsync(SyncUser by, string name)
    {
        var response = await by.Http.PostJsonAsync("/api/workspaces", new { name });
        return (await response.Content.ReadFromJsonAsync<WorkspaceSummary>())!.Id;
    }

    private static async Task<Guid> PageInAsync(SyncUser by, Guid workspaceId, string title, Guid? parentId = null, bool folder = false)
    {
        var response = await by.Http.PostJsonAsync($"/api/workspaces/{workspaceId}/pages", new { title, parentId, kind = folder ? "folder" : "page" });
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
    }

    private Task<int> JoinAsync(Guid workspaceId, Guid userId, WorkspaceRole role, int daysAgo = 0) => UseDbAsync(db =>
    {
        db.Add(new WorkspaceMember { WorkspaceId = workspaceId, UserId = userId, Role = role, CreatedAt = Time.GetUtcNow().AddDays(-daysAgo) });
        return db.SaveChangesAsync();
    });

    private Task<bool> ExistsAsync(Guid userId) => UseDbAsync(db => db.Users.AnyAsync(u => u.Id == userId));

    // ---- what goes -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_account_goes_with_its_own_workspaces_and_what_they_wrote_for_others_stays(bool byThemselves)
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var (first, second) = (await WorkspaceAsync(robin.User, "First"), await WorkspaceAsync(robin.User, "Second"));
        var page = await PageInAsync(robin.User, first, "Diary");
        await PageInAsync(robin.User, second, "Other");
        (await robin.User.Http.PostJsonAsync($"/api/pages/{page}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var theirs = await PageAsync(null, "By Robin", robin.User);
        (await robin.User.Http.PostJsonAsync($"/api/pages/{theirs}/shares", new { email = (await PersonAsync("Sam")).Email, role = "viewer" })).IsSuccessStatusCode.ShouldBeTrue();
        var phone = await SyncUser.LogInAsync(Factory, robin.Email);
        await Factory.CreateClient().LoginAsync(robin.Email, "wrong");

        (await (byThemselves ? DeleteOwnAsync(robin.User) : DeleteAsync(robin.Id))).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ExistsAsync(robin.Id)).ShouldBeFalse();
        (await UseDbAsync(db => db.Workspaces.Select(w => w.Id).ToListAsync())).ShouldBe([WorkspaceId]);
        (await UseDbAsync(db => db.Pages.Where(p => p.WorkspaceId != WorkspaceId).CountAsync())).ShouldBe(0);
        (await UseDbAsync(db => db.LoginThrottles.CountAsync())).ShouldBe(0);
        // The page they made in someone else's workspace is there, without what they shared of it.
        (await UseDbAsync(db => db.Pages.Where(p => p.Id == theirs).Select(p => p.Title).SingleAsync())).ShouldBe("By Robin");
        (await UseDbAsync(db => db.PageShares.CountAsync())).ShouldBe(0);
        (await UseDbAsync(db => db.PageActivities.CountAsync(a => a.UserId == robin.Id))).ShouldBe(0);
        // Signed out everywhere, and nobody can sign in with it.
        foreach (var device in new[] { robin.User, phone })
        {
            (await device.Http.GetStateAsync()).User.ShouldBeNull();
            (await device.Http.GetAsync("/api/workspaces")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await Factory.CreateClient().LoginAsync(robin.Email, AuthTestExtensions.Password)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await AuditAsync("account_delete")).ShouldBe([(AuditEventTypes.AccountDeleted, byThemselves ? null : Jos.UserId, robin.Email, null, null)]);
        (await UseDbAsync(db => db.Users.CountAsync())).ShouldBe(2);
    }

    [Fact]
    public async Task The_address_is_free_again_for_a_new_and_empty_account()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        await WorkspaceAsync(robin.User, "First");
        (await DeleteOwnAsync(robin.User)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var invited = await Jos.Http.PostJsonAsync($"/api/workspaces/{WorkspaceId}/invites", new { email = robin.Email, role = "viewer" });
        var token = await InviteLinks.TokenOfAsync(invited);
        var browser = Factory.CreateClient();
        (await browser.PostJsonAsync("/api/invites/sign-up", new { token, displayName = "Robin", password = AuthTestExtensions.Password, workspaceName = "New" }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var workspaces = (await browser.GetFromJsonAsync<List<WorkspaceSummary>>("/api/workspaces"))!;
        workspaces.Select(w => w.Name).ShouldContain("New");
        workspaces.Select(w => w.Name).ShouldNotContain("First");
    }

    [Fact]
    public async Task What_they_shared_stops_for_people_and_guests_who_have_it_open()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var sam = await PersonAsync("Sam");
        (await robin.User.Http.PostJsonAsync($"/api/pages/{Notebook}/shares", new { email = sam.Email, role = "editor" })).IsSuccessStatusCode.ShouldBeTrue();
        var link = await MakeLinkAsync(Child, by: robin.User);
        var guest = await BrowserAsync(link);
        await using var samSocket = await sam.User.ConnectAsync();
        await samSocket.JoinAsync(Grandchild);
        await using var robinSocket = await robin.User.ConnectAsync();
        await robinSocket.JoinAsync(Grandchild);
        using var guestSocket = await OpenSocketAsync(link.Id, guest.CookieHeader);

        (await DeleteAsync(robin.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var told = await samSocket.ReceiveAsync(MessageType.Error);
        (told.PageId, told.Code).ShouldBe((Grandchild, SyncErrors.PageNotFound));
        await robinSocket.ExpectCloseAsync();
        await ExpectClosedAsync(guestSocket);
        (await guest.Http.GetAsync($"/api/links/{link.Id}/tree")).StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }

    private static async Task ExpectClosedAsync(System.Net.WebSockets.WebSocket socket)
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var buffer = new byte[4096];
        try
        {
            while ((await socket.ReceiveAsync(buffer, patience.Token)).MessageType != System.Net.WebSockets.WebSocketMessageType.Close)
            {
            }
        }
        catch (Exception ex) when (ex is IOException or System.Net.WebSockets.WebSocketException)
        {
            // Cut instead of closed.
        }

        patience.IsCancellationRequested.ShouldBeFalse("the socket stayed open");
    }

    // ---- who gets a workspace that others use ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("editor 1, editor 9, viewer 20", 1)]
    [InlineData("viewer 5, viewer 9", 1)]
    [InlineData("viewer 9, editor 1", 1)]
    [InlineData("blocked editor 9, viewer 1", 1)]
    [InlineData("blocked viewer 1, blocked editor 1", 1)]
    [InlineData("editor 3", 0)]
    public async Task A_workspace_with_others_goes_to_the_editor_who_was_there_longest_or_else_the_viewer(string members, int heir)
    {
        var robin = await PersonAsync("Robin");
        var shared = await WorkspaceAsync(robin.User, "Shared");
        var page = await PageInAsync(robin.User, shared, "Plans");
        var people = new List<Person>();
        foreach (var words in members.Split(", ").Select(m => m.Split(' ')))
        {
            var person = await PersonAsync($"Person{people.Count}");
            people.Add(person);
            await JoinAsync(shared, person.Id, words[^2] == "editor" ? WorkspaceRole.Editor : WorkspaceRole.Viewer, int.Parse(words[^1], System.Globalization.CultureInfo.InvariantCulture));
            if (words[0] == "blocked")
            {
                (await Jos.Http.PostJsonAsync($"/api/admin/people/{person.Id}/block", new { })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            }
        }

        var preview = (await robin.User.Http.GetFromJsonAsync<AccountDeletionPreview>("/api/account/deletion"))!;
        preview.HandedOver.ShouldBe([new WorkspaceHandedOver(shared, "Shared", $"Person{heir}")]);

        (await DeleteOwnAsync(robin.User)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var owner = people[heir].Id;
        (await UseDbAsync(db => db.Workspaces.Where(w => w.Id == shared).Select(w => w.OwnerId).SingleAsync())).ShouldBe(owner);
        var roles = await UseDbAsync(db => db.WorkspaceMembers.Where(m => m.WorkspaceId == shared).ToDictionaryAsync(m => m.UserId, m => m.Role));
        roles.Keys.ShouldBe(people.Select(p => p.Id), ignoreOrder: true);
        roles.Where(r => r.Value == WorkspaceRole.Owner).Select(r => r.Key).ShouldBe([owner]);
        (await UseDbAsync(db => db.Pages.AnyAsync(p => p.Id == page))).ShouldBeTrue();
        (await AuditAsync("workspace_owner")).ShouldBe([(AuditEventTypes.WorkspaceOwnerChanged, (Guid?)owner, null, (Guid?)shared, null)]);
    }

    [Fact]
    public async Task A_viewer_who_gets_the_workspace_can_write_on_the_page_that_is_open()
    {
        var robin = await PersonAsync("Robin");
        var shared = await WorkspaceAsync(robin.User, "Shared");
        var page = await PageInAsync(robin.User, shared, "Plans");
        await JoinAsync(shared, Jos.UserId, WorkspaceRole.Viewer);
        await using var socket = await Jos.ConnectAsync();
        await socket.JoinAsync(page);

        (await DeleteOwnAsync(robin.User)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var told = await socket.ReceiveAsync(MessageType.Error);
        (told.PageId, told.Code).ShouldBe((page, SyncErrors.AccessChanged));
    }

    // ---- what is asked first ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_question_says_what_goes_and_the_administrator_only_sees_how_much()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var sam = await PersonAsync("Sam");
        var own = await WorkspaceAsync(robin.User, "Own");
        var shared = await WorkspaceAsync(robin.User, "Shared");
        await JoinAsync(shared, sam.Id, WorkspaceRole.Viewer);
        await PageInAsync(robin.User, shared, "Stays");
        var (withPerson, withGuest, both, ended, trashed) = (
            await PageInAsync(robin.User, own, "1"), await PageInAsync(robin.User, own, "2"), await PageInAsync(robin.User, own, "3"),
            await PageInAsync(robin.User, own, "4"), await PageInAsync(robin.User, own, "5"));
        foreach (var page in new[] { withPerson, both })
        {
            (await robin.User.Http.PostJsonAsync($"/api/pages/{page}/shares", new { email = sam.Email, role = "viewer" })).IsSuccessStatusCode.ShouldBeTrue();
        }

        await MakeLinkAsync(withGuest, by: robin.User);
        await MakeLinkAsync(both, by: robin.User);
        var revoked = await MakeLinkAsync(ended, by: robin.User);
        await UseDbAsync(db => db.LinkShares.Where(l => l.Id == revoked.Id).ExecuteUpdateAsync(set => set.SetProperty(l => l.RevokedAt, Time.GetUtcNow())));
        (await robin.User.Http.PostJsonAsync($"/api/pages/{trashed}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var theirs = (await robin.User.Http.GetFromJsonAsync<AccountDeletionPreview>("/api/account/deletion"))!;
        var administrator = await Jos.Http.GetAsync($"/api/admin/people/{robin.Id}/deletion");

        (theirs.Workspaces, theirs.Pages, theirs.SharedPages).ShouldBe((1, 5, 3));
        theirs.HandedOver.ShouldBe([new WorkspaceHandedOver(shared, "Shared", "Sam")]);
        (await administrator.Content.ReadAsStringAsync()).ShouldBe("""{"workspaces":1,"pages":5,"sharedPages":3,"handedOver":1}""");
        await ExpectAsync(Jos.Http.GetAsync($"/api/admin/people/{Guid.NewGuid()}/deletion"), HttpStatusCode.NotFound, "account_not_found");
        await ExpectAsync(Jos.Http.GetAsync("/api/admin/people/no-id/deletion"), HttpStatusCode.NotFound, "account_not_found");
    }

    /// <summary>A share or a link reaches everything below its page, but nothing in the trash.</summary>
    [Fact]
    public async Task The_question_counts_the_pages_below_a_shared_one()
    {
        var robin = await PersonAsync("Robin");
        var sam = await PersonAsync("Sam");
        var own = await WorkspaceAsync(robin.User, "Own");
        await PageInAsync(robin.User, own, "Private");
        var notebook = await PageInAsync(robin.User, own, "Notebook", folder: true);
        var section = await PageInAsync(robin.User, own, "Section", notebook, folder: true);
        await PageInAsync(robin.User, own, "Page", section);
        var trashed = await PageInAsync(robin.User, own, "Trashed", section, folder: true);
        await PageInAsync(robin.User, own, "Below the trashed one", trashed);
        var linked = await PageInAsync(robin.User, own, "Linked", folder: true);
        await PageInAsync(robin.User, own, "Below the linked one", linked);
        (await robin.User.Http.PostJsonAsync($"/api/pages/{trashed}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await robin.User.Http.PostJsonAsync($"/api/pages/{notebook}/shares", new { email = sam.Email, role = "viewer" })).IsSuccessStatusCode.ShouldBeTrue();
        await MakeLinkAsync(linked, by: robin.User);
        // Within the notebook, which is counted already.
        await MakeLinkAsync(section, by: robin.User);

        var open = (await Jos.Http.GetFromJsonAsync<PersonDeletionPreview>($"/api/admin/people/{robin.Id}/deletion"))!;
        await Jos.Http.PostJsonAsync($"/api/admin/people/{robin.Id}/block", new { });
        var blocked = (await Jos.Http.GetFromJsonAsync<PersonDeletionPreview>($"/api/admin/people/{robin.Id}/deletion"))!;

        (open.Pages, open.SharedPages).ShouldBe((8, 5));
        // The links of someone who is blocked open nothing.
        blocked.SharedPages.ShouldBe(3);
    }

    // ---- when it is refused ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_wrong_password_deletes_nothing_and_counts_toward_the_lockout()
    {
        var robin = await PersonAsync("Robin");

        await ExpectAsync(DeleteOwnAsync(robin.User, "wrong"), HttpStatusCode.BadRequest, "current_password_invalid");
        await ExpectAsync(DeleteOwnAsync(robin.User, null), HttpStatusCode.BadRequest, "current_password_invalid");
        for (var i = 0; i < 3; i++)
        {
            await DeleteOwnAsync(robin.User, "wrong");
        }

        // Locked: the right one is not even looked at, here or at the login.
        await ExpectAsync(DeleteOwnAsync(robin.User), HttpStatusCode.TooManyRequests, "login_locked");
        (await Factory.CreateClient().LoginAsync(robin.Email, AuthTestExtensions.Password)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await ExistsAsync(robin.Id)).ShouldBeTrue();
        (await robin.User.Http.GetStateAsync()).User.ShouldNotBeNull();
        (await AuditAsync("account_delete")).ShouldBe(Enumerable.Repeat((AuditEventTypes.AccountDeleteFailed, (Guid?)robin.Id, (string?)null, (Guid?)null, (Guid?)null), 5));
    }

    [Fact]
    public async Task Someone_without_a_password_asks_the_administrator()
    {
        var robin = await PersonAsync("Robin");
        await UseDbAsync(db => db.Users.Where(u => u.Id == robin.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, (string?)null).SetProperty(u => u.OidcIssuer, "https://id.example.com").SetProperty(u => u.OidcSubject, "robin")));

        await ExpectAsync(DeleteOwnAsync(robin.User), HttpStatusCode.Conflict, "password_not_set");
        (await DeleteAsync(robin.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ExistsAsync(robin.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task The_administrator_s_account_cannot_go_and_nobody_else_deletes_one_of_another()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);

        await ExpectAsync(DeleteOwnAsync(Jos), HttpStatusCode.Conflict, "account_is_admin");
        await ExpectAsync(DeleteAsync(Jos.UserId), HttpStatusCode.Conflict, "account_is_admin");
        (await DeleteAsync(Jos.UserId, robin.User)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await DeleteAsync(robin.Id, robin.User)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await robin.User.Http.GetAsync($"/api/admin/people/{Jos.UserId}/deletion")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await ExpectAsync(DeleteAsync(Guid.NewGuid()), HttpStatusCode.NotFound, "account_not_found");
        await ExpectAsync(Jos.Http.DeleteJsonAsync("/api/admin/people/no-id"), HttpStatusCode.NotFound, "account_not_found");

        (await UseDbAsync(db => db.Users.CountAsync())).ShouldBe(2);
        (await UseDbAsync(db => db.Workspaces.CountAsync())).ShouldBe(1);
    }

    [Theory]
    [InlineData("theirs in another workspace", true)]
    [InlineData("in a workspace that goes", true)]
    [InlineData("someone else's in a workspace that stays", false)]
    [InlineData("left behind", false)]
    public async Task An_import_at_work_holds_it_back(string which, bool refused)
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var own = await WorkspaceAsync(robin.User, "Own");
        var import = new ImportRun
        {
            WorkspaceId = which == "in a workspace that goes" ? own : WorkspaceId,
            UserId = which is "theirs in another workspace" or "left behind" ? robin.Id : Jos.UserId,
            SourceType = "joplin",
            FileName = "a.jex",
            State = ImportStates.Running,
            CreatedAt = Time.GetUtcNow(),
        };
        await UseDbAsync(db =>
        {
            db.Add(import);
            return db.SaveChangesAsync();
        });
        if (which != "left behind")
        {
            Factory.Services.GetRequiredService<ImportQueue>().Claim(import.Id);
        }

        var answer = await DeleteOwnAsync(robin.User);

        answer.StatusCode.ShouldBe(refused ? HttpStatusCode.Conflict : HttpStatusCode.NoContent);
        (await ExistsAsync(robin.Id)).ShouldBe(refused);
        (await UseDbAsync(db => db.Workspaces.AnyAsync(w => w.Id == own))).ShouldBe(refused);
        if (refused)
        {
            (await answer.ReadErrorAsync()).Code.ShouldBe("import_in_progress");
        }
    }

    [Fact]
    public async Task An_export_of_theirs_ends_before_they_delete_their_account_and_does_not_stop_the_administrator()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        using var export = Factory.Services.GetRequiredService<ExportSlots>().TryTake(robin.Id, WorkspaceId);

        await ExpectAsync(DeleteOwnAsync(robin.User), HttpStatusCode.Conflict, "export_in_progress");
        (await ExistsAsync(robin.Id)).ShouldBeTrue();

        (await DeleteAsync(robin.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ExistsAsync(robin.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task When_it_fails_at_the_very_end_nothing_has_changed()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var (own, shared) = (await WorkspaceAsync(robin.User, "Own"), await WorkspaceAsync(robin.User, "Shared"));
        await JoinAsync(shared, Jos.UserId, WorkspaceRole.Editor);
        await PageInAsync(robin.User, own, "Diary");
        var pages = await UseDbAsync(db => db.Pages.CountAsync());

        await Should.ThrowAsync<InvalidOperationException>(() => Factory.Services.GetRequiredService<AccountDeletion>().DeleteAsync(
            robin.Id,
            confirmed: null,
            (type, person, email, workspaceId) => type == AuditEventTypes.AccountDeleted
                ? throw new InvalidOperationException("The disk is full.")
                : new AuditEvent { OccurredAt = Time.GetUtcNow(), Type = type, UserId = person, WorkspaceId = workspaceId },
            default));

        (await robin.User.Http.GetStateAsync()).User.ShouldNotBeNull();
        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(pages);
        (await UseDbAsync(db => db.Workspaces.Where(w => w.OwnerId == robin.Id).CountAsync())).ShouldBe(2);
        (await AuditAsync("workspace_owner")).ShouldBeEmpty();
    }
}
