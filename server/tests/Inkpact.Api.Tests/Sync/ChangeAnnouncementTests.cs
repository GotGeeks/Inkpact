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
/// What the sync socket says about page trees and the lists beside them (tags, favorites, sharing): everyone who can see them
/// hears of each change, once it is committed, and nobody else does.
/// </summary>
public class ChangeAnnouncementTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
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

        await ShouldHaveHeardNothingAsync(stranger);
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
        var told = new List<WorkspaceChange>();
        _factory.Services.GetRequiredService<WorkspaceChanges>().Committed += told.Add;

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
            told.ShouldBe([new WorkspaceChange(_workspaceId, WorkspaceParts.Tree)]);
            return 0;
        });
    }

    private static async Task ShouldHaveHeardNothingAsync(SyncTestClient socket)
    {
        await socket.SendAsync([(byte)MessageType.Ping]);
        var received = await socket.ReceiveAnyAsync();
        received.Type.ShouldBe(MessageType.Pong, received.ToString());
    }

    /// <summary>A socket that has been told everything a new one is told, in a workspace where no list changed yet.</summary>
    private async Task<SyncTestClient> ConnectedAsync(SyncUser user, bool sees = true)
    {
        var socket = await ConnectAsync(user);
        if (sees)
        {
            await socket.ReceiveTreeAsync(_workspaceId, 1);
        }

        return socket;
    }

    private static async Task DoAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        response.IsSuccessStatusCode.ShouldBeTrue($"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private Task<string> EmailAsync(SyncUser person) =>
        UseDbAsync(db => db.Users.Where(u => u.Id == person.UserId).Select(u => u.Email).SingleAsync());

    [Fact]
    public async Task Tags_put_on_taken_off_and_renamed_are_told_to_everyone_who_sees_the_workspace()
    {
        var page = await CreateAsync("Page");
        var phone = await ConnectedAsync(await _jos.LogInAgainAsync());
        var member = await ConnectedAsync(await PersonAsync(WorkspaceRole.Viewer));

        async Task ToldAfterAsync(Task<HttpResponseMessage> change)
        {
            await DoAsync(change);
            await phone.ReceiveListAsync(_workspaceId, WorkspaceParts.Tags);
            await member.ReceiveListAsync(_workspaceId, WorkspaceParts.Tags);
        }

        await ToldAfterAsync(_jos.Http.PostJsonAsync($"/api/pages/{page}/tags", new { add = new[] { "food" } }));
        var tag = await UseDbAsync(db => db.Tags.Select(t => t.Id).SingleAsync());
        await ToldAfterAsync(_jos.Http.PatchJsonAsync($"/api/workspaces/{_workspaceId}/tags/{tag}", new { name = "groceries" }));
        await ToldAfterAsync(_jos.Http.PostJsonAsync($"/api/pages/{page}/tags", new { remove = new[] { tag } }));
    }

    [Fact]
    public async Task A_star_is_told_to_the_persons_own_devices_only()
    {
        var page = await CreateAsync("Page");
        var phone = await ConnectedAsync(await _jos.LogInAgainAsync());
        var member = await ConnectedAsync(await PersonAsync(WorkspaceRole.Editor));

        await DoAsync(_jos.Http.PutJsonAsync($"/api/pages/{page}/favorite", new { }));
        await phone.ReceiveListAsync(_workspaceId, WorkspaceParts.Favorites);
        await DoAsync(_jos.Http.DeleteJsonAsync($"/api/pages/{page}/favorite"));
        await phone.ReceiveListAsync(_workspaceId, WorkspaceParts.Favorites);

        await ShouldHaveHeardNothingAsync(member);
    }

    [Fact]
    public async Task The_bell_is_told_as_a_change_of_the_tree()
    {
        var todo = await CreateAsync("Dentist", isTodo: true);
        await DoAsync(_jos.Http.PatchJsonAsync($"/api/pages/{todo}/todo", new { dueAt = DateTimeOffset.UtcNow.AddDays(1).ToString("O") }));
        var phone = await ConnectAsync(await _jos.LogInAgainAsync());

        foreach (var on in new[] { false, true })
        {
            var before = await VersionAsync();
            await DoAsync(on
                ? _jos.Http.PutJsonAsync($"/api/pages/{todo}/reminder", new { })
                : _jos.Http.DeleteJsonAsync($"/api/pages/{todo}/reminder"));
            await phone.ReceiveTreeAsync(_workspaceId, before + 1);
            (await UseDbAsync(db => db.Reminders.AnyAsync(r => r.PageId == todo && r.UserId == _jos.UserId))).ShouldBe(on);
        }
    }

    [Fact]
    public async Task A_share_that_is_given_changed_and_taken_away_is_told_to_the_person_it_is_for()
    {
        var page = await CreateAsync("Page");
        var person = await PersonAsync();
        var email = await EmailAsync(person);
        var guest = await ConnectedAsync(person, sees: false);
        var phone = await ConnectedAsync(await _jos.LogInAgainAsync());

        async Task ToldAfterAsync(Task<HttpResponseMessage> change)
        {
            await DoAsync(change);
            await guest.ReceiveListAsync(_workspaceId, WorkspaceParts.Sharing);
            await phone.ReceiveListAsync(_workspaceId, WorkspaceParts.Sharing);
        }

        await ToldAfterAsync(_jos.Http.PostJsonAsync($"/api/pages/{page}/shares", new { email, role = "viewer" }));
        await ToldAfterAsync(_jos.Http.PostJsonAsync($"/api/pages/{page}/shares", new { email, role = "editor" }));
        var share = await UseDbAsync(db => db.PageShares.Select(s => s.Id).SingleAsync());
        await ToldAfterAsync(_jos.Http.DeleteJsonAsync($"/api/pages/{page}/shares/{share}"));

        // It was the last thing they saw there: what comes after it is not for them.
        await DoAsync(_jos.Http.PostJsonAsync($"/api/pages/{page}/tags", new { add = new[] { "secret" } }));
        await phone.ReceiveListAsync(_workspaceId, WorkspaceParts.Tags);
        await ShouldHaveHeardNothingAsync(guest);
    }

    [Fact]
    public async Task A_link_and_the_role_of_a_member_are_told_as_sharing()
    {
        var page = await CreateAsync("Page");
        var person = await PersonAsync(WorkspaceRole.Editor);
        var member = await ConnectedAsync(person);

        await DoAsync(_jos.Http.PostJsonAsync($"/api/pages/{page}/links", new { role = "viewer" }));
        await member.ReceiveListAsync(_workspaceId, WorkspaceParts.Sharing);
        var link = await UseDbAsync(db => db.LinkShares.Select(l => l.Id).SingleAsync());
        await DoAsync(_jos.Http.DeleteJsonAsync($"/api/pages/{page}/links/{link}"));
        await member.ReceiveListAsync(_workspaceId, WorkspaceParts.Sharing);

        await DoAsync(_jos.Http.PatchJsonAsync($"/api/workspaces/{_workspaceId}/members/{person.UserId}", new { role = "viewer" }));
        await member.ReceiveListAsync(_workspaceId, WorkspaceParts.Sharing);
        await DoAsync(_jos.Http.DeleteJsonAsync($"/api/workspaces/{_workspaceId}/members/{person.UserId}"));
        await member.ReceiveListAsync(_workspaceId, WorkspaceParts.Sharing);
    }

    [Fact]
    public async Task A_socket_that_opens_just_after_a_change_is_told_of_it_and_otherwise_of_no_list()
    {
        var page = await CreateAsync("Page");
        var early = await ConnectedAsync(_jos);
        await ShouldHaveHeardNothingAsync(early);
        var person = await PersonAsync();
        var email = await EmailAsync(person);

        await DoAsync(_jos.Http.PutJsonAsync($"/api/pages/{page}/favorite", new { }));
        await DoAsync(_jos.Http.PostJsonAsync($"/api/pages/{page}/shares", new { email, role = "viewer" }));

        await (await ConnectAsync(await _jos.LogInAgainAsync())).ReceiveListAsync(_workspaceId, WorkspaceParts.Favorites | WorkspaceParts.Sharing);
        var guest = await ConnectAsync(person);
        (await guest.ReceiveAnyAsync()).Type.ShouldBe(MessageType.TreeChanged);
        // The star of someone else is not among it.
        (await guest.ReceiveAnyAsync()).Lists.ShouldBe(WorkspaceParts.Sharing);

        var share = await UseDbAsync(db => db.PageShares.Select(s => s.Id).SingleAsync());
        await DoAsync(_jos.Http.DeleteJsonAsync($"/api/pages/{page}/shares/{share}"));
        await (await ConnectAsync(person)).ReceiveListAsync(Guid.Empty, WorkspaceParts.Sharing);
    }

    [Fact]
    public async Task A_tree_that_never_changed_is_not_told_as_one_out_of_sight()
    {
        (await VersionAsync()).ShouldBe(0);

        await ShouldHaveHeardNothingAsync(await ConnectAsync(_jos));
    }

    [Fact]
    public async Task What_changes_nothing_is_not_told()
    {
        var page = await CreateAsync("Page");
        await DoAsync(_jos.Http.PostJsonAsync($"/api/pages/{page}/tags", new { add = new[] { "food" } }));
        await DoAsync(_jos.Http.PutJsonAsync($"/api/pages/{page}/favorite", new { }));
        var told = new List<WorkspaceChange>();
        _factory.Services.GetRequiredService<WorkspaceChanges>().Committed += told.Add;

        await DoAsync(_jos.Http.PostJsonAsync($"/api/pages/{page}/tags", new { add = new[] { "Food" }, remove = new[] { Guid.NewGuid() } }));
        await DoAsync(_jos.Http.PutJsonAsync($"/api/pages/{page}/favorite", new { }));
        told.ShouldBeEmpty();

        await DoAsync(_jos.Http.DeleteJsonAsync($"/api/pages/{page}/favorite"));
        told.ShouldBe([new WorkspaceChange(_workspaceId, WorkspaceParts.Favorites, _jos.UserId)]);
        await DoAsync(_jos.Http.DeleteJsonAsync($"/api/pages/{page}/favorite"));
        told.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_change_noted_without_a_transaction_is_refused_as_nobody_would_hear_of_it() =>
        await UseDbAsync(db =>
        {
            Should.Throw<InvalidOperationException>(() => WorkspaceChanges.Note(db, _workspaceId, WorkspaceParts.Tags));
            return Task.FromResult(0);
        });
}

internal static class ChangeAnnouncementAssertions
{
    public static void ShouldBeTree(this Received received, Guid workspaceId, long version) =>
        (received.Type, received.PageId, received.TreeVersion).ShouldBe((MessageType.TreeChanged, workspaceId, version));
}
