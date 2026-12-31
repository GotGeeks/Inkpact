using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Account;
using Inkpact.Api.Auth;
using Inkpact.Api.History;
using Inkpact.Api.Import;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Account;

/// <summary>
/// An account that is deleted for good (run 2.9c) while something else is at work with it, in both orders. Whoever comes second waits
/// for the first, and none of it is a server error or leaves someone without what is theirs.
/// </summary>
public class AccountDeletionRaceTests(PostgresFixture postgres) : LinkTestBase(postgres)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private T Service<T>()
        where T : notnull => Factory.Services.GetRequiredService<T>();

    private static async Task<Guid> WorkspaceAsync(SyncUser by, string name)
    {
        var response = await by.Http.PostJsonAsync("/api/workspaces", new { name });
        return (await response.Content.ReadFromJsonAsync<WorkspaceSummary>())!.Id;
    }

    private static WorkspaceMember Member(Guid workspaceId, Guid userId, WorkspaceRole role) =>
        new() { WorkspaceId = workspaceId, UserId = userId, Role = role, CreatedAt = DateTimeOffset.UtcNow };

    /// <summary>What <paramref name="second"/> answers when it waits for a deletion that has deleted everything and not committed.</summary>
    private async Task<T> AfterDeletionAsync<T>(Guid userId, Func<Task<T>> second)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        var deleting = Task.Run(() => Service<AccountDeletion>().DeleteAsync(
            userId,
            confirmed: null,
            (type, person, email, workspaceId) =>
            {
                if (type == AuditEventTypes.AccountDeleted)
                {
                    reached.TrySetResult();
                    release.Wait(Patience).ShouldBeTrue();
                }

                return new AuditEvent { OccurredAt = DateTimeOffset.UtcNow, Type = type, UserId = person, Email = email, WorkspaceId = workspaceId };
            },
            default));
        await Task.WhenAny(reached.Task, deleting).WaitAsync(Patience);
        reached.Task.IsCompletedSuccessfully.ShouldBeTrue("the deletion ended early");
        var running = Task.Run(second);
        await LockWaits.UntilSomethingWaitsAsync(Factory.ConnectionString, running);
        release.Set();
        (await deleting.WaitAsync(Patience)).ShouldBeNull();
        return await running.WaitAsync(Patience);
    }

    /// <summary>The administrator deletes the account while <paramref name="first"/> has been written and not committed.</summary>
    private Task<HttpResponseMessage> DeleteDuringAsync(Guid userId, Func<InkpactDbContext, Task> first) =>
        DeleteDuringAsync(() => Jos.Http.DeleteJsonAsync($"/api/admin/people/{userId}"), first);

    private async Task<HttpResponseMessage> DeleteDuringAsync(Func<Task<HttpResponseMessage>> delete, Func<InkpactDbContext, Task> first)
    {
        await using var db = new TestDbContextFactory(Factory.ConnectionString).CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await first(db);
        var deleting = delete();
        await LockWaits.UntilSomethingWaitsAsync(Factory.ConnectionString, deleting);
        await transaction.CommitAsync();
        return await deleting.WaitAsync(Patience);
    }

    private async Task ShouldBeGoneAsync(Guid userId)
    {
        (await UseDbAsync(db => db.Users.AnyAsync(u => u.Id == userId))).ShouldBeFalse();
        (await UseDbAsync(db => db.Workspaces.AnyAsync(w => w.OwnerId == userId))).ShouldBeFalse();
        // Entity Framework logs a row that the database refused, before the app answers it.
        Factory.Logs.WarningsAndErrors.Where(line => line.Contains("deadlock") || (line.Contains(" Inkpact.") && !line.Contains("SetupCode"))).ShouldBeEmpty();
    }

    // ---- the deletion comes first --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("login", HttpStatusCode.Unauthorized)]
    [InlineData("login, wrong password", HttpStatusCode.Unauthorized)]
    [InlineData("workspace", HttpStatusCode.Unauthorized)]
    [InlineData("name", HttpStatusCode.Unauthorized)]
    [InlineData("favorite", HttpStatusCode.Unauthorized)]
    [InlineData("rename", HttpStatusCode.Unauthorized)]
    [InlineData("import", HttpStatusCode.Unauthorized)]
    [InlineData("password", HttpStatusCode.BadRequest)]
    [InlineData("again", HttpStatusCode.Unauthorized)]
    [InlineData("by the administrator", HttpStatusCode.NotFound)]
    [InlineData("block", HttpStatusCode.NotFound)]
    [InlineData("sign out", HttpStatusCode.NotFound)]
    [InlineData("share", HttpStatusCode.NotFound)]
    [InlineData("other share", HttpStatusCode.NotFound)]
    [InlineData("owner", HttpStatusCode.NotFound)]
    [InlineData("role", HttpStatusCode.NotFound)]
    public async Task What_happens_with_it_at_that_moment_finds_no_account(string what, HttpStatusCode expected)
    {
        await WorkspaceAsync(Jos, "Second");
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        await WorkspaceAsync(robin.User, "Own");
        var http = robin.User.Http;
        if (what == "other share")
        {
            (await Jos.Http.PostJsonAsync($"/api/pages/{Child}/shares", new { email = robin.Email, role = "editor" })).IsSuccessStatusCode.ShouldBeTrue();
        }

        var answer = await AfterDeletionAsync(robin.Id, () => what switch
        {
            "login" => Factory.CreateClient().LoginAsync(robin.Email, AuthTestExtensions.Password),
            "login, wrong password" => Factory.CreateClient().LoginAsync(robin.Email, "wrong"),
            "workspace" => http.PostJsonAsync("/api/workspaces", new { name = "New" }),
            "name" => http.PatchJsonAsync("/api/account", new { displayName = "Other" }),
            "favorite" => http.PutJsonAsync($"/api/pages/{Child}/favorite", new { }),
            "rename" => http.PatchJsonAsync($"/api/pages/{Grandchild}", new { title = "New" }),
            "import" => ImportAsync(robin.User),
            "password" => http.PostJsonAsync("/api/account/password", new { currentPassword = AuthTestExtensions.Password, newPassword = "a whole new passphrase" }),
            "again" => http.PostJsonAsync("/api/account/delete", new { password = AuthTestExtensions.Password }),
            "by the administrator" => Jos.Http.DeleteJsonAsync($"/api/admin/people/{robin.Id}"),
            "block" => Jos.Http.PostJsonAsync($"/api/admin/people/{robin.Id}/block", new { }),
            "sign out" => Jos.Http.PostJsonAsync($"/api/admin/people/{robin.Id}/sign-out", new { }),
            "share" or "other share" => Jos.Http.PostJsonAsync($"/api/pages/{Child}/shares", new { email = robin.Email, role = "viewer" }),
            "owner" => Jos.Http.PostJsonAsync($"/api/workspaces/{WorkspaceId}/owner", new { userId = robin.Id }),
            _ => Jos.Http.PatchJsonAsync($"/api/workspaces/{WorkspaceId}/members/{robin.Id}", new { role = "viewer" }),
        });

        answer.StatusCode.ShouldBe(expected);
        await ShouldBeGoneAsync(robin.Id);
        (await UseDbAsync(db => db.Workspaces.Where(w => w.Id == WorkspaceId).Select(w => w.OwnerId).SingleAsync())).ShouldBe(Jos.UserId);
    }

    private async Task<HttpResponseMessage> ImportAsync(SyncUser by)
    {
        var content = new ByteArrayContent([1, 2, 3]);
        content.Headers.ContentType = new("application/octet-stream");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/workspaces/{WorkspaceId}/imports/joplin?name=a.jex") { Content = content };
        request.Headers.Add(Inkpact.Api.Auth.CsrfProtection.HeaderName, (await by.Http.GetStateAsync()).CsrfToken);
        return await by.Http.SendAsync(request);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Typing_is_not_stored_and_the_socket_closes(bool inTheirOwn)
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var page = Grandchild;
        if (inTheirOwn)
        {
            var own = await WorkspaceAsync(robin.User, "Own");
            var made = await robin.User.Http.PostJsonAsync($"/api/workspaces/{own}/pages", new { title = "Diary" });
            page = (await made.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
        }

        await using var socket = await robin.User.ConnectAsync();
        await socket.JoinAsync(page);

        await AfterDeletionAsync(robin.Id, async () =>
        {
            await socket.SendUpdateAsync(page, EditStreams.Get(12, 1)[0]);
            // It has been told that the page is not there, or was closed before that.
            await socket.ExpectCloseAsync();
            return 0;
        });

        (await UseDbAsync(db => db.PageUpdates.CountAsync(u => u.PageId == page))).ShouldBe(0);
        await ShouldBeGoneAsync(robin.Id);
    }

    /// <summary>Two at once would clear their names from the same pages, each in its own order.</summary>
    [Fact]
    public async Task Another_account_waits_for_its_turn()
    {
        var robin = await PersonAsync("Robin");
        var sam = await PersonAsync("Sam");

        var answer = await AfterDeletionAsync(robin.Id, () => Jos.Http.DeleteJsonAsync($"/api/admin/people/{sam.Id}"));

        answer.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeGoneAsync(robin.Id);
        await ShouldBeGoneAsync(sam.Id);
    }

    // ---- the deletion comes second --------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_workspace_that_is_just_made_goes_with_it()
    {
        var robin = await PersonAsync("Robin");

        var answer = await DeleteDuringAsync(robin.Id, async db =>
        {
            var made = new Workspace { Name = "New", OwnerId = robin.Id, CreatedAt = DateTimeOffset.UtcNow };
            db.AddRange(made, Member(made.Id, robin.Id, WorkspaceRole.Owner));
            await db.SaveChangesAsync();
        });

        answer.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeGoneAsync(robin.Id);
    }

    [Fact]
    public async Task A_workspace_that_someone_just_joined_is_theirs()
    {
        var robin = await PersonAsync("Robin");
        var sam = await PersonAsync("Sam");
        var own = await WorkspaceAsync(robin.User, "Own");

        var answer = await DeleteDuringAsync(robin.Id, async db =>
        {
            db.Add(Member(own, sam.Id, WorkspaceRole.Viewer));
            await db.SaveChangesAsync();
        });

        answer.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await UseDbAsync(db => db.Workspaces.Where(w => w.Id == own).Select(w => w.OwnerId).SingleAsync())).ShouldBe(sam.Id);
        await ShouldBeGoneAsync(robin.Id);
    }

    [Fact]
    public async Task A_workspace_that_is_just_handed_to_them_goes_to_the_next_one()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);

        var answer = await DeleteDuringAsync(robin.Id, async db =>
        {
            await TreeService.HoldWorkspaceAsync(db, WorkspaceId, default);
            var members = db.WorkspaceMembers.Where(m => m.WorkspaceId == WorkspaceId);
            await members.Where(m => m.UserId == Jos.UserId).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Editor));
            await members.Where(m => m.UserId == robin.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Owner));
            await db.Workspaces.Where(w => w.Id == WorkspaceId).ExecuteUpdateAsync(set => set.SetProperty(w => w.OwnerId, robin.Id));
        });

        answer.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await UseDbAsync(db => db.Workspaces.Where(w => w.Id == WorkspaceId).Select(w => w.OwnerId).SingleAsync())).ShouldBe(Jos.UserId);
        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(4);
        await ShouldBeGoneAsync(robin.Id);
    }

    [Fact]
    public async Task An_edit_that_is_just_stored_is_known_to_be_nobody_s()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);

        var answer = await DeleteDuringAsync(robin.Id, async db =>
        {
            db.Add(new PageUpdate { PageId = Grandchild, UserId = robin.Id, Data = [0, 0], CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });

        answer.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var update = await UseDbAsync(db => db.PageUpdates.SingleAsync(u => u.PageId == Grandchild));
        update.UserId.ShouldBeNull();
        (await UseDbAsync(db => db.PageHistoryStates.SingleAsync(s => s.PageId == Grandchild))).DeletedAuthorSeq.ShouldBe(update.Seq);
        await ShouldBeGoneAsync(robin.Id);
    }

    /// <summary>A version that is being made or removed can take the name of any of these to another row.</summary>
    [Theory]
    [InlineData("update")]
    [InlineData("archived update")]
    [InlineData("title")]
    [InlineData("version")]
    public async Task It_waits_for_the_history_that_is_at_work_where_it_can_name_them(string by)
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var now = DateTimeOffset.UtcNow;
        await UseDbAsync(db =>
        {
            var version = new PageVersion(Grandchild, [0, 0], "Child", "", now, null, PageVersionKind.Automatic);
            db.AddRange(by switch
            {
                "update" => [new PageUpdate { PageId = Grandchild, UserId = robin.Id, Data = [0, 0], CreatedAt = now }],
                "archived update" => [new ArchivedPageUpdate { Seq = 1, PageId = Grandchild, UserId = robin.Id, Data = [0, 0], CreatedAt = now, ArchivedAt = now }],
                "title" => [new PageTitleChange { PageId = Grandchild, Title = "New", PageVersion = 1, ChangedAt = now, ChangedBy = robin.Id }],
                _ => new object[] { version, new PageVersionAuthor { VersionId = version.Id, UserId = robin.Id } },
            });
            return db.SaveChangesAsync();
        });

        var answer = await DeleteDuringAsync(robin.Id, db => WorkspaceHistoryLock.TakeAsync(db, WorkspaceId, default));

        answer.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeGoneAsync(robin.Id);
    }

    /// <summary>Noting that a capture failed makes the page's row without the history's lock.</summary>
    [Fact]
    public async Task A_history_row_that_is_made_at_that_moment_keeps_what_it_says()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        await UseDbAsync(db =>
        {
            db.Add(new PageUpdate { PageId = Grandchild, UserId = robin.Id, Data = [0, 0], CreatedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });

        var answer = await DeleteDuringAsync(robin.Id, db =>
        {
            db.Add(new PageHistoryState { PageId = Grandchild, AuthorsMissing = true });
            return db.SaveChangesAsync();
        });

        answer.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var state = await UseDbAsync(db => db.PageHistoryStates.SingleAsync(s => s.PageId == Grandchild));
        state.AuthorsMissing.ShouldBeTrue();
        state.DeletedAuthorSeq.ShouldNotBeNull();
        await ShouldBeGoneAsync(robin.Id);
    }

    [Fact]
    public async Task A_password_that_is_just_changed_elsewhere_is_not_theirs_any_more()
    {
        var robin = await PersonAsync("Robin");

        var answer = await DeleteDuringAsync(
            () => robin.User.Http.PostJsonAsync("/api/account/delete", new { password = AuthTestExtensions.Password }),
            db => db.Users.Where(u => u.Id == robin.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, new Argon2PasswordHasher().Hash("a whole new passphrase"))));

        answer.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await answer.ReadErrorAsync()).Code.ShouldBe("current_password_invalid");
        (await UseDbAsync(db => db.Users.AnyAsync(u => u.Id == robin.Id))).ShouldBeTrue();
    }

    [Fact]
    public async Task An_import_that_is_just_starting_keeps_the_account_with_all_of_its_pages()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var own = await WorkspaceAsync(robin.User, "Own");
        await robin.User.Http.PostJsonAsync($"/api/workspaces/{own}/pages", new { title = "Diary" });
        var import = new ImportRun { WorkspaceId = WorkspaceId, UserId = robin.Id, SourceType = "joplin", FileName = "a.jex", State = ImportStates.Queued, CreatedAt = DateTimeOffset.UtcNow };
        Service<ImportQueue>().Claim(import.Id);

        var answer = await DeleteDuringAsync(robin.Id, db =>
        {
            db.Add(import);
            return db.SaveChangesAsync();
        });

        answer.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await answer.ReadErrorAsync()).Code.ShouldBe("import_in_progress");
        (await UseDbAsync(db => db.Pages.CountAsync(p => p.WorkspaceId == own))).ShouldBe(1);
        (await robin.User.Http.GetStateAsync()).User.ShouldNotBeNull();
    }

    [Fact]
    public async Task Two_people_who_share_their_workspaces_and_go_at_once_leave_none_without_an_owner()
    {
        var people = new[] { await PersonAsync("Robin"), await PersonAsync("Sam"), await PersonAsync("Kim") };
        foreach (var person in people)
        {
            var workspace = await WorkspaceAsync(person.User, $"Of {person.Email}");
            await UseDbAsync(db =>
            {
                db.AddRange(people.Where(p => p != person).Select(p => Member(workspace, p.Id, WorkspaceRole.Editor)));
                return db.SaveChangesAsync();
            });
        }

        var answers = await Task.WhenAll(people.Take(2).Select(p => p.User.Http.PostJsonAsync("/api/account/delete", new { password = AuthTestExtensions.Password })));

        answers.ShouldAllBe(a => a.StatusCode == HttpStatusCode.NoContent);
        (await UseDbAsync(db => db.Workspaces.Where(w => w.Id != WorkspaceId).Select(w => w.OwnerId).ToListAsync())).ShouldBe(Enumerable.Repeat(people[2].Id, 3));
        (await UseDbAsync(db => db.WorkspaceMembers.CountAsync(m => m.WorkspaceId != WorkspaceId && m.Role == WorkspaceRole.Owner))).ShouldBe(3);
    }
}
