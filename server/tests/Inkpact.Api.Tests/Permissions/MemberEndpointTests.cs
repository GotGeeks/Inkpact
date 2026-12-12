using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Api.Tests.Testing;
using Inkpact.Api.Pages;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Permissions;

/// <summary>A workspace's members (run 2.1, PR 3): the list, a role changed by the owner, removing someone and leaving.</summary>
public class MemberEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private InkpactFactory _factory = null!;
    private HttpClient _admin = null!;
    private Guid _adminId;
    private Guid _workspaceId;

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        _admin = await _factory.SignedInClientAsync();
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        _adminId = await UseDbAsync(db => db.Users.Select(u => u.Id).SingleAsync());
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    /// <summary>Someone signed in on a client of their own, with this role in the administrator's workspace, or none.</summary>
    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name, WorkspaceRole? role)
    {
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        var email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com";
        var id = await UseDbAsync(async db =>
        {
            var user = new User { Email = email, DisplayName = name, PasswordHash = hasher.Hash(AuthTestExtensions.Password), CreatedAt = DateTimeOffset.UtcNow };
            db.Users.Add(user);
            if (role is { } given)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = given, CreatedAt = DateTimeOffset.UtcNow });
            }

            await db.SaveChangesAsync();
            return user.Id;
        });
        var client = _factory.CreateClient();
        (await client.LoginAsync(email, AuthTestExtensions.Password)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return (id, client);
    }

    private string Members => $"/api/workspaces/{_workspaceId}/members";

    private async Task<Guid> PageAsync(HttpClient client, Guid workspaceId, string title)
    {
        var response = await client.PostJsonAsync($"/api/workspaces/{workspaceId}/pages", new { title });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
    }

    private Task<WorkspaceRole?> RoleOfAsync(Guid userId) =>
        UseDbAsync(db => db.WorkspaceMembers.Where(m => m.WorkspaceId == _workspaceId && m.UserId == userId).Select(m => (WorkspaceRole?)m.Role).SingleOrDefaultAsync());

    private Task<List<(string Type, Guid? UserId, Guid? WorkspaceId)>> AuditAsync(params string[] types) =>
        UseDbAsync(async db => (await db.AuditEvents.Where(e => types.Contains(e.Type)).OrderBy(e => e.Id).Select(e => new { e.Type, e.UserId, e.WorkspaceId }).ToListAsync())
            .Select(e => (e.Type, e.UserId, e.WorkspaceId)).ToList());

    // ---- the list ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(WorkspaceRole.Viewer)]
    [InlineData(WorkspaceRole.Editor)]
    public async Task Every_member_sees_who_is_in_the_workspace_the_owner_first_and_which_one_they_are(WorkspaceRole role)
    {
        var (_, client) = await PersonAsync("Zoe", role);
        var (annaId, _) = await PersonAsync("Anna", WorkspaceRole.Editor);

        var members = (await client.GetFromJsonAsync<List<MemberSummary>>(Members))!;

        members.Select(m => (m.DisplayName, m.Role, m.You)).ShouldBe(
            [("Jos", "owner", false), ("Anna", "editor", false), ("Zoe", role.ToString().ToLowerInvariant(), true)]);
        members[0].Email.ShouldBe(AuthTestExtensions.Email);
        members[1].UserId.ShouldBe(annaId);
        members[1].JoinedAt.ShouldNotBe(default);
    }

    [Fact]
    public async Task A_stranger_cannot_list_the_members_or_learn_that_the_workspace_exists()
    {
        var (_, stranger) = await PersonAsync("Stranger", role: null);

        var response = await stranger.GetAsync(Members);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _factory.CreateClient().GetAsync(Members)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---- changing a role ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_owner_changes_a_members_role_with_an_audit_row()
    {
        var (annaId, _) = await PersonAsync("Anna", WorkspaceRole.Editor);

        var response = await _admin.PatchJsonAsync($"{Members}/{annaId}", new { role = "viewer" });

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await RoleOfAsync(annaId)).ShouldBe(WorkspaceRole.Viewer);
        (await AuditAsync(AuditEventTypes.MemberRoleChanged)).ShouldBe([(AuditEventTypes.MemberRoleChanged, annaId, _workspaceId)]);
    }

    [Fact]
    public async Task The_same_role_again_changes_nothing_and_writes_no_audit_row()
    {
        var (annaId, _) = await PersonAsync("Anna", WorkspaceRole.Editor);

        (await _admin.PatchJsonAsync($"{Members}/{annaId}", new { role = "editor" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await AuditAsync(AuditEventTypes.MemberRoleChanged)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("admin")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_role_is_editor_or_viewer(string? role)
    {
        var (annaId, _) = await PersonAsync("Anna", WorkspaceRole.Editor);

        var response = await _admin.PatchJsonAsync($"{Members}/{annaId}", new { role });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadErrorAsync()).ShouldBe(new ApiError("member_role_invalid", "role"));
        (await RoleOfAsync(annaId)).ShouldBe(WorkspaceRole.Editor);
    }

    [Fact]
    public async Task The_owners_own_role_does_not_change()
    {
        var response = await _admin.PatchJsonAsync($"{Members}/{_adminId}", new { role = "viewer" });

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.ReadErrorAsync()).Code.ShouldBe("owner_role_fixed");
        (await RoleOfAsync(_adminId)).ShouldBe(WorkspaceRole.Owner);
    }

    [Fact]
    public async Task Someone_who_is_not_a_member_has_no_role_to_change()
    {
        var (strangerId, _) = await PersonAsync("Stranger", role: null);

        var response = await _admin.PatchJsonAsync($"{Members}/{strangerId}", new { role = "viewer" });

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.ReadErrorAsync()).Code.ShouldBe("member_not_found");
        (await RoleOfAsync(strangerId)).ShouldBeNull();
    }

    [Theory]
    [InlineData(WorkspaceRole.Editor)]
    [InlineData(WorkspaceRole.Viewer)]
    public async Task Only_the_owner_changes_roles(WorkspaceRole role)
    {
        var (_, client) = await PersonAsync("Member", role);
        var (annaId, _) = await PersonAsync("Anna", WorkspaceRole.Viewer);

        var response = await client.PatchJsonAsync($"{Members}/{annaId}", new { role = "editor" });

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await RoleOfAsync(annaId)).ShouldBe(WorkspaceRole.Viewer);
    }

    // ---- removing and leaving ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Removing_a_member_takes_their_favorites_and_visits_of_that_workspace_only_and_keeps_their_pages()
    {
        var (annaId, anna) = await PersonAsync("Anna", WorkspaceRole.Editor);
        var annasPage = await PageAsync(anna, _workspaceId, "Made by Anna");
        var other = await UseDbAsync(async db =>
        {
            // A second workspace Anna is in too: what she starred and opened there stays.
            var workspace = new Workspace { Name = "Club", OwnerId = _adminId, CreatedAt = DateTimeOffset.UtcNow };
            db.Workspaces.Add(workspace);
            db.WorkspaceMembers.AddRange(
                new WorkspaceMember { WorkspaceId = workspace.Id, UserId = _adminId, Role = WorkspaceRole.Owner, CreatedAt = DateTimeOffset.UtcNow },
                new WorkspaceMember { WorkspaceId = workspace.Id, UserId = annaId, Role = WorkspaceRole.Editor, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return workspace.Id;
        });
        var clubPage = await PageAsync(_admin, other, "In the club");
        foreach (var page in new[] { annasPage, clubPage })
        {
            (await anna.PutJsonAsync($"/api/pages/{page}/favorite")).IsSuccessStatusCode.ShouldBeTrue();
            (await anna.PostJsonAsync($"/api/pages/{page}/visit")).IsSuccessStatusCode.ShouldBeTrue();
        }

        (await _admin.DeleteJsonAsync($"{Members}/{annaId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await RoleOfAsync(annaId)).ShouldBeNull();
        (await UseDbAsync(db => db.Favorites.Where(f => f.UserId == annaId).Select(f => f.PageId).ToListAsync())).ShouldBe([clubPage]);
        (await UseDbAsync(db => db.PageVisits.Where(v => v.UserId == annaId).Select(v => v.PageId).ToListAsync())).ShouldBe([clubPage]);
        (await UseDbAsync(db => db.Pages.AnyAsync(p => p.Id == annasPage))).ShouldBeTrue();
        (await AuditAsync(AuditEventTypes.MemberRemoved, AuditEventTypes.MemberLeft)).ShouldBe([(AuditEventTypes.MemberRemoved, annaId, _workspaceId)]);
        (await anna.GetAsync($"/api/workspaces/{_workspaceId}/pages")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anna.GetFromJsonAsync<List<WorkspaceSummary>>("/api/workspaces"))!.Select(w => w.Id).ShouldBe([other]);
    }

    [Theory]
    [InlineData(WorkspaceRole.Editor)]
    [InlineData(WorkspaceRole.Viewer)]
    public async Task A_member_leaves_the_workspace_themselves(WorkspaceRole role)
    {
        var (id, client) = await PersonAsync("Anna", role);

        (await client.DeleteJsonAsync($"{Members}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await RoleOfAsync(id)).ShouldBeNull();
        (await AuditAsync(AuditEventTypes.MemberRemoved, AuditEventTypes.MemberLeft)).ShouldBe([(AuditEventTypes.MemberLeft, id, _workspaceId)]);
    }

    [Fact]
    public async Task The_owner_cannot_leave()
    {
        var response = await _admin.DeleteJsonAsync($"{Members}/{_adminId}");

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.ReadErrorAsync()).Code.ShouldBe("owner_cannot_leave");
        (await RoleOfAsync(_adminId)).ShouldBe(WorkspaceRole.Owner);
    }

    [Theory]
    [InlineData(WorkspaceRole.Editor)]
    [InlineData(WorkspaceRole.Viewer)]
    public async Task Only_the_owner_removes_someone_else(WorkspaceRole role)
    {
        var (_, client) = await PersonAsync("Member", role);
        var (annaId, _) = await PersonAsync("Anna", WorkspaceRole.Viewer);

        (await client.DeleteJsonAsync($"{Members}/{annaId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.DeleteJsonAsync($"{Members}/{_adminId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await RoleOfAsync(annaId)).ShouldBe(WorkspaceRole.Viewer);
    }

    [Fact]
    public async Task Removing_someone_who_is_not_a_member_is_not_found()
    {
        var (strangerId, _) = await PersonAsync("Stranger", role: null);

        var response = await _admin.DeleteJsonAsync($"{Members}/{strangerId}");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.ReadErrorAsync()).Code.ShouldBe("member_not_found");
    }

    [Fact]
    public async Task A_stranger_cannot_remove_anyone_or_learn_that_the_workspace_exists()
    {
        var (_, stranger) = await PersonAsync("Stranger", role: null);
        var (annaId, _) = await PersonAsync("Anna", WorkspaceRole.Editor);

        (await stranger.DeleteJsonAsync($"{Members}/{annaId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await RoleOfAsync(annaId)).ShouldBe(WorkspaceRole.Editor);
    }

    // ---- at the same moment ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Makes the database skip every update or delete of a member row, as if the row had been removed between the read
    /// and the write: what a member leaving at the same moment as the owner changes or removes them looks like.
    /// </summary>
    private Task GoneBeforeTheWriteAsync(bool delete) =>
        UseDbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("""
                create function test_member_gone() returns trigger as $$
                begin
                  return null;
                end;
                $$ language plpgsql;
                """);
            return await db.Database.ExecuteSqlRawAsync(delete
                ? "create trigger test_member_gone_trigger before delete on workspace_members for each row execute function test_member_gone();"
                : "create trigger test_member_gone_trigger before update on workspace_members for each row execute function test_member_gone();");
        });

    [Fact]
    public async Task A_role_change_for_someone_who_left_meanwhile_is_not_found_and_changes_nothing()
    {
        var (annaId, _) = await PersonAsync("Anna", WorkspaceRole.Editor);
        await GoneBeforeTheWriteAsync(delete: false);

        var response = await _admin.PatchJsonAsync($"{Members}/{annaId}", new { role = "viewer" });

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.ReadErrorAsync()).Code.ShouldBe("member_not_found");
        (await AuditAsync(AuditEventTypes.MemberRoleChanged)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_removal_of_someone_who_left_meanwhile_is_not_found_and_changes_nothing()
    {
        var (annaId, anna) = await PersonAsync("Anna", WorkspaceRole.Editor);
        var page = await PageAsync(_admin, _workspaceId, "Shared");
        (await anna.PutJsonAsync($"/api/pages/{page}/favorite")).IsSuccessStatusCode.ShouldBeTrue();
        await GoneBeforeTheWriteAsync(delete: true);

        var response = await _admin.DeleteJsonAsync($"{Members}/{annaId}");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.ReadErrorAsync()).Code.ShouldBe("member_not_found");
        (await AuditAsync(AuditEventTypes.MemberRemoved)).ShouldBeEmpty();
        // Rolled back with the rest.
        (await UseDbAsync(db => db.Favorites.CountAsync(f => f.UserId == annaId))).ShouldBe(1);
    }
}
