using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.History;
using Inkpact.Api.Links;
using Inkpact.Api.Pages;
using Inkpact.Api.Auth;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Links;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Inkpact.Api.Tests.Pages;

/// <summary>
/// A page that is deleted for good (run 2.9b) while something else is at work on it, in both orders: whoever comes second waits for
/// the first and then finds the page as that one left it. Nothing is half done, nothing of a deleted page comes back, and what finds
/// its page gone does not call that an error.
/// </summary>
public class PageDeletionRaceTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly Hooks _hooks = new();
    private string _connectionString = "";
    private InkpactFactory _factory = null!;
    private SyncUser _owner = null!;
    private Guid _workspaceId;
    private Guid _notebook;
    private Guid _page;
    private Guid _kept;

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
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        _notebook = await PageAsync(null, "Notebook");
        _page = await PageAsync(_notebook, "Page");
        _kept = await PageAsync(null, "Kept");
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private T Service<T>()
        where T : notnull => _factory.Services.GetRequiredService<T>();

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private async Task<Guid> PageAsync(Guid? parentId, string title)
    {
        var response = await _owner.Http.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title, parentId });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
    }

    private async Task WriteAsync(Guid pageId)
    {
        foreach (var update in EditStreams.Get(12, 1))
        {
            await Service<PageUpdateStore>().AppendAsync(pageId, _owner.UserId, update, default);
        }
    }

    private async Task TrashAsync(Guid pageId) =>
        (await _owner.Http.PostJsonAsync($"/api/pages/{pageId}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);

    private Task<HttpResponseMessage> DeleteAsync(Guid pageId) => _owner.Http.DeleteJsonAsync($"/api/pages/{pageId}");

    private Task<int> LeftOfAsync(Guid pageId) => UseDbAsync(async db =>
        await db.Pages.CountAsync(p => p.Id == pageId) + await db.PageUpdates.CountAsync(u => u.PageId == pageId)
        + await db.ArchivedPageUpdates.CountAsync(u => u.PageId == pageId) + await db.PageSnapshots.CountAsync(s => s.PageId == pageId)
        + await db.PageVersions.CountAsync(v => v.PageId == pageId) + await db.PageLinks.CountAsync(l => l.SourcePageId == pageId));

    private void ShouldHaveLoggedNothingWrong() =>
        _factory.Logs.WarningsAndErrors.Where(line => (line.Contains(" Inkpact.") && !line.Contains("SetupCode")) || line.Contains(" Microsoft.EntityFrameworkCore")).ShouldBeEmpty();

    /// <summary>Waits until something in this test's database waits for a lock: the second of the two has got as far as it can.</summary>
    private async Task UntilSomethingWaitsAsync(Task second)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var waiting = new NpgsqlCommand(
            "select exists (select 1 from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock')", connection);
        var deadline = DateTime.UtcNow + Patience;
        while (!(bool)(await waiting.ExecuteScalarAsync())!)
        {
            second.IsCompleted.ShouldBeFalse("it did not wait");
            DateTime.UtcNow.ShouldBeLessThan(deadline, "nothing waits for a lock");
            await Task.Delay(10);
        }
    }

    /// <summary>A deletion that has deleted everything and not committed. <c>Finish</c> lets it commit and gives its answer.</summary>
    private async Task<Func<Task<TreeResult<int>>>> HeldDeletionAsync(Guid pageId)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        // The row for the security log is asked for after the pages are gone and before the commit.
        var deleting = Task.Run(() => Service<PageDeletion>().DeletePageAsync(
            pageId,
            id =>
            {
                reached.SetResult();
                release.Wait(Patience).ShouldBeTrue();
                return new AuditEvent { OccurredAt = DateTimeOffset.UtcNow, Type = AuditEventTypes.PagesDeleted, WorkspaceId = id };
            },
            default));
        await Task.WhenAny(reached.Task, deleting).WaitAsync(Patience);
        reached.Task.IsCompletedSuccessfully.ShouldBeTrue("the deletion ended early");
        return () =>
        {
            release.Set();
            return deleting.WaitAsync(Patience);
        };
    }

    private async Task<T> AfterDeletionAsync<T>(Guid pageId, Func<Task<T>> second, int pages = 1)
    {
        var finish = await HeldDeletionAsync(pageId);
        var running = Task.Run(second);
        await UntilSomethingWaitsAsync(running);
        (await finish()).Value.ShouldBe(pages);
        return await running.WaitAsync(Patience);
    }

    // ---- compaction ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(CompactionStage.Locked)]
    [InlineData(CompactionStage.Merged)]
    [InlineData(CompactionStage.LinksWritten)]
    public async Task A_deletion_waits_for_a_compaction_and_leaves_nothing_of_what_it_wrote(CompactionStage stage)
    {
        await WriteAsync(_page);
        await TrashAsync(_page);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _hooks.OnStage = at =>
        {
            if (at != stage)
            {
                return Task.CompletedTask;
            }

            reached.TrySetResult();
            return release.Task;
        };
        var compacting = Service<Compactor>().CompactAsync(_page, default);
        await reached.Task.WaitAsync(Patience);

        var deleting = DeleteAsync(_page);
        await UntilSomethingWaitsAsync(deleting);
        release.SetResult();

        (await compacting.WaitAsync(Patience)).ShouldBe(CompactionResult.Compacted);
        (await deleting.WaitAsync(Patience)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LeftOfAsync(_page)).ShouldBe(0);
        ShouldHaveLoggedNothingWrong();
    }

    [Fact]
    public async Task A_compaction_that_comes_second_finds_nothing_to_do()
    {
        await WriteAsync(_page);
        await TrashAsync(_page);

        (await AfterDeletionAsync(_page, () => Service<Compactor>().CompactAsync(_page, default))).ShouldBe(CompactionResult.NothingToDo);

        (await LeftOfAsync(_page)).ShouldBe(0);
        ShouldHaveLoggedNothingWrong();
    }

    /// <summary>What a compaction holds of the page keeps it from being deleted, and from nothing else a person does.</summary>
    [Fact]
    public async Task A_page_that_is_being_compacted_can_be_tagged_renamed_and_moved()
    {
        await WriteAsync(_page);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _hooks.OnStage = at =>
        {
            if (at == CompactionStage.Merged)
            {
                reached.TrySetResult();
                return release.Task;
            }

            return Task.CompletedTask;
        };
        var compacting = Service<Compactor>().CompactAsync(_page, default);
        await reached.Task.WaitAsync(Patience);

        try
        {
            var tenSeconds = TimeSpan.FromSeconds(10);
            (await _owner.Http.PostJsonAsync($"/api/pages/{_page}/tags", new { add = new[] { "work" } }).WaitAsync(tenSeconds)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await _owner.Http.PatchJsonAsync($"/api/pages/{_page}", new { title = "Other" }).WaitAsync(tenSeconds)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await _owner.Http.PostJsonAsync($"/api/pages/{_page}/move", new { parentId = _kept }).WaitAsync(tenSeconds)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally
        {
            release.SetResult();
        }

        (await compacting.WaitAsync(Patience)).ShouldBe(CompactionResult.Compacted);
    }

    // ---- an update from a socket ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_update_that_waits_for_the_deletion_is_refused_and_not_stored()
    {
        await using var socket = await _owner.ConnectAsync();
        await socket.JoinAsync(_page);
        await TrashAsync(_page);
        var finish = await HeldDeletionAsync(_page);

        await socket.SendUpdateAsync(_page, EditStreams.Get(12, 1)[0]);
        var answer = socket.ReceiveAsync(MessageType.Error);
        await UntilSomethingWaitsAsync(answer);
        (await finish()).Value.ShouldBe(1);

        ((await answer).PageId, (await answer).Code).ShouldBe((_page, SyncErrors.PageNotFound));
        // Told once, by the update or by the deletion, and the socket goes on.
        await socket.ExpectSilenceAsync();
        (await LeftOfAsync(_page)).ShouldBe(0);
        ShouldHaveLoggedNothingWrong();
    }

    [Fact]
    public async Task An_update_that_is_being_stored_goes_first_and_then_goes_with_the_page()
    {
        await TrashAsync(_page);
        await using var db = new TestDbContextFactory(_connectionString).CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        // What an append does, not committed yet.
        await db.Database.ExecuteSqlAsync($"INSERT INTO page_updates (page_id, data, created_at) SELECT id, {new byte[] { 0, 0 }}, now() FROM pages WHERE id = {_page} FOR KEY SHARE");

        var deleting = DeleteAsync(_page);
        await UntilSomethingWaitsAsync(deleting);
        await transaction.CommitAsync();

        (await deleting.WaitAsync(Patience)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LeftOfAsync(_page)).ShouldBe(0);
    }

    // ---- the history and the links ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_version_is_not_made_of_a_page_that_was_deleted_meanwhile()
    {
        await WriteAsync(_page);
        await TrashAsync(_page);

        (await AfterDeletionAsync(_page, () => Service<HistoryCapture>().CaptureAsync(_page, default))).ShouldBe(HistoryCaptureOutcome.Gone);

        (await LeftOfAsync(_page)).ShouldBe(0);
        ShouldHaveLoggedNothingWrong();
    }

    [Fact]
    public async Task The_link_index_passes_over_a_page_that_was_deleted_meanwhile()
    {
        // As a page from before the index: compacted, with a link that is not in it.
        var codec = Service<YjsSidecar>();
        var merged = await codec.CompactAsync([await codec.BuildAsync(LinkIndexTests.Document(LinkIndexTests.PageAddresses([_kept])), default)], default);
        await UseDbAsync(db =>
        {
            db.PageSnapshots.Add(new PageSnapshot
            {
                PageId = _page,
                State = merged.State,
                StateVector = merged.StateVector,
                Watermark = 1,
                Version = 1,
                UpdateCount = 1,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
            return db.SaveChangesAsync();
        });
        await TrashAsync(_page);
        // The one page left to index: it has no updates, which are the compactor's to index.
        await UseDbAsync(db => db.Pages.ExecuteUpdateAsync(set => set.SetProperty(p => p.LinksIndexed, p => p.Id == _page ? 0 : LinkIndex.Version)));

        var pass = await AfterDeletionAsync(_page, () => _factory.Services.GetServices<IHostedService>().OfType<LinkBackfill>().Single().RunPassAsync(default));

        pass.Failed.ShouldBe(0);
        (await LeftOfAsync(_page)).ShouldBe(0);
        ShouldHaveLoggedNothingWrong();
    }

    /// <summary>
    /// The policy is on the workspace's row. Were the history's lock taken first, a deletion (the row, then the history) and a change
    /// of the policy (the history, then the row) would each wait for the other.
    /// </summary>
    [Fact]
    public async Task Changing_how_long_the_history_is_kept_takes_the_workspace_before_the_history()
    {
        await using var history = new TestDbContextFactory(_connectionString).CreateDbContext();
        await using var held = await history.Database.BeginTransactionAsync();
        await WorkspaceHistoryLock.TakeAsync(history, _workspaceId, default);

        var policy = await _owner.Http.GetStringAsync($"/api/workspaces/{_workspaceId}/history-policy");
        var changing = _owner.Http.PutJsonAsync($"/api/workspaces/{_workspaceId}/history-policy", System.Text.Json.JsonDocument.Parse(policy).RootElement);
        await UntilSomethingWaitsAsync(changing);

        await using (var probe = new TestDbContextFactory(_connectionString).CreateDbContext())
        await using (await probe.Database.BeginTransactionAsync())
        {
            var refused = await Should.ThrowAsync<PostgresException>(() => probe.Database.ExecuteSqlAsync($"SELECT 1 FROM workspaces WHERE id = {_workspaceId} FOR UPDATE NOWAIT"));
            refused.SqlState.ShouldBe(PostgresErrorCodes.LockNotAvailable);
        }

        await held.CommitAsync();
        (await changing.WaitAsync(Patience)).IsSuccessStatusCode.ShouldBeTrue();
    }

    // ---- the tree -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_restore_that_comes_second_finds_no_page_and_one_that_comes_first_keeps_it()
    {
        await TrashAsync(_notebook);
        var late = await AfterDeletionAsync(_notebook, () => _owner.Http.PostJsonAsync($"/api/pages/{_notebook}/restore", new { }), pages: 2);
        late.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await TrashAsync(_kept);
        await using (var db = new TestDbContextFactory(_connectionString).CreateDbContext())
        await using (var restore = await db.Database.BeginTransactionAsync())
        {
            // What a restore does, not committed yet.
            await db.Workspaces.Where(w => w.Id == _workspaceId).ExecuteUpdateAsync(set => set.SetProperty(w => w.TreeVersion, w => w.TreeVersion + 1));
            await db.Pages.Where(p => p.Id == _kept).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, (DateTimeOffset?)null));
            var deleting = DeleteAsync(_kept);
            await UntilSomethingWaitsAsync(deleting);
            await restore.CommitAsync();

            var answer = await deleting.WaitAsync(Patience);
            answer.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await answer.ReadErrorAsync()).Code.ShouldBe("page_not_in_trash");
        }

        (await UseDbAsync(db => db.Pages.Select(p => p.Id).ToListAsync())).ShouldBe([_kept]);
    }

    [Fact]
    public async Task A_page_moved_out_first_stays_and_one_moved_in_later_is_refused()
    {
        var third = await PageAsync(null, "Third");
        // Out of the notebook just before the notebook goes: it is chosen under the lock, so not from what the trash looked like before.
        await using (var db = new TestDbContextFactory(_connectionString).CreateDbContext())
        await using (var move = await db.Database.BeginTransactionAsync())
        {
            await db.Workspaces.Where(w => w.Id == _workspaceId).ExecuteUpdateAsync(set => set.SetProperty(w => w.TreeVersion, w => w.TreeVersion + 1));
            await db.Pages.Where(p => p.Id == _page).ExecuteUpdateAsync(set => set.SetProperty(p => p.ParentId, (Guid?)null).SetProperty(p => p.SortKey, "b0"));
            await db.Pages.Where(p => p.Id == _notebook).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow));
            var deleting = DeleteAsync(_notebook);
            await UntilSomethingWaitsAsync(deleting);
            await move.CommitAsync();
            (await (await deleting.WaitAsync(Patience)).Content.ReadFromJsonAsync<DeletedPages>())!.Deleted.ShouldBe(1);
        }

        await TrashAsync(_kept);
        var moved = await AfterDeletionAsync(_kept, () => _owner.Http.PostJsonAsync($"/api/pages/{third}/move", new { parentId = _kept }));
        ((int)moved.StatusCode).ShouldBeInRange(400, 499);

        (await UseDbAsync(db => db.Pages.Select(p => p.Id).Order().ToListAsync())).ShouldBe(new[] { _page, third }.Order());
    }

    // ---- everything else that is written for a page -----------------------------------------------------------------------------

    /// <summary>The body of an upload that is on its way until the test says that the rest may come.</summary>
    private sealed class SlowBody(Task rest) : HttpContent
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(new byte[1024]);
            await stream.FlushAsync();
            Started.TrySetResult();
            await rest;
            await stream.WriteAsync(new byte[1024]);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task A_file_that_arrives_for_a_page_that_was_deleted_meanwhile_is_answered_with_not_found()
    {
        var rest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new SlowBody(rest.Task);
        body.Headers.ContentType = MediaTypeHeaderValue.Parse("application/octet-stream");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/pages/{_page}/attachments?name=a.bin") { Content = body };
        request.Headers.Add(CsrfProtection.HeaderName, (await _owner.Http.GetStateAsync()).CsrfToken);
        var uploading = _owner.Http.SendAsync(request);
        await body.Started.Task.WaitAsync(Patience);

        await TrashAsync(_page);
        (await DeleteAsync(_page)).StatusCode.ShouldBe(HttpStatusCode.OK);
        rest.SetResult();

        var answer = await uploading.WaitAsync(Patience);
        (answer.StatusCode, (await answer.ReadErrorAsync()).Code).ShouldBe((HttpStatusCode.NotFound, "not_found"));
        (await UseDbAsync(db => db.Attachments.CountAsync())).ShouldBe(0);
    }

    // ---- a deadlock --------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A job that holds something of a page and then wants the page, which the deletion has, while the deletion wants what the job holds.
    /// The database ends one of the two; when that is the deletion, it starts again.
    /// </summary>
    [Fact]
    public async Task A_deletion_that_the_database_ends_for_a_deadlock_tries_again()
    {
        await WriteAsync(_page);
        await TrashAsync(_page);
        await using var db = new TestDbContextFactory(_connectionString).CreateDbContext();
        await using var job = await db.Database.BeginTransactionAsync();
        // The one that has waited for deadlock_timeout first is the one that ends: not this one.
        await db.Database.ExecuteSqlAsync($"SET LOCAL deadlock_timeout = '30s'");
        await db.Database.ExecuteSqlAsync($"UPDATE page_updates SET created_at = created_at WHERE page_id = {_page}");

        var deleting = DeleteAsync(_page);
        await UntilSomethingWaitsAsync(deleting);
        (await db.Database.ExecuteSqlAsync($"UPDATE pages SET links_indexed = links_indexed WHERE id = {_page}").WaitAsync(Patience)).ShouldBe(1);
        await job.CommitAsync();

        (await deleting.WaitAsync(Patience)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LeftOfAsync(_page)).ShouldBe(0);
        _factory.Logs.Entries.ShouldContain(e => e.Message.Contains("met another job on the same pages"));
        (await UseDbAsync(db => db.AuditEvents.CountAsync(e => e.Type == AuditEventTypes.PagesDeleted))).ShouldBe(1);
    }
}
