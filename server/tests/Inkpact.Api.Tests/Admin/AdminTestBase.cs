using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Admin;
using Inkpact.Api.Pages;
using Inkpact.Api.Tests.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Tests.Admin;

/// <summary>
/// The administrator (Jos) with a workspace, and Robin, who has one of their own that Jos has nothing to do with until a test
/// lets them in.
/// </summary>
public abstract class AdminTestBase(PostgresFixture postgres) : LinkTestBase(postgres)
{
    protected const string RobinsWorkspace = "Robin's diary";
    protected const string RobinsPage = "Doctor";

    protected Person Robin { get; private set; } = null!;

    protected Guid RobinsWorkspaceId { get; private set; }

    protected Guid RobinsPageId { get; private set; }

    /// <summary>What the fake disk says; null for a system that does not say.</summary>
    protected DiskRoom? Room { get; set; } = new(500L << 30, 1000L << 30);

    protected override IDiskSpace? Disks => new FakeDisk(folder => RoomOf?.Invoke(folder) ?? Room);

    /// <summary>For a test with a disk for each folder.</summary>
    protected Func<string, DiskRoom?>? RoomOf { get; set; }

    private sealed class FakeDisk(Func<string, DiskRoom?> room) : IDiskSpace
    {
        public DiskRoom? Of(string folder) => room(folder);
    }

    protected async Task AddRobinAsync()
    {
        Robin = await PersonAsync("Robin");
        RobinsWorkspaceId = await WorkspaceAsync(Robin.User, RobinsWorkspace);
        RobinsPageId = await PageInAsync(Robin.User, RobinsWorkspaceId, RobinsPage);
    }

    protected async Task<Guid> WorkspaceAsync(SyncUser owner, string name)
    {
        var made = await owner.Http.PostJsonAsync("/api/workspaces", new { name });
        made.IsSuccessStatusCode.ShouldBeTrue();
        return await UseDbAsync(db => db.Workspaces.Where(w => w.OwnerId == owner.UserId && w.Name == name).Select(w => w.Id).SingleAsync());
    }

    protected static async Task<Guid> PageInAsync(SyncUser by, Guid workspaceId, string title, Guid? parentId = null, bool folder = false)
    {
        var response = await by.Http.PostJsonAsync($"/api/workspaces/{workspaceId}/pages", new { title, parentId, kind = folder ? "folder" : "page" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
    }

    protected static async Task TrashAsync(SyncUser by, Guid pageId) =>
        (await by.Http.PostJsonAsync($"/api/pages/{pageId}/trash")).IsSuccessStatusCode.ShouldBeTrue();

    protected async Task ShareWithJosAsync(Guid pageId)
    {
        var email = await UseDbAsync(db => db.Users.Where(u => u.Id == Jos.UserId).Select(u => u.Email).SingleAsync());
        (await Robin.User.Http.PostJsonAsync($"/api/pages/{pageId}/shares", new { email, role = "viewer" })).IsSuccessStatusCode.ShouldBeTrue();
    }

    protected Task MakeJosAMemberAsync() => UseDbAsync(db =>
    {
        db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = RobinsWorkspaceId, UserId = Jos.UserId, Role = WorkspaceRole.Viewer, CreatedAt = Time.GetUtcNow() });
        return db.SaveChangesAsync();
    });

    /// <summary>Changes of a page that compaction refused, as it leaves them.</summary>
    protected Task RefuseAsync(Guid pageId, Guid? userId, DateTimeOffset at, params int[] sizes) => UseDbAsync(async db =>
    {
        var last = await db.ArchivedPageUpdates.MaxAsync(a => (long?)a.Seq) ?? 1_000_000;
        db.ArchivedPageUpdates.AddRange(sizes.Select((size, index) => new ArchivedPageUpdate
        {
            Seq = last + index + 1,
            PageId = pageId,
            UserId = userId,
            Data = new byte[size],
            CreatedAt = at,
            ArchivedAt = at,
            RefusedAt = at.AddMinutes(index),
        }));
        return await db.SaveChangesAsync();
    });

    protected async Task<T> GetAsync<T>(string path) => (await Jos.Http.GetFromJsonAsync<T>($"/api/admin/{path}"))!;
}
