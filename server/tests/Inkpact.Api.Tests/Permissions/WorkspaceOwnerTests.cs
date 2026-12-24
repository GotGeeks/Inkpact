using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Permissions;

/// <summary>Handing a workspace over to another member (run 2.9c). Whatever happens at the same moment, it has one owner, who is a member.</summary>
public class WorkspaceOwnerTests(PostgresFixture postgres) : LinkTestBase(postgres)
{
    private string Members => $"/api/workspaces/{WorkspaceId}/members";

    private string ConnectionString => Factory.ConnectionString;

    private Task<HttpResponseMessage> HandOverAsync(SyncUser by, Guid? to) => by.Http.PostJsonAsync($"/api/workspaces/{WorkspaceId}/owner", new { userId = to });

    private static async Task SecondAsync(SyncUser by) =>
        (await by.Http.PostJsonAsync("/api/workspaces", new { name = "Second" })).StatusCode.ShouldBe(HttpStatusCode.Created);

    private Task<Dictionary<Guid, WorkspaceRole>> RolesAsync() =>
        UseDbAsync(db => db.WorkspaceMembers.Where(m => m.WorkspaceId == WorkspaceId).ToDictionaryAsync(m => m.UserId, m => m.Role));

    private async Task ShouldBeOwnedByAsync(Guid userId)
    {
        (await UseDbAsync(db => db.Workspaces.Where(w => w.Id == WorkspaceId).Select(w => w.OwnerId).SingleAsync())).ShouldBe(userId);
        (await RolesAsync()).Where(r => r.Value == WorkspaceRole.Owner).Select(r => r.Key).ShouldBe([userId]);
    }

