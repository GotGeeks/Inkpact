using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Sync;

/// <summary>
/// What the sync socket says about page trees: everyone who can see a tree hears of each change of it, once it is committed,
/// and nobody else does.
/// </summary>
public class TreeAnnouncementTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private InkpactFactory _factory = null!;
    private SyncUser _jos = null!;
    private Guid _workspaceId;
    private readonly List<IAsyncDisposable> _sockets = [];

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        _jos = await SyncUser.SetUpAdministratorAsync(_factory);
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
    }

    public async Task DisposeAsync()
    {
        foreach (var socket in _sockets)
        {
            await socket.DisposeAsync();
        }

        await _factory.DisposeAsync();
    }

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private Task<long> VersionAsync() =>
        UseDbAsync(db => db.Workspaces.Where(w => w.Id == _workspaceId).Select(w => w.TreeVersion).SingleAsync());

    private async Task<SyncTestClient> ConnectAsync(SyncUser user)
    {
        var client = await user.ConnectAsync();
        _sockets.Add(client);
        return client;
    }

    private async Task<Guid> CreateAsync(string title, bool isTodo = false, string kind = "page", Guid? parentId = null)
    {
        var response = await _jos.Http.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title, isTodo, kind, parentId });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
    }

    private async Task<SyncUser> PersonAsync(WorkspaceRole? member = null, Guid? shared = null)
    {
        var email = $"person-{Guid.NewGuid():N}@example.com";
        await UseDbAsync(async db =>
        {
            var user = new User { Email = email, DisplayName = "Person", PasswordHash = new Argon2PasswordHasher().Hash(AuthTestExtensions.Password), CreatedAt = DateTimeOffset.UtcNow };
            db.Users.Add(user);
            if (member is { } role)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = role, CreatedAt = DateTimeOffset.UtcNow });
            }

            if (shared is { } pageId)
            {
                db.PageShares.Add(new PageShare { PageId = pageId, UserId = user.Id, Role = WorkspaceRole.Viewer, CreatedById = _jos.UserId, CreatedAt = DateTimeOffset.UtcNow });
            }

            return await db.SaveChangesAsync();
        });
        return await SyncUser.LogInAsync(_factory, email);
    }

    private async Task TickAsync(Guid pageId, bool completed) =>
        (await _jos.Http.PatchJsonAsync($"/api/pages/{pageId}/todo", new { completed })).StatusCode.ShouldBe(HttpStatusCode.OK);

    [Fact]
    public async Task Ticking_and_unticking_a_todo_is_told_to_the_persons_other_device_and_to_a_member()
    {
        var todo = await CreateAsync("Milk", isTodo: true);
        var phone = await ConnectAsync(await _jos.LogInAgainAsync());
        var member = await ConnectAsync(await PersonAsync(WorkspaceRole.Viewer));
        var version = await VersionAsync();

        foreach (var completed in new[] { true, false })
        {
            await TickAsync(todo, completed);
            version++;
            (await phone.ReceiveTreeAsync(_workspaceId, version)).TreeVersion.ShouldBe(version);
            (await member.ReceiveTreeAsync(_workspaceId, version)).TreeVersion.ShouldBe(version);
        }

        (await VersionAsync()).ShouldBe(version);
    }

    [Fact]
    public async Task What_is_told_can_be_read_at_once()
    {
        var todo = await CreateAsync("Milk", isTodo: true);
        var phone = await ConnectAsync(_jos);

        for (var i = 0; i < 20; i++)
        {
            var completed = i % 2 == 0;
            var before = await VersionAsync();
            var ticking = TickAsync(todo, completed);
            var told = await phone.ReceiveTreeAsync(_workspaceId, before + 1);
            var tree = (await _jos.Http.GetFromJsonAsync<TreeDto>($"/api/workspaces/{_workspaceId}/pages"))!;
            tree.TreeVersion.ShouldBeGreaterThanOrEqualTo(told.TreeVersion);
            (tree.Pages.Single().CompletedAt is not null).ShouldBe(completed);
            await ticking;
        }
    }

    [Fact]
    public async Task Every_kind_of_change_is_told()
    {
        var folder = await CreateAsync("Folder", kind: "folder");
        var page = await CreateAsync("Page");
        var socket = await ConnectAsync(_jos);
        var version = await VersionAsync();

        async Task ToldAfterAsync(Func<Task<HttpResponseMessage>> change)
        {
            var response = await change();
            response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
            version = (await socket.ReceiveTreeAsync(_workspaceId, version + 1)).TreeVersion;
        }

        await ToldAfterAsync(() => _jos.Http.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = "New" }));
        await ToldAfterAsync(() => _jos.Http.PatchJsonAsync($"/api/pages/{page}", new { title = "Renamed" }));
        await ToldAfterAsync(() => _jos.Http.PatchJsonAsync($"/api/pages/{page}/icon", new { icon = "\U0001F4D6" }));
        await ToldAfterAsync(() => _jos.Http.PostJsonAsync($"/api/pages/{page}/move", new { parentId = folder }));
        await ToldAfterAsync(() => _jos.Http.PostJsonAsync($"/api/pages/{page}/trash", new { }));
        await ToldAfterAsync(() => _jos.Http.PostJsonAsync($"/api/pages/{page}/restore", new { }));
        await ToldAfterAsync(() => _jos.Http.PostJsonAsync($"/api/pages/{page}/trash", new { }));
        await ToldAfterAsync(() => _jos.Http.DeleteJsonAsync($"/api/pages/{page}"));
    }

    [Fact]
    public async Task A_socket_that_opens_is_told_the_versions_of_the_trees_its_person_sees()
    {
        var page = await CreateAsync("Page");
        var version = await VersionAsync();

        (await (await ConnectAsync(_jos)).ReceiveAnyAsync()).ShouldBeTree(_workspaceId, version);
        (await (await ConnectAsync(await PersonAsync(shared: page))).ReceiveAnyAsync()).ShouldBeTree(_workspaceId, version);
    }

    [Fact]
    public async Task Someone_without_a_role_or_a_share_is_told_nothing()
    {
        var todo = await CreateAsync("Milk", isTodo: true);
        var stranger = await ConnectAsync(await PersonAsync());
        var jos = await ConnectAsync(_jos);

        var version = await VersionAsync();
        await TickAsync(todo, true);
        // Everyone of one change is told together, so once Jos was, the stranger would have been.
        await jos.ReceiveTreeAsync(_workspaceId, version + 1);
        await TickAsync(todo, false);
        await jos.ReceiveTreeAsync(_workspaceId, version + 2);

        await stranger.SendAsync([(byte)MessageType.Ping]);
        (await stranger.ReceiveAnyAsync()).Type.ShouldBe(MessageType.Pong);
    }

    [Fact]
    public async Task Someone_whose_shared_page_is_deleted_is_told_once_more_without_a_version()
    {
        var page = await CreateAsync("Shared");
        var guest = await ConnectAsync(await PersonAsync(shared: page));
        await guest.ReceiveTreeAsync(_workspaceId, await VersionAsync());

        (await _jos.Http.PostJsonAsync($"/api/pages/{page}/trash", new { })).EnsureSuccessStatusCode();
        (await _jos.Http.DeleteJsonAsync($"/api/pages/{page}")).EnsureSuccessStatusCode();

        await guest.ReceiveTreeAsync(_workspaceId, 0);
    }

    [Fact]
    public async Task A_change_is_told_when_it_is_committed_and_not_when_it_is_rolled_back()
    {
        var told = new List<Guid>();
        _factory.Services.GetRequiredService<TreeChanges>().Committed += told.Add;

        await UseDbAsync(async db =>
        {
            await using (await db.Database.BeginTransactionAsync())
            {
                (await TreeService.LockWorkspaceAsync(db, _workspaceId, CancellationToken.None)).ShouldBeTrue();
            }

            // The same context again, with a transaction that leaves the tree alone.
            await using (var other = await db.Database.BeginTransactionAsync())
            {
                await other.CommitAsync();
            }

            told.ShouldBeEmpty();

            await using var transaction = await db.Database.BeginTransactionAsync();
            await TreeService.LockWorkspaceAsync(db, _workspaceId, CancellationToken.None);
            told.ShouldBeEmpty();
            await transaction.CommitAsync();
            told.ShouldBe([_workspaceId]);
            return 0;
        });
    }
}

internal static class TreeAnnouncementAssertions
{
    public static void ShouldBeTree(this Received received, Guid workspaceId, long version) =>
        (received.Type, received.PageId, received.TreeVersion).ShouldBe((MessageType.TreeChanged, workspaceId, version));
}
