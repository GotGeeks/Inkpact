using System.Text.Json;
using Inkpact.Api.Attachments;
using Inkpact.Api.Auth;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.History;
using Inkpact.Api.Pages;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Inkpact.Api.Tests.Attachments;

/// <summary>The running app with the real sidecar, and pages whose content is a list of pictures: what the tests of the files in use share (run 2.9b).</summary>
public abstract class FilesInUseHarness(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    protected static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    protected MutableTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    protected string ConnectionString { get; private set; } = "";

    protected InkpactFactory Factory { get; private set; } = null!;

    protected Guid WorkspaceId { get; private set; }

    protected Guid UserId { get; private set; }

    public async Task InitializeAsync()
    {
        ConnectionString = await postgres.CreateMigratedDatabaseAsync();
        Factory = new InkpactFactory(ConnectionString, time: Clock, sidecar: true);
        UserId = (await SyncUser.SetUpAdministratorAsync(Factory)).UserId;
        await Service<YjsSidecar>().WaitUntilReadyAsync(new CancellationTokenSource(YjsSidecars.StartTimeout).Token);
        WorkspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
    }

    public async Task DisposeAsync() => await Factory.DisposeAsync();

    protected T Service<T>()
        where T : notnull => Factory.Services.GetRequiredService<T>();

    protected async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    protected Task<Guid> PageAsync(Guid? parentId = null, Guid? workspaceId = null) => UseDbAsync(async db =>
    {
        var now = Clock.GetUtcNow();
        var page = new Page
        {
            WorkspaceId = workspaceId ?? WorkspaceId,
            ParentId = parentId,
            Title = "P",
            SortKey = $"a{Guid.NewGuid():N}",
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Pages.Add(page);
        await db.SaveChangesAsync();
        return page.Id;
    });

    protected Task<Guid> OtherWorkspaceAsync() => UseDbAsync(async db =>
    {
        var workspace = new Workspace { Name = "Other", OwnerId = UserId, CreatedAt = Clock.GetUtcNow() };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();
        return workspace.Id;
    });

    /// <summary>A file added to the page, which its content does not name yet.</summary>
    protected Task<Guid> FileAsync(Guid pageId, string? externalId = null, Guid? adoptedFrom = null) => UseDbAsync(async db =>
    {
        var file = new Attachment
        {
            PageId = pageId,
            FileName = "p.png",
            ContentType = "image/png",
            Size = 3,
            Sha256 = new string('a', 64),
            CreatedAt = Clock.GetUtcNow(),
            ExternalSourceType = externalId is null ? null : "joplin",
            ExternalId = externalId,
            AdoptedFromId = adoptedFrom,
        };
        db.Attachments.Add(file);
        await db.SaveChangesAsync();
        return file.Id;
    });

    /// <summary>Edits the page until these pictures are all it has. Not compacted.</summary>
    protected async Task ShowAsync(Guid pageId, params Guid[] files)
    {
        object paragraph = new { type = "paragraph" };
        var pictures = files.Select(id => (object)new { type = "image", attrs = new { attachmentId = id, alt = "" } });
        var json = JsonSerializer.SerializeToUtf8Bytes(new { type = "doc", content = new[] { paragraph }.Concat(pictures) });
        var store = Service<PageUpdateStore>();
        var content = await store.LoadAsync(pageId, default);
        var update = content.Inputs.Count == 0
            ? await Service<IYjsCodec>().BuildAsync(json, default)
            : (await Service<IYjsCodec>().ReplaceAsync(content.Inputs, json, default)).Update;
        await store.AppendAsync(pageId, UserId, update, default);
    }

    protected async Task CompactAsync(Guid pageId) =>
        (await Service<Compactor>().CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);

    protected async Task ShowCompactedAsync(Guid pageId, params Guid[] files)
    {
        await ShowAsync(pageId, files);
        await CompactAsync(pageId);
    }

    protected async Task CaptureAsync(Guid pageId) =>
        (await Service<HistoryCapture>().CaptureAsync(pageId, default)).ShouldBe(HistoryCaptureOutcome.Captured);

    /// <summary>The daily look, so many days later. How many files went.</summary>
    protected Task<int> LookAsync(double daysLater = 0)
    {
        // In whole seconds: 10, 19.9 and 0.1 days are together a fraction less than 30.
        Clock.Advance(TimeSpan.FromSeconds(Math.Round(daysLater * 86_400)));
        return Service<UnusedAttachments>().RunRoundAsync(default);
    }

    protected Task<Attachment?> RowAsync(Guid file) => UseDbAsync(db => db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == file));

    protected async Task<bool> IsThereAsync(Guid file) => await RowAsync(file) is not null;

    protected Task<List<Guid>> IndexedAsync(Guid pageId) =>
        UseDbAsync(db => db.PageFiles.Where(f => f.PageId == pageId).Select(f => f.AttachmentId).Order().ToListAsync());

    /// <summary>What the page shows, as the editor would read it.</summary>
    protected async Task<HashSet<Guid>> ShownAsync(Guid pageId)
    {
        var content = await Service<PageUpdateStore>().LoadAsync(pageId, default);
        return content.Inputs.Count == 0 ? [] : HistoryRestore.AttachmentIds((await Service<IYjsCodec>().ReadAsync(content.Inputs, default)).Json);
    }

    protected Task TrashAsync(Guid pageId) => UseDbAsync(db =>
        db.Pages.Where(p => p.Id == pageId).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, Clock.GetUtcNow())));

    protected async Task DeleteForGoodAsync(Guid pageId, int pages = 1)
    {
        await TrashAsync(pageId);
        var answer = await Service<PageDeletion>().DeletePageAsync(
            pageId, id => new AuditEvent { OccurredAt = Clock.GetUtcNow(), Type = AuditEventTypes.PagesDeleted, WorkspaceId = id }, default);
        (answer.Error, answer.Value).ShouldBe((null, pages));
    }

    /// <summary>Makes a snapshot or a version look as one from before the index: not read, and without its files.</summary>
    protected Task ForgetIndexAsync() => UseDbAsync(async db =>
    {
        await db.PageFiles.ExecuteDeleteAsync();
        await db.PageVersionFiles.ExecuteDeleteAsync();
        await db.PageVersions.ExecuteUpdateAsync(set => set.SetProperty(v => v.FilesRead, false));
        return await db.PageSnapshots.ExecuteUpdateAsync(set => set.SetProperty(s => s.FilesRead, false));
    });

    /// <summary>Runs <paramref name="second"/> while someone else holds the workspace; <paramref name="meanwhile"/> is done once it waits.</summary>
    protected async Task<T> WhileLockedAsync<T>(Func<Task<T>> second, Func<Task> meanwhile)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await TreeService.LockWorkspaceAsync(db, WorkspaceId, default)).ShouldBeTrue();
        var running = Task.Run(second);
        await UntilSomethingWaitsAsync(running);
        await meanwhile();
        await transaction.CommitAsync();
        return await running.WaitAsync(Patience);
    }

    protected async Task UntilSomethingWaitsAsync(Task second)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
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
}