    /// <summary>What a handover does, not committed yet.</summary>
    private async Task<T> DuringHandoverAsync<T>(Guid to, Func<Task<T>> second)
    {
        await using var db = new TestDbContextFactory(ConnectionString).CreateDbContext();
        await using var handover = await db.Database.BeginTransactionAsync();
        var members = db.WorkspaceMembers.Where(m => m.WorkspaceId == WorkspaceId);
        await members.Where(m => m.UserId == Jos.UserId).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Editor));
        await members.Where(m => m.UserId == to).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Owner));
        await db.Workspaces.Where(w => w.Id == WorkspaceId).ExecuteUpdateAsync(set => set.SetProperty(w => w.OwnerId, to));
        var running = Task.Run(second);
        await LockWaits.UntilSomethingWaitsAsync(ConnectionString, running);
        await handover.CommitAsync();
        return await running;
    }

    [Theory]
    [InlineData(WorkspaceRole.Editor)]
    [InlineData(WorkspaceRole.Viewer)]
    public async Task A_member_becomes_the_owner_and_the_owner_an_editor(WorkspaceRole before)
    {
        await SecondAsync(Jos);
        var robin = await PersonAsync("Robin", before);

        (await HandOverAsync(Jos, robin.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await ShouldBeOwnedByAsync(robin.Id);
        (await RolesAsync())[Jos.UserId].ShouldBe(WorkspaceRole.Editor);
        (await AuditAsync("workspace_owner")).ShouldBe([(AuditEventTypes.WorkspaceOwnerChanged, (Guid?)robin.Id, null, (Guid?)WorkspaceId, null)]);
        // Each can do what their new role lets them, and no more.
        await ExpectAsync(Jos.Http.PatchJsonAsync($"/api/workspaces/{WorkspaceId}", new { name = "Mine" }), HttpStatusCode.Forbidden, "forbidden");
        (await robin.User.Http.PatchJsonAsync($"/api/workspaces/{WorkspaceId}", new { name = "Theirs" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Jos.Http.DeleteJsonAsync($"{Members}/{Jos.UserId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Shares_links_and_open_invites_of_the_old_owner_go_on()
    {
        await SecondAsync(Jos);
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var sam = await PersonAsync("Sam");
        (await Jos.Http.PostJsonAsync($"/api/pages/{Notebook}/shares", new { email = sam.Email, role = "editor" })).IsSuccessStatusCode.ShouldBeTrue();
        var link = await MakeLinkAsync(Notebook);
        var guest = await GuestAsync(link);
        var kim = await PersonAsync("Kim");
        var invited = await Jos.Http.PostJsonAsync($"/api/workspaces/{WorkspaceId}/invites", new { email = kim.Email, role = "viewer" });
        var token = (await invited.Content.ReadFromJsonAsync<InviteCreated>())!.Url.Split('/')[^1];

        (await HandOverAsync(Jos, robin.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await sam.User.Http.PatchJsonAsync($"/api/pages/{Child}", new { title = "Shopping" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await guest.GetAsync($"/api/links/{link.Id}/tree")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await robin.User.Http.GetFromJsonAsync<List<OpenInvite>>($"/api/workspaces/{WorkspaceId}/invites"))!.Count.ShouldBe(1);
        (await kim.User.Http.PostJsonAsync($"/api/invites/{token}/accept", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_old_owner_who_is_removed_does_not_come_back_through_an_invite_of_their_own()
    {
        await SecondAsync(Jos);
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var other = await PersonAsync("Other");
        var invited = await Jos.Http.PostJsonAsync($"/api/workspaces/{WorkspaceId}/invites", new { email = other.Email, role = "editor" });
        var token = (await invited.Content.ReadFromJsonAsync<InviteCreated>())!.Url.Split('/')[^1];
        (await HandOverAsync(Jos, robin.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await robin.User.Http.DeleteJsonAsync($"{Members}/{Jos.UserId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await other.User.Http.PostJsonAsync($"/api/invites/{token}/accept", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await RolesAsync()).Keys.ShouldBe([robin.Id]);
    }

    [Fact]
    public async Task A_viewer_who_becomes_the_owner_can_write_on_the_page_that_is_open()
    {
        await SecondAsync(Jos);
        var robin = await PersonAsync("Robin", WorkspaceRole.Viewer);
        await using var socket = await robin.User.ConnectAsync();
        await socket.JoinAsync(Child);

        (await HandOverAsync(Jos, robin.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var told = await socket.ReceiveAsync(MessageType.Error);
        (told.PageId, told.Code).ShouldBe((Child, SyncErrors.AccessChanged));
    }

    [Fact]
    public async Task It_is_refused_for_someone_who_cannot_own_it()
    {
        await SecondAsync(Jos);
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var stranger = await PersonAsync("Sam");
        (await Jos.Http.PostJsonAsync($"/api/admin/people/{robin.Id}/block", new { })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await ExpectAsync(HandOverAsync(Jos, robin.Id), HttpStatusCode.Conflict, "member_blocked");
        await ExpectAsync(HandOverAsync(Jos, stranger.Id), HttpStatusCode.NotFound, "member_not_found");
        await ExpectAsync(HandOverAsync(Jos, null), HttpStatusCode.NotFound, "member_not_found");
        await ExpectAsync(HandOverAsync(Jos, Jos.UserId), HttpStatusCode.Conflict, "already_owner");

        await ShouldBeOwnedByAsync(Jos.UserId);
        (await RolesAsync())[robin.Id].ShouldBe(WorkspaceRole.Editor);
        (await AuditAsync("workspace_owner")).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_last_workspace_someone_owns_cannot_be_handed_over()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);

        await ExpectAsync(HandOverAsync(Jos, robin.Id), HttpStatusCode.Conflict, "last_workspace");

        await ShouldBeOwnedByAsync(Jos.UserId);
    }

    [Fact]
    public async Task Only_the_owner_hands_it_over()
    {
        await SecondAsync(Jos);
        var editor = await PersonAsync("Robin", WorkspaceRole.Editor);
        var viewer = await PersonAsync("Kim", WorkspaceRole.Viewer);
        var stranger = await PersonAsync("Sam");

        await ExpectAsync(HandOverAsync(editor.User, editor.Id), HttpStatusCode.Forbidden, "forbidden");
        await ExpectAsync(HandOverAsync(viewer.User, editor.Id), HttpStatusCode.Forbidden, "forbidden");
        (await HandOverAsync(stranger.User, stranger.Id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await ShouldBeOwnedByAsync(Jos.UserId);
    }

    // ---- at the same moment ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Handed_over_to_two_people_at_once_it_goes_to_one()
    {
        await SecondAsync(Jos);
        var people = new[] { await PersonAsync("Robin", WorkspaceRole.Editor), await PersonAsync("Kim", WorkspaceRole.Editor) };

        var answers = await Task.WhenAll(people.Select(p => HandOverAsync(Jos, p.Id)));

        answers.Select(a => a.StatusCode).Order().ShouldBe([HttpStatusCode.NoContent, HttpStatusCode.Forbidden]);
        await ShouldBeOwnedByAsync(people[Array.FindIndex(answers, a => a.IsSuccessStatusCode)].Id);
    }

    /// <summary>
    /// A restore of a version and a change of the history's settings hold the workspace and then ask for the person's role, which locks
    /// their membership. A handover or someone leaving that took the membership first would wait for them while they wait for it.
    /// </summary>
    [Theory]
    [InlineData("hands over")]
    [InlineData("removes")]
    [InlineData("leaves")]
    public async Task Whoever_holds_the_workspace_can_still_ask_for_a_role(string what)
    {
        await SecondAsync(Jos);
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        await using var restoring = await db.Database.BeginTransactionAsync();
        await Inkpact.Api.Pages.TreeService.LockWorkspaceAsync(db, WorkspaceId, default);

        var second = what switch
        {
            "hands over" => HandOverAsync(Jos, robin.Id),
            "removes" => Jos.Http.DeleteJsonAsync($"{Members}/{robin.Id}"),
            _ => robin.User.Http.DeleteJsonAsync($"{Members}/{robin.Id}"),
        };
        await LockWaits.UntilSomethingWaitsAsync(ConnectionString, second);
        var permissions = scope.ServiceProvider.GetRequiredService<IPermissionService>();
        (await permissions.LockPageRoleAsync(Jos.UserId, Notebook, default).WaitAsync(TimeSpan.FromSeconds(20))).ShouldBe(WorkspaceRole.Owner);
        (await permissions.LockPageRoleAsync(robin.Id, Notebook, default).WaitAsync(TimeSpan.FromSeconds(20))).ShouldBe(WorkspaceRole.Editor);
        await restoring.CommitAsync();

        (await second).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task The_old_owner_does_not_delete_what_was_handed_over_at_that_moment()
    {
        await SecondAsync(Jos);
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        var name = await UseDbAsync(db => db.Workspaces.Where(w => w.Id == WorkspaceId).Select(w => w.Name).SingleAsync());

        await ExpectAsync(
            DuringHandoverAsync(robin.Id, () => Jos.Http.DeleteJsonAsync($"/api/workspaces/{WorkspaceId}", new { name })), HttpStatusCode.Forbidden, "forbidden");

        await ShouldBeOwnedByAsync(robin.Id);
        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(4);
    }

    [Fact]
    public async Task It_is_the_last_one_when_the_other_goes_at_that_moment()
    {
        await SecondAsync(Jos);
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        await using var db = new TestDbContextFactory(ConnectionString).CreateDbContext();
        await using var deleting = await db.Database.BeginTransactionAsync();
        await Inkpact.Api.Pages.WorkspaceDeletion.LockOwnerAsync(db, Jos.UserId, default);
        await db.Workspaces.Where(w => w.Id != WorkspaceId).ExecuteDeleteAsync();

        var handing = HandOverAsync(Jos, robin.Id);
        await LockWaits.UntilSomethingWaitsAsync(ConnectionString, handing);
        await deleting.CommitAsync();

        await ExpectAsync(handing, HttpStatusCode.Conflict, "last_workspace");
        await ShouldBeOwnedByAsync(Jos.UserId);
    }

    [Fact]
    public async Task Someone_who_leaves_at_that_moment_does_not_get_it()
    {
        await SecondAsync(Jos);
        var robin = await PersonAsync("Robin", WorkspaceRole.Editor);
        await using var db = new TestDbContextFactory(ConnectionString).CreateDbContext();
        await using var leaving = await db.Database.BeginTransactionAsync();
        await db.WorkspaceMembers.Where(m => m.WorkspaceId == WorkspaceId && m.UserId == robin.Id).ExecuteDeleteAsync();

        var handing = HandOverAsync(Jos, robin.Id);
        await LockWaits.UntilSomethingWaitsAsync(ConnectionString, handing);
        await leaving.CommitAsync();

        await ExpectAsync(handing, HttpStatusCode.NotFound, "member_not_found");
        await ShouldBeOwnedByAsync(Jos.UserId);
    }

    [Fact]
    public async Task The_new_owner_is_not_made_a_viewer_removed_or_given_the_role_of_an_invite_at_that_moment()
    {
        var robin = await PersonAsync("Robin", WorkspaceRole.Viewer);
        // An invite for a member gives them a higher role. It cannot be made for one by hand, only be left from before.
        var token = InviteEndpoints.NewToken(out var hash);
        await UseDbAsync(db =>
        {
            db.WorkspaceInvites.Add(new WorkspaceInvite
            {
                WorkspaceId = WorkspaceId,
                Email = robin.Email,
                Role = WorkspaceRole.Editor,
                TokenHash = hash,
                CreatedById = Jos.UserId,
                CreatedAt = Time.GetUtcNow(),
                ExpiresAt = Time.GetUtcNow().AddDays(7),
            });
            return db.SaveChangesAsync();
        });

        var accepted = await DuringHandoverAsync(robin.Id, () => robin.User.Http.PostJsonAsync($"/api/invites/{token}/accept", new { }));
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
        await ShouldBeOwnedByAsync(robin.Id);

        await UseDbAsync(async db =>
        {
            await db.WorkspaceMembers.Where(m => m.WorkspaceId == WorkspaceId).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, m => m.UserId == Jos.UserId ? WorkspaceRole.Owner : WorkspaceRole.Editor));
            return await db.Workspaces.Where(w => w.Id == WorkspaceId).ExecuteUpdateAsync(set => set.SetProperty(w => w.OwnerId, Jos.UserId));
        });
        await ExpectAsync(
            DuringHandoverAsync(robin.Id, () => Jos.Http.PatchJsonAsync($"{Members}/{robin.Id}", new { role = "viewer" })), HttpStatusCode.Conflict, "owner_role_fixed");
        await ShouldBeOwnedByAsync(robin.Id);

        await UseDbAsync(async db =>
        {
            await db.WorkspaceMembers.Where(m => m.WorkspaceId == WorkspaceId).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, m => m.UserId == Jos.UserId ? WorkspaceRole.Owner : WorkspaceRole.Editor));
            return await db.Workspaces.Where(w => w.Id == WorkspaceId).ExecuteUpdateAsync(set => set.SetProperty(w => w.OwnerId, Jos.UserId));
        });
        await ExpectAsync(
            DuringHandoverAsync(robin.Id, () => robin.User.Http.DeleteJsonAsync($"{Members}/{robin.Id}")), HttpStatusCode.Conflict, "owner_cannot_leave");
        await ShouldBeOwnedByAsync(robin.Id);
    }
}
