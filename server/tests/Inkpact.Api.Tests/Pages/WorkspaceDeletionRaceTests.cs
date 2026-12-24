using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.History;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Pages;

/// <summary>
/// A workspace that is deleted for good (run 2.9c) while something else is at work in it, in both orders. What a page goes through is
/// in <see cref="PageDeletionRaceTests"/>; here is what refers to the workspace itself. Whoever comes second waits for the first, and
/// none of it is an error or a deadlock.
/// </summary>
public class WorkspaceDeletionRaceTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly Hooks _hooks = new();
    private string _connectionString = "";
    private InkpactFactory _factory = null!;
    private SyncUser _owner = null!;
    private Guid _workspaceId;
    private Guid _page;

    private sealed class Hooks : ICompactionHooks
    {
        public Func<CompactionStage, Task>? OnStage { get; set; }

        public Task AfterStageAsync(Guid pageId, CompactionStage stage, CancellationToken cancellationToken) => OnStage?.Invoke(stage) ?? Task.CompletedTask;
    }

    public async Task InitializeAsync()
    {
        _connectionString = await postgres.CreateMigratedDatabaseAsync();
        _factory = new InkpactFactory(_connectionString, sidecar: true, compactionHooks: _hooks);
        _owner = await SyncUser.SetUpAdministratorAsync(_factory);
        await Service<YjsSidecar>().WaitUntilReadyAsync(new CancellationTokenSource(YjsSidecars.StartTimeout).Token);
        var made = await _owner.Http.PostJsonAsync("/api/workspaces", new { name = "Going" });
        _workspaceId = (await made.Content.ReadFromJsonAsync<WorkspaceSummary>())!.Id;
        var page = await _owner.Http.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = "Page" });
        _page = (await page.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private T Service<T>()
        where T : notnull => _factory.Services.GetRequiredService<T>();

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var db = new TestDbContextFactory(_connectionString).CreateDbContext();
        return await action(db);
    }

    private Task<HttpResponseMessage> DeleteAsync() => _owner.Http.DeleteJsonAsync($"/api/workspaces/{_workspaceId}", new { name = "Going" });

    /// <param name="refusedInsert">Entity Framework logs a row that the database refused for the workspace that is gone, before the app answers it with not found.</param>
    private async Task ShouldBeGoneAsync(bool refusedInsert = false)
    {
        (await UseDbAsync(db => db.Workspaces.CountAsync(w => w.Id == _workspaceId))).ShouldBe(0);
        (await UseDbAsync(db => db.Pages.CountAsync(p => p.WorkspaceId == _workspaceId))).ShouldBe(0);
        (await UseDbAsync(db => db.WorkspaceMembers.CountAsync(m => m.WorkspaceId == _workspaceId))).ShouldBe(0);
        _factory.Logs.WarningsAndErrors
            .Where(line => (line.Contains(" Inkpact.") && !line.Contains("SetupCode"))
                || (line.Contains(" Microsoft.EntityFrameworkCore") && !refusedInsert)
                || line.Contains("deadlock")).ShouldBeEmpty();
    }

    private async Task<SyncUser> MemberAsync(WorkspaceRole role)
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        await UseDbAsync(db =>
        {
            var user = new User { Email = email, DisplayName = "Robin", PasswordHash = Service<Inkpact.Api.Auth.IPasswordHasher>().Hash(AuthTestExtensions.Password), CreatedAt = DateTimeOffset.UtcNow };
            db.AddRange(user, new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = role, CreatedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });
        return await SyncUser.LogInAsync(_factory, email);
    }

    /// <summary>What <paramref name="second"/> answers when it waits for a deletion that has deleted everything and not committed.</summary>
    private async Task<T> AfterDeletionAsync<T>(Func<Task<T>> second)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        // The row for the security log is asked for after everything is gone and before the commit.
        var deleting = Task.Run(() => Service<WorkspaceDeletion>().DeleteAsync(
            _workspaceId,
            _owner.UserId,
            "Going",
            () =>
            {
                reached.SetResult();
                release.Wait(Patience).ShouldBeTrue();
                return new AuditEvent { OccurredAt = DateTimeOffset.UtcNow, Type = AuditEventTypes.WorkspaceDeleted };
            },
            default));
        await Task.WhenAny(reached.Task, deleting).WaitAsync(Patience);
        reached.Task.IsCompletedSuccessfully.ShouldBeTrue("the deletion ended early");
        var running = Task.Run(second);
        await LockWaits.UntilSomethingWaitsAsync(_connectionString, running);
        release.Set();
        (await deleting.WaitAsync(Patience)).ShouldBeNull();
        return await running.WaitAsync(Patience);
    }

    /// <summary>Deletes while <paramref name="first"/> has been written and not committed.</summary>
    private async Task DeleteDuringAsync(Func<InkpactDbContext, Task> first)
    {
        await using var db = new TestDbContextFactory(_connectionString).CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await first(db);
        var deleting = DeleteAsync();
        await LockWaits.UntilSomethingWaitsAsync(_connectionString, deleting);
        await transaction.CommitAsync();
        (await deleting.WaitAsync(Patience)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeGoneAsync();
    }

    // ---- the deletion comes first --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("page")]
    [InlineData("rename")]
    [InlineData("tag")]
    [InlineData("tag name")]
    [InlineData("trash")]
    [InlineData("invite")]
    [InlineData("share")]
    [InlineData("name")]
    [InlineData("role")]
    [InlineData("import")]
    [InlineData("owner")]
    [InlineData("remove")]
    [InlineData("again")]
    public async Task What_a_person_does_in_it_at_that_moment_finds_nothing(string what)
    {
        var robin = await MemberAsync(WorkspaceRole.Editor);
        var workspace = $"/api/workspaces/{_workspaceId}";
        var http = _owner.Http;
        await http.PostJsonAsync($"/api/pages/{_page}/tags", new { add = new[] { "home" } });
        var tag = await UseDbAsync(db => db.Tags.Where(t => t.WorkspaceId == _workspaceId).Select(t => t.Id).SingleAsync());
        var answer = await AfterDeletionAsync(() => what switch
        {
            "page" => http.PostJsonAsync($"{workspace}/pages", new { title = "New" }),
            "rename" => http.PatchJsonAsync($"/api/pages/{_page}", new { title = "Other" }),
            "tag" => http.PostJsonAsync($"/api/pages/{_page}/tags", new { add = new[] { "work" } }),
            "tag name" => http.PatchJsonAsync($"{workspace}/tags/{tag}", new { name = "house" }),
            "trash" => http.PostJsonAsync($"/api/pages/{_page}/trash", new { }),
            "invite" => http.PostJsonAsync($"{workspace}/invites", new { email = "kim@example.com", role = "editor" }),
            "share" => http.PostJsonAsync($"/api/pages/{_page}/links", new { role = "viewer" }),
            "name" => http.PatchJsonAsync(workspace, new { name = "Other" }),
            "role" => http.PatchJsonAsync($"{workspace}/members/{robin.UserId}", new { role = "viewer" }),
            "import" => ImportAsync(),
            "owner" => http.PostJsonAsync($"{workspace}/owner", new { userId = robin.UserId }),
            "remove" => http.DeleteJsonAsync($"{workspace}/members/{robin.UserId}"),
            _ => DeleteAsync(),
        });

        answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await ShouldBeGoneAsync(refusedInsert: what is "share" or "import" or "invite");
    }

    private async Task<HttpResponseMessage> ImportAsync()
    {
        var content = new ByteArrayContent([1, 2, 3]);
        content.Headers.ContentType = new("application/octet-stream");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/workspaces/{_workspaceId}/imports/joplin?name=a.jex") { Content = content };
        request.Headers.Add(Inkpact.Api.Auth.CsrfProtection.HeaderName, (await _owner.Http.GetStateAsync()).CsrfToken);
        return await _owner.Http.SendAsync(request);
    }

    [Fact]
    public async Task An_invite_that_is_taken_at_that_moment_is_no_longer_open()
    {
        var token = InviteEndpoints.NewToken(out var hash);
        var email = $"{Guid.NewGuid():N}@example.com";
        await UseDbAsync(db =>
        {
            db.AddRange(
                new User { Email = email, DisplayName = "Kim", PasswordHash = Service<Inkpact.Api.Auth.IPasswordHasher>().Hash(AuthTestExtensions.Password), CreatedAt = DateTimeOffset.UtcNow },
                Invite(hash, email));
            return db.SaveChangesAsync();
        });
        var kim = await SyncUser.LogInAsync(_factory, email);

        var answer = await AfterDeletionAsync(() => kim.Http.PostJsonAsync($"/api/invites/{token}/accept", new { }));

        answer.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await ShouldBeGoneAsync();
    }

    [Fact]
    public async Task Typing_is_answered_with_not_found_and_the_socket_goes_on()
    {
        await using var socket = await _owner.ConnectAsync();
        await socket.JoinAsync(_page);

        var answer = await AfterDeletionAsync(async () =>
        {
            await socket.SendUpdateAsync(_page, EditStreams.Get(12, 1)[0]);
            return await socket.ReceiveAsync(MessageType.Error);
        });

        (answer.PageId, answer.Code).ShouldBe((_page, SyncErrors.PageNotFound));
        await socket.ExpectSilenceAsync();
        await ShouldBeGoneAsync();
    }

    [Fact]
    public async Task A_version_and_a_compaction_find_no_page()
    {
        foreach (var update in EditStreams.Get(12, 1))
        {
            await Service<PageUpdateStore>().AppendAsync(_page, _owner.UserId, update, default);
        }

        var (captured, compacted) = await AfterDeletionAsync(async () =>
        {
            var capture = Service<HistoryCapture>().CaptureAsync(_page, default);
            return (await capture, await Service<Compactor>().CompactAsync(_page, default));
        });

        (captured, compacted).ShouldBe((HistoryCaptureOutcome.Gone, CompactionResult.NothingToDo));
        await ShouldBeGoneAsync();
    }

    // ---- the deletion comes second --------------------------------------------------------------------------------------------

    private WorkspaceInvite Invite(byte[] hash, string email) => new()
    {
        WorkspaceId = _workspaceId,
        Email = email,
        Role = WorkspaceRole.Editor,
        TokenHash = hash,
        CreatedById = _owner.UserId,
        CreatedAt = DateTimeOffset.UtcNow,
        ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
    };

    private AuditEvent Audit() => new() { OccurredAt = DateTimeOffset.UtcNow, Type = AuditEventTypes.MemberLeft, WorkspaceId = _workspaceId };

    /// <summary>
    /// A member who leaves, or takes an invite, holds that row and only then refers to the workspace. The deletion waits for the row
    /// without holding the workspace, or the two would wait for each other.
    /// </summary>
    [Theory]
    [InlineData("leaves")]
    [InlineData("accepts")]
    [InlineData("shares")]
    public async Task Someone_who_is_halfway_with_the_workspace_still_to_write_down_is_let_through(string what)
    {
        var robin = await MemberAsync(WorkspaceRole.Editor);
        InviteEndpoints.NewToken(out var hash);
        await UseDbAsync(db =>
        {
            db.Add(Invite(hash, "kim@example.com"));
            return db.SaveChangesAsync();
        });
        await using var db = new TestDbContextFactory(_connectionString).CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        _ = what switch
        {
            "leaves" => await db.WorkspaceMembers.Where(m => m.WorkspaceId == _workspaceId && m.UserId == robin.UserId).ExecuteDeleteAsync(),
            "accepts" => await db.WorkspaceInvites.Where(i => i.WorkspaceId == _workspaceId).ExecuteUpdateAsync(set => set.SetProperty(i => i.AcceptedAt, DateTimeOffset.UtcNow)),
            _ => await db.Database.ExecuteSqlAsync($"SELECT 1 FROM pages WHERE id = {_page} FOR KEY SHARE"),
        };

        var deleting = DeleteAsync();
        await LockWaits.UntilSomethingWaitsAsync(_connectionString, deleting);
        db.Add(Audit());
        await db.SaveChangesAsync().WaitAsync(Patience);
        await transaction.CommitAsync();

        (await deleting.WaitAsync(Patience)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        _factory.Logs.Entries.ShouldNotContain(entry => entry.Message.Contains("trying again"));
        await ShouldBeGoneAsync();
    }

    [Fact]
    public Task A_page_that_is_just_made_goes_with_it() => DeleteDuringAsync(async db =>
    {
        await TreeService.LockWorkspaceAsync(db, _workspaceId, default);
        db.Add(new Page { WorkspaceId = _workspaceId, Title = "New", SortKey = "b0", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task An_import_that_is_just_starting_keeps_the_workspace_with_all_of_its_pages()
    {
        var import = new ImportRun { WorkspaceId = _workspaceId, UserId = _owner.UserId, SourceType = "joplin", FileName = "a.jex", State = ImportStates.Queued, CreatedAt = DateTimeOffset.UtcNow };
        Service<Inkpact.Api.Import.ImportQueue>().Claim(import.Id);
        await using var db = new TestDbContextFactory(_connectionString).CreateDbContext();
        await using var starting = await db.Database.BeginTransactionAsync();
        db.Add(import);
        await db.SaveChangesAsync();

        var deleting = DeleteAsync();
        await LockWaits.UntilSomethingWaitsAsync(_connectionString, deleting);
        await starting.CommitAsync();

        var answer = await deleting.WaitAsync(Patience);
        answer.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await answer.ReadErrorAsync()).Code.ShouldBe("import_in_progress");
        (await UseDbAsync(d => d.Pages.CountAsync(p => p.WorkspaceId == _workspaceId))).ShouldBe(1);
        (await UseDbAsync(d => d.WorkspaceMembers.CountAsync(m => m.WorkspaceId == _workspaceId))).ShouldBe(1);
    }

    [Fact]
    public async Task It_waits_for_a_compaction()
    {
        foreach (var update in EditStreams.Get(12, 1))
        {
            await Service<PageUpdateStore>().AppendAsync(_page, _owner.UserId, update, default);
        }

        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _hooks.OnStage = at =>
        {
            if (at != CompactionStage.Merged)
            {
                return Task.CompletedTask;
            }

            reached.TrySetResult();
            return release.Task;
        };
        var compacting = Service<Compactor>().CompactAsync(_page, default);
        await reached.Task.WaitAsync(Patience);

        var deleting = DeleteAsync();
        await LockWaits.UntilSomethingWaitsAsync(_connectionString, deleting);
        release.SetResult();

        (await compacting.WaitAsync(Patience)).ShouldBe(CompactionResult.Compacted);
        (await deleting.WaitAsync(Patience)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeGoneAsync();
    }
}
