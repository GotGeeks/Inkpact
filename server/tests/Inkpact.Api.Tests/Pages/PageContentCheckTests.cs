using System.Net;
using Inkpact.Api.Auth;
using Inkpact.Api.Crdt;
using Inkpact.Api.Tests.Crdt;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Inkpact.Api.Tests.Pages;

/// <summary>The content of a new page is checked with the Yjs sidecar before it is stored (run 2.2b).</summary>
public class PageContentCheckTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private InkpactFactory? _factory;
    private HttpClient _owner = null!;
    private Guid _workspaceId;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
    }

    private async Task StartAsync(IYjsCodec? codec = null, bool sidecar = false)
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), codec: codec, sidecar: sidecar);
        _owner = await _factory.SignedInClientAsync();
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        if (sidecar)
        {
            await _factory.Services.GetRequiredService<YjsSidecar>().WaitUntilReadyAsync(new CancellationTokenSource(YjsSidecars.StartTimeout).Token);
        }
    }

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private Task<HttpResponseMessage> CreateAsync(Guid id, byte[] content) =>
        _owner.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { id, title = "Copy", content = Convert.ToBase64String(content) });

    private Task<int> StoredUpdatesAsync(Guid id) => UseDbAsync(db => db.PageUpdates.CountAsync(u => u.PageId == id));

    [Fact]
    public async Task Content_that_is_not_a_yjs_update_is_refused_and_nothing_is_stored()
    {
        await StartAsync(sidecar: true);
        var id = Guid.NewGuid();

        var response = await CreateAsync(id, [0xFF, 0xFF, 0xFF, 0xFF]);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadErrorAsync()).ShouldBe(new ApiError("content_invalid", "content"));
        (await UseDbAsync(db => db.Pages.CountAsync(p => p.Id == id))).ShouldBe(0);
        (await StoredUpdatesAsync(id)).ShouldBe(0);
    }

    [Fact]
    public async Task A_page_whose_content_is_a_yjs_update_is_made()
    {
        await StartAsync(sidecar: true);
        var id = Guid.NewGuid();
        var content = EditStreams.Get(10, 1)[0];

        var response = await CreateAsync(id, content);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await StoredUpdatesAsync(id)).ShouldBe(1);
    }

    [Fact]
    public async Task Content_is_stored_unchecked_when_the_sidecar_is_not_available_so_that_a_copy_is_not_lost()
    {
        var codec = Substitute.For<IYjsCodec>();
        codec.FingerprintAsync(default!, default).ThrowsAsyncForAnyArgs(new YjsUnavailableException("restarting"));
        await StartAsync(codec);
        var id = Guid.NewGuid();

        var response = await CreateAsync(id, [0xFF, 0xFF, 0xFF, 0xFF]);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await StoredUpdatesAsync(id)).ShouldBe(1);
    }

    [Fact]
    public async Task Content_is_stored_unchecked_when_the_sidecar_fails_in_some_other_way_than_naming_a_bad_update()
    {
        var codec = Substitute.For<IYjsCodec>();
        codec.FingerprintAsync(default!, default).ThrowsAsyncForAnyArgs(new YjsRejectedException("the sidecar failed"));
        await StartAsync(codec);
        var id = Guid.NewGuid();

        var response = await CreateAsync(id, [1, 2, 3, 4]);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await StoredUpdatesAsync(id)).ShouldBe(1);
    }

    [Fact]
    public async Task Content_a_codec_names_as_a_bad_update_is_refused()
    {
        var codec = Substitute.For<IYjsCodec>();
        codec.FingerprintAsync(default!, default).ThrowsAsyncForAnyArgs(new YjsBadUpdateException([0]));
        await StartAsync(codec);
        var id = Guid.NewGuid();

        var response = await CreateAsync(id, [1, 2, 3, 4]);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await StoredUpdatesAsync(id)).ShouldBe(0);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.NotFound)]
    [InlineData(WorkspaceRole.Viewer, HttpStatusCode.Forbidden)]
    public async Task Content_from_someone_who_may_not_add_a_page_there_does_not_reach_the_sidecar(WorkspaceRole? role, HttpStatusCode refusal)
    {
        var codec = Substitute.For<IYjsCodec>();
        await StartAsync(codec);
        await UseDbAsync(async db =>
        {
            var user = new User { Email = "other@example.com", DisplayName = "Other", PasswordHash = new Argon2PasswordHasher().Hash(AuthTestExtensions.Password), CreatedAt = DateTimeOffset.UtcNow };
            db.Users.Add(user);
            if (role is { } given)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = given, CreatedAt = DateTimeOffset.UtcNow });
            }

            return await db.SaveChangesAsync();
        });
        var other = _factory!.CreateClient();
        (await other.LoginAsync("other@example.com")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var response = await other.PostJsonAsync(
            $"/api/workspaces/{_workspaceId}/pages", new { id = Guid.NewGuid(), title = "Copy", content = Convert.ToBase64String([1, 2, 3, 4]) });

        response.StatusCode.ShouldBe(refusal);
        _ = codec.DidNotReceiveWithAnyArgs().FingerprintAsync(default!, default);
    }

    [Fact]
    public async Task A_page_made_without_content_does_not_ask_the_sidecar()
    {
        var codec = Substitute.For<IYjsCodec>();
        await StartAsync(codec);

        var response = await _owner.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = "Plain" });

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        _ = codec.DidNotReceiveWithAnyArgs().FingerprintAsync(default!, default);
    }
}
