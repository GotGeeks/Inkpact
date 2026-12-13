using System.Data.Common;
using FsCheck;
using FsCheck.Fluent;
using Inkpact.Api.Permissions;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Inkpact.Api.Tests.Permissions;

/// <summary>
/// The effective role on a page (run 2.2): the highest of the workspace role and every share on the page or a page above
/// it whose creator is still a member with at least the shared role. The SQL function <c>page_role</c> and
/// <see cref="PermissionService"/>, against the real database.
/// </summary>
public class PageRoleTests(PostgresFixture postgres) : DatabaseTestBase(postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    private int _users;

    private User NewUser(InkpactDbContext db)
    {
        var user = new User { Email = $"person{++_users}@example.com", DisplayName = $"Person {_users}", CreatedAt = Now };
        db.Users.Add(user);
        return user;
    }

    private static Workspace NewWorkspace(InkpactDbContext db, User owner)
    {
        var workspace = new Workspace { Name = "Workspace", OwnerId = owner.Id, CreatedAt = Now };
        db.Workspaces.Add(workspace);
        db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = workspace.Id, UserId = owner.Id, Role = WorkspaceRole.Owner, CreatedAt = Now });
        return workspace;
    }

    private static void AddMember(InkpactDbContext db, Workspace workspace, User user, WorkspaceRole role)
    {
        if (role != WorkspaceRole.None)
        {
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = workspace.Id, UserId = user.Id, Role = role, CreatedAt = Now });
        }
    }

    private static Page NewPage(InkpactDbContext db, Workspace workspace, Page? parent, string key = "a0", DateTimeOffset? deletedAt = null)
    {
        var page = new Page
        {
            WorkspaceId = workspace.Id,
            ParentId = parent?.Id,
            Title = "Page",
            SortKey = key,
            CreatedAt = Now,
            UpdatedAt = Now,
            DeletedAt = deletedAt,
        };
        db.Pages.Add(page);
        return page;
    }

    private static void Share(InkpactDbContext db, Page page, User to, WorkspaceRole role, User by)
    {
        if (role != WorkspaceRole.None)
        {
            db.PageShares.Add(new PageShare { PageId = page.Id, UserId = to.Id, Role = role, CreatedById = by.Id, CreatedAt = Now, UpdatedAt = Now });
        }
    }

    private async Task<WorkspaceRole> RoleAsync(Guid userId, Guid pageId)
    {
        await using var db = CreateContext();
        return await new PermissionService(db).GetPageRoleAsync(userId, pageId);
    }

    private async Task<WorkspaceRole> SqlRoleAsync(Guid userId, Guid pageId)
    {
        await using var db = CreateContext();
        return (WorkspaceRole)await db.Database.SqlQuery<int>($"""SELECT page_role({userId}, {pageId}) AS "Value" """).SingleAsync();
    }

    // ---- every combination -------------------------------------------------------------------------------------------

    private enum Creator
    {
        Editor,
        MadeViewer,
        Removed,
    }

    private static readonly WorkspaceRole[] MemberRoles = [WorkspaceRole.None, WorkspaceRole.Viewer, WorkspaceRole.Editor, WorkspaceRole.Owner];

    private static readonly WorkspaceRole[] ShareRoles = [WorkspaceRole.None, WorkspaceRole.Viewer, WorkspaceRole.Editor];

    private static WorkspaceRole Counting(WorkspaceRole share, Creator creator) => creator switch
    {
        Creator.Editor => share,
        Creator.MadeViewer => share <= WorkspaceRole.Viewer ? share : WorkspaceRole.None,
        _ => WorkspaceRole.None,
    };

    [Fact]
    public async Task The_role_is_the_highest_grant_that_counts_for_every_combination()
    {
        // The caller's workspace role × a share on the page × a share on its grandparent × what became of the shares'
        // creator: 4 × 3 × 3 × 3 = 108 rows, each in a workspace of its own.
        var rows = new List<(string Name, Guid User, Guid Page, Guid Parent, WorkspaceRole Page_, WorkspaceRole Parent_)>();
        await using (var db = CreateContext())
        {
            foreach (var member in MemberRoles)
            {
                foreach (var onPage in ShareRoles)
                {
                    foreach (var onGrandparent in ShareRoles)
                    {
                        foreach (var creator in Enum.GetValues<Creator>())
                        {
                            var owner = NewUser(db);
                            var sharer = NewUser(db);
                            var caller = member == WorkspaceRole.Owner ? owner : NewUser(db);
                            var workspace = NewWorkspace(db, owner);
                            if (member != WorkspaceRole.Owner)
                            {
                                AddMember(db, workspace, caller, member);
                            }

                            AddMember(db, workspace, sharer, creator switch
                            {
                                Creator.Editor => WorkspaceRole.Editor,
                                Creator.MadeViewer => WorkspaceRole.Viewer,
                                _ => WorkspaceRole.None,
                            });
                            var grandparent = NewPage(db, workspace, null);
                            var parent = NewPage(db, workspace, grandparent);
                            var page = NewPage(db, workspace, parent);
                            Share(db, page, caller, onPage, sharer);
                            Share(db, grandparent, caller, onGrandparent, sharer);

                            var fromGrandparent = Counting(onGrandparent, creator);
                            var expectedPage = new[] { member, Counting(onPage, creator), fromGrandparent }.Max();
                            var expectedParent = new[] { member, fromGrandparent }.Max();
                            rows.Add(($"member {member}, page share {onPage}, grandparent share {onGrandparent}, creator {creator}",
                                caller.Id, page.Id, parent.Id, expectedPage, expectedParent));
                        }
                    }
                }
            }

            await db.SaveChangesAsync();
        }

        rows.Count.ShouldBe(108);
        var wrong = new List<string>();
        foreach (var row in rows)
        {
            Check(row.Name + " (page, service)", await RoleAsync(row.User, row.Page), row.Page_);
            Check(row.Name + " (page, function)", await SqlRoleAsync(row.User, row.Page), row.Page_);
            Check(row.Name + " (parent, service)", await RoleAsync(row.User, row.Parent), row.Parent_);
        }

        wrong.ShouldBeEmpty();

        void Check(string name, WorkspaceRole actual, WorkspaceRole expected)
        {
            if (actual != expected)
            {
                wrong.Add($"{name}: {actual}, expected {expected}");
            }
        }
    }

    // ---- the cases around it -----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_share_on_a_sibling_a_child_or_to_someone_else_gives_nothing()
    {
        Guid caller, page;
        await using (var db = CreateContext())
        {
            var owner = NewUser(db);
            var guest = NewUser(db);
            var other = NewUser(db);
            var workspace = NewWorkspace(db, owner);
            var parent = NewPage(db, workspace, null);
            var target = NewPage(db, workspace, parent, "a0");
            var sibling = NewPage(db, workspace, parent, "a1");
            var child = NewPage(db, workspace, target);
            Share(db, sibling, guest, WorkspaceRole.Editor, owner);
            Share(db, child, guest, WorkspaceRole.Editor, owner);
            Share(db, parent, other, WorkspaceRole.Editor, owner);
            await db.SaveChangesAsync();
            (caller, page) = (guest.Id, target.Id);
        }

        (await RoleAsync(caller, page)).ShouldBe(WorkspaceRole.None);
        (await SqlRoleAsync(caller, page)).ShouldBe(WorkspaceRole.None);
    }

    [Fact]
    public async Task A_share_on_a_page_in_the_trash_still_counts()
    {
        Guid caller, page, below;
        await using (var db = CreateContext())
        {
            var owner = NewUser(db);
            var guest = NewUser(db);
            var workspace = NewWorkspace(db, owner);
            var trashed = NewPage(db, workspace, null, deletedAt: Now);
            var child = NewPage(db, workspace, trashed);
            Share(db, trashed, guest, WorkspaceRole.Viewer, owner);
            await db.SaveChangesAsync();
            (caller, page, below) = (guest.Id, trashed.Id, child.Id);
        }

        (await RoleAsync(caller, page)).ShouldBe(WorkspaceRole.Viewer);
        (await RoleAsync(caller, below)).ShouldBe(WorkspaceRole.Viewer);
    }

    [Fact]
    public async Task A_page_that_does_not_exist_gives_no_role_also_to_someone_with_shares()
    {
        Guid caller;
        await using (var db = CreateContext())
        {
            var owner = NewUser(db);
            var guest = NewUser(db);
            var workspace = NewWorkspace(db, owner);
            Share(db, NewPage(db, workspace, null), guest, WorkspaceRole.Editor, owner);
            await db.SaveChangesAsync();
            caller = guest.Id;
        }

        (await RoleAsync(caller, Guid.NewGuid())).ShouldBe(WorkspaceRole.None);
        (await SqlRoleAsync(caller, Guid.NewGuid())).ShouldBe(WorkspaceRole.None);
    }

    [Fact]
    public async Task A_page_moved_out_of_a_shared_notebook_keeps_only_its_own_share_and_one_moved_in_gains_the_notebooks()
    {
        Guid caller, kept, plain, outside;
        Guid notebookId;
        await using (var db = CreateContext())
        {
            var owner = NewUser(db);
            var guest = NewUser(db);
            var workspace = NewWorkspace(db, owner);
            var notebook = NewPage(db, workspace, null, "a0");
            var other = NewPage(db, workspace, null, "a1");
            var withShare = NewPage(db, workspace, notebook, "a0");
            var withoutShare = NewPage(db, workspace, notebook, "a1");
            var elsewhere = NewPage(db, workspace, other, "b0");
            Share(db, notebook, guest, WorkspaceRole.Viewer, owner);
            Share(db, withShare, guest, WorkspaceRole.Editor, owner);
            await db.SaveChangesAsync();
            (caller, kept, plain, outside, notebookId) = (guest.Id, withShare.Id, withoutShare.Id, elsewhere.Id, notebook.Id);

            (await RoleAsync(caller, plain)).ShouldBe(WorkspaceRole.Viewer);
            (await RoleAsync(caller, outside)).ShouldBe(WorkspaceRole.None);

            var otherId = other.Id;
            await db.Pages.Where(p => p.Id == kept || p.Id == plain).ExecuteUpdateAsync(set => set.SetProperty(p => p.ParentId, otherId));
            await db.Pages.Where(p => p.Id == outside).ExecuteUpdateAsync(set => set.SetProperty(p => p.ParentId, notebookId));
        }

        (await RoleAsync(caller, kept)).ShouldBe(WorkspaceRole.Editor);
        (await RoleAsync(caller, plain)).ShouldBe(WorkspaceRole.None);
        (await RoleAsync(caller, outside)).ShouldBe(WorkspaceRole.Viewer);
    }

    [Fact]
    public async Task A_share_counts_again_when_its_creator_is_made_editor_again()
    {
        Guid caller, page, sharerId, workspaceId;
        await using (var db = CreateContext())
        {
            var owner = NewUser(db);
            var sharer = NewUser(db);
            var guest = NewUser(db);
            var workspace = NewWorkspace(db, owner);
            AddMember(db, workspace, sharer, WorkspaceRole.Viewer);
            var shared = NewPage(db, workspace, null);
            Share(db, shared, guest, WorkspaceRole.Editor, sharer);
            await db.SaveChangesAsync();
            (caller, page, sharerId, workspaceId) = (guest.Id, shared.Id, sharer.Id, workspace.Id);
        }

        (await RoleAsync(caller, page)).ShouldBe(WorkspaceRole.None);
        await using (var db = CreateContext())
        {
            await db.WorkspaceMembers.Where(m => m.UserId == sharerId && m.WorkspaceId == workspaceId)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Editor));
        }

        (await RoleAsync(caller, page)).ShouldBe(WorkspaceRole.Editor);
    }

    [Fact]
    public async Task A_shares_creator_from_another_workspace_does_not_make_it_count()
    {
        // Membership of the page's own workspace is what counts, not of any workspace.
        Guid caller, page;
        await using (var db = CreateContext())
        {
            var owner = NewUser(db);
            var stranger = NewUser(db);
            var guest = NewUser(db);
            var workspace = NewWorkspace(db, owner);
            NewWorkspace(db, stranger);
            var shared = NewPage(db, workspace, null);
            Share(db, shared, guest, WorkspaceRole.Editor, stranger);
            await db.SaveChangesAsync();
            (caller, page) = (guest.Id, shared.Id);
        }

        (await RoleAsync(caller, page)).ShouldBe(WorkspaceRole.None);
    }

    [Fact]
    public async Task One_share_per_person_per_page()
    {
        await using var db = CreateContext();
        var owner = NewUser(db);
        var guest = NewUser(db);
        var workspace = NewWorkspace(db, owner);
        var page = NewPage(db, workspace, null);
        Share(db, page, guest, WorkspaceRole.Viewer, owner);
        await db.SaveChangesAsync();

        Share(db, page, guest, WorkspaceRole.Editor, owner);
        await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Shares_go_with_their_page_and_with_either_account()
    {
        await using var db = CreateContext();
        var owner = NewUser(db);
        var sharer = NewUser(db);
        var guest = NewUser(db);
        var workspace = NewWorkspace(db, owner);
        var page = NewPage(db, workspace, null);
        var other = NewPage(db, workspace, null, "a1");
        Share(db, page, guest, WorkspaceRole.Viewer, owner);
        Share(db, other, guest, WorkspaceRole.Viewer, sharer);
        Share(db, other, sharer, WorkspaceRole.Viewer, owner);
        await db.SaveChangesAsync();

        await db.Users.Where(u => u.Id == sharer.Id).ExecuteDeleteAsync();
        (await db.PageShares.CountAsync()).ShouldBe(1);
        await db.Pages.Where(p => p.Id == page.Id).ExecuteDeleteAsync();
        (await db.PageShares.CountAsync()).ShouldBe(0);
    }

    // ---- the service -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_answer_is_remembered_for_the_rest_of_the_request()
    {
        Guid caller, page;
        await using (var db = CreateContext())
        {
            var owner = NewUser(db);
            var guest = NewUser(db);
            var workspace = NewWorkspace(db, owner);
            var shared = NewPage(db, workspace, null);
            Share(db, shared, guest, WorkspaceRole.Editor, owner);
            await db.SaveChangesAsync();
            (caller, page) = (guest.Id, shared.Id);
        }

        await using var request = CreateContext();
        var permissions = new PermissionService(request);
        (await permissions.GetPageRoleAsync(caller, page)).ShouldBe(WorkspaceRole.Editor);
        await using (var other = CreateContext())
        {
            await other.PageShares.ExecuteDeleteAsync();
        }

        (await permissions.GetPageRoleAsync(caller, page)).ShouldBe(WorkspaceRole.Editor);
        (await RoleAsync(caller, page)).ShouldBe(WorkspaceRole.None);
    }

    [Theory]
    [InlineData(WorkspaceRole.Owner, 2)]
    [InlineData(WorkspaceRole.Editor, 2)]
    [InlineData(WorkspaceRole.Viewer, 3)]
    public async Task A_member_without_shares_is_answered_without_the_recursive_query(WorkspaceRole role, int queries)
    {
        Guid caller, page;
        await using (var db = CreateContext())
        {
            var owner = NewUser(db);
            var member = role == WorkspaceRole.Owner ? owner : NewUser(db);
            var workspace = NewWorkspace(db, owner);
            if (role != WorkspaceRole.Owner)
            {
                AddMember(db, workspace, member, role);
            }

            var shared = NewPage(db, workspace, null);
            // A share to the owner or an editor gives nothing a share can: it is never looked at for them.
            Share(db, shared, member, WorkspaceRole.Editor, owner);
            await db.SaveChangesAsync();
            if (role == WorkspaceRole.Viewer)
            {
                await db.PageShares.ExecuteDeleteAsync();
            }

            (caller, page) = (member.Id, shared.Id);
        }

        var counter = new CommandCounter();
        await using var request = new InkpactDbContext(new DbContextOptionsBuilder<InkpactDbContext>()
            .UseNpgsql(ConnectionString).AddInterceptors(counter).Options);
        (await new PermissionService(request).GetPageRoleAsync(caller, page)).ShouldBe(role);

        // Before run 2.2: the page's workspace and the membership. A viewer also asks whether they have a share.
        counter.Commands.Count.ShouldBe(queries);
        counter.Commands.ShouldNotContain(c => c.Contains("page_role"));
    }

    [Fact]
    public async Task The_place_role_is_the_workspace_role_at_the_top_and_the_parents_role_below()
    {
        Guid caller, workspaceId, shared, unshared;
        await using (var db = CreateContext())
        {
            var owner = NewUser(db);
            var guest = NewUser(db);
            var workspace = NewWorkspace(db, owner);
            var notebook = NewPage(db, workspace, null, "a0");
            var other = NewPage(db, workspace, null, "a1");
            Share(db, notebook, guest, WorkspaceRole.Editor, owner);
            await db.SaveChangesAsync();
            (caller, workspaceId, shared, unshared) = (guest.Id, workspace.Id, notebook.Id, other.Id);
        }

        await using var request = CreateContext();
        var permissions = new PermissionService(request);
        (await permissions.GetPlaceRoleAsync(caller, workspaceId, null)).ShouldBe(WorkspaceRole.None);
        (await permissions.GetPlaceRoleAsync(caller, workspaceId, shared)).ShouldBe(WorkspaceRole.Editor);
        (await permissions.GetPlaceRoleAsync(caller, workspaceId, unshared)).ShouldBe(WorkspaceRole.None);
    }

    [Fact]
    public async Task Locking_a_page_role_requires_a_transaction()
    {
        await using var db = CreateContext();
        await Should.ThrowAsync<InvalidOperationException>(() => new PermissionService(db).LockPageRoleAsync(Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public async Task A_locked_page_role_holds_off_removing_the_share_or_the_creators_membership_until_the_commit()
    {
        Guid caller, page, sharerId, workspaceId;
        await using (var db = CreateContext())
        {
            var owner = NewUser(db);
            var sharer = NewUser(db);
            var guest = NewUser(db);
            var workspace = NewWorkspace(db, owner);
            AddMember(db, workspace, sharer, WorkspaceRole.Editor);
            var notebook = NewPage(db, workspace, null);
            var child = NewPage(db, workspace, notebook);
            Share(db, notebook, guest, WorkspaceRole.Editor, sharer);
            await db.SaveChangesAsync();
            (caller, page, sharerId, workspaceId) = (guest.Id, child.Id, sharer.Id, workspace.Id);
        }

        await using var request = CreateContext();
        await using var transaction = await request.Database.BeginTransactionAsync();
        (await new PermissionService(request).LockPageRoleAsync(caller, page)).ShouldBe(WorkspaceRole.Editor);

        await using var revoker = CreateContext();
        var revoking = revoker.PageShares.Where(s => s.UserId == caller).ExecuteDeleteAsync();
        await using var remover = CreateContext();
        var removing = remover.WorkspaceMembers.Where(m => m.UserId == sharerId && m.WorkspaceId == workspaceId).ExecuteDeleteAsync();
        try
        {
            (await Task.WhenAny(revoking, removing, Task.Delay(250))).ShouldNotBe(revoking);
            revoking.IsCompleted.ShouldBeFalse();
            removing.IsCompleted.ShouldBeFalse();
        }
        finally
        {
            await transaction.CommitAsync();
        }

        (await revoking).ShouldBe(1);
        (await removing).ShouldBe(1);
        (await RoleAsync(caller, page)).ShouldBe(WorkspaceRole.None);
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    // ---- what a person sees (run 2.3) --------------------------------------------------------------------------------

    private async Task<Guid[]> VisibleAsync(Guid userId, Guid workspaceId)
    {
        await using var db = CreateContext();
        return await db.Database.SqlQuery<Guid>($"""SELECT page_id AS "Value" FROM visible_pages({userId}, {workspaceId})""").ToArrayAsync();
    }

    private async Task<Guid[]> VisibleLiveAsync(Guid userId, Guid workspaceId)
    {
        await using var db = CreateContext();
        return await db.Database.SqlQuery<Guid>($"""SELECT page_id AS "Value" FROM visible_live_pages({userId}, {workspaceId})""").ToArrayAsync();
    }

    private sealed record Notebook(Guid Guest, Guid Workspace, Guid Sharer, Guid Root, Guid Child, Guid Grandchild, Guid Sibling, Guid Elsewhere);

    /// <summary>
    /// A notebook with a child and a grandchild, a page beside it and a page of its own at the top, and a guest who is not a
    /// member, with a share (made by a workspace editor) on the child unless <paramref name="shareRole"/> is none.
    /// </summary>
    private async Task<Notebook> NotebookAsync(WorkspaceRole shareRole = WorkspaceRole.Viewer, WorkspaceRole sharerRole = WorkspaceRole.Editor)
    {
        await using var db = CreateContext();
        var owner = NewUser(db);
        var sharer = NewUser(db);
        var guest = NewUser(db);
        var workspace = NewWorkspace(db, owner);
        AddMember(db, workspace, sharer, sharerRole);
        var root = NewPage(db, workspace, null, "a0");
        var child = NewPage(db, workspace, root, "a0");
        var grandchild = NewPage(db, workspace, child, "a0");
        var sibling = NewPage(db, workspace, root, "a1");
        var elsewhere = NewPage(db, workspace, null, "a1");
        Share(db, child, guest, shareRole, sharer);
        await db.SaveChangesAsync();
        return new Notebook(guest.Id, workspace.Id, sharer.Id, root.Id, child.Id, grandchild.Id, sibling.Id, elsewhere.Id);
    }

    [Fact]
    public async Task A_share_reaches_its_page_and_everything_below_it_and_nothing_above_or_beside()
    {
        var n = await NotebookAsync();

        (await VisibleAsync(n.Guest, n.Workspace)).ShouldBe([n.Child, n.Grandchild], ignoreOrder: true);
        (await VisibleLiveAsync(n.Guest, n.Workspace)).ShouldBe([n.Child, n.Grandchild], ignoreOrder: true);
    }

    [Fact]
    public async Task Someone_with_no_share_sees_nothing_and_a_member_sees_the_whole_workspace()
    {
        var n = await NotebookAsync(WorkspaceRole.None);
        Guid member;
        await using (var db = CreateContext())
        {
            member = await db.Users.Where(u => u.Id == n.Guest).Select(u => u.Id).SingleAsync();
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = n.Workspace, UserId = member, Role = WorkspaceRole.Viewer, CreatedAt = Now });
            await db.SaveChangesAsync();
        }

        (await VisibleAsync(Guid.NewGuid(), n.Workspace)).ShouldBeEmpty();
        (await VisibleLiveAsync(Guid.NewGuid(), n.Workspace)).ShouldBeEmpty();
        (await VisibleLiveAsync(member, n.Workspace)).Length.ShouldBe(5);
    }

    [Fact]
    public async Task A_share_whose_creator_lost_the_role_reaches_nothing()
    {
        var n = await NotebookAsync(WorkspaceRole.Editor);
        await using (var db = CreateContext())
        {
            await db.WorkspaceMembers.Where(m => m.UserId == n.Sharer).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Viewer));
        }

        (await VisibleAsync(n.Guest, n.Workspace)).ShouldBeEmpty();

        await using (var db = CreateContext())
        {
            await db.WorkspaceMembers.Where(m => m.UserId == n.Sharer).ExecuteDeleteAsync();
        }

        (await VisibleAsync(n.Guest, n.Workspace)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_page_in_the_trash_is_reached_but_not_live_and_neither_is_what_is_below_it()
    {
        var n = await NotebookAsync();
        await using (var db = CreateContext())
        {
            await db.Pages.Where(p => p.Id == n.Child).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, Now));
        }

        (await VisibleAsync(n.Guest, n.Workspace)).ShouldBe([n.Child, n.Grandchild], ignoreOrder: true);
        (await VisibleLiveAsync(n.Guest, n.Workspace)).ShouldBeEmpty();

        await using (var db = CreateContext())
        {
            await db.Pages.Where(p => p.Id == n.Child).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, (DateTimeOffset?)null));
            await db.Pages.Where(p => p.Id == n.Grandchild).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, Now));
        }

        (await VisibleLiveAsync(n.Guest, n.Workspace)).ShouldBe([n.Child]);
    }

    [Fact]
    public async Task A_page_moved_out_of_the_shared_notebook_is_no_longer_seen_and_one_moved_in_is()
    {
        var n = await NotebookAsync();
        await using (var db = CreateContext())
        {
            await db.Pages.Where(p => p.Id == n.Grandchild).ExecuteUpdateAsync(set => set.SetProperty(p => p.ParentId, (Guid?)null).SetProperty(p => p.SortKey, "b0"));
            await db.Pages.Where(p => p.Id == n.Elsewhere).ExecuteUpdateAsync(set => set.SetProperty(p => p.ParentId, n.Child));
        }

        (await VisibleLiveAsync(n.Guest, n.Workspace)).ShouldBe([n.Child, n.Elsewhere], ignoreOrder: true);
    }

    [Fact]
    public async Task Shares_of_one_workspace_never_show_pages_of_another()
    {
        var n = await NotebookAsync();
        var other = await NotebookAsync(WorkspaceRole.None);

        (await VisibleLiveAsync(n.Guest, other.Workspace)).ShouldBeEmpty();
        (await VisibleLiveAsync(other.Guest, n.Workspace)).ShouldBeEmpty();
    }

    // ---- against a model ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Random trees of up to 25 pages, four people with random memberships, random shares by random creators and random
    /// moves: the function and the service give what a plain model of the rules gives, for every person and page.
    /// </summary>
    [Fact]
    public void The_role_always_matches_a_plain_model_of_the_rules()
    {
        var seeds = Arb.From(Gen.Choose(0, int.MaxValue), _ => []);
        var config = Config.QuickThrowOnFailure.WithMaxTest(30).WithQuietOnSuccess(true);

        Check.One(config, Prop.ForAll(seeds, seed => MatchesModelAsync(seed).GetAwaiter().GetResult()));
    }

    private sealed record ModelShare(int Page, int Person, WorkspaceRole Role, int Creator);

    private async Task<bool> MatchesModelAsync(int seed)
    {
        var random = new Random(seed);
        const int people = 5; // person 0 owns the workspace
        var pageCount = random.Next(1, 26);
        var parents = new int?[pageCount];
        for (var i = 1; i < pageCount; i++)
        {
            parents[i] = random.Next(3) == 0 ? null : random.Next(i);
        }

        var members = new WorkspaceRole[people];
        members[0] = WorkspaceRole.Owner;
        for (var p = 1; p < people; p++)
        {
            members[p] = (WorkspaceRole)random.Next(3);
        }

        var shares = new Dictionary<(int Page, int Person), ModelShare>();
        for (var s = random.Next(0, 12); s > 0; s--)
        {
            var share = new ModelShare(random.Next(pageCount), random.Next(people), (WorkspaceRole)random.Next(1, 3), random.Next(people));
            shares[(share.Page, share.Person)] = share;
        }

        // Moves: a page goes under one that is not below it, or to the top.
        for (var m = random.Next(0, 6); m > 0 && pageCount > 1; m--)
        {
            var page = random.Next(pageCount);
            var target = random.Next(-1, pageCount);
            if (target == -1)
            {
                parents[page] = null;
            }
            else if (!IsAtOrBelow(target, page, parents))
            {
                parents[page] = target;
            }
        }

        var userIds = new Guid[people];
        var pageIds = new Guid[pageCount];
        Guid workspaceId;
        await using (var db = CreateContext())
        {
            var users = Enumerable.Range(0, people).Select(_ => NewUser(db)).ToArray();
            var workspace = NewWorkspace(db, users[0]);
            for (var p = 1; p < people; p++)
            {
                AddMember(db, workspace, users[p], members[p]);
            }

            var pages = new Page[pageCount];
            for (var i = 0; i < pageCount; i++)
            {
                pages[i] = NewPage(db, workspace, null, $"a{i}");
            }

            await db.SaveChangesAsync();
            for (var i = 0; i < pageCount; i++)
            {
                pages[i].ParentId = parents[i] is { } parent ? pages[parent].Id : null;
            }

            foreach (var share in shares.Values)
            {
                Share(db, pages[share.Page], users[share.Person], share.Role, users[share.Creator]);
            }

            await db.SaveChangesAsync();
            userIds = users.Select(u => u.Id).ToArray();
            pageIds = pages.Select(p => p.Id).ToArray();
            workspaceId = workspace.Id;
        }

        await using var request = CreateContext();
        var permissions = new PermissionService(request);
        for (var person = 0; person < people; person++)
        {
            for (var page = 0; page < pageCount; page++)
            {
                var expected = Model(person, page);
                if (await permissions.GetPageRoleAsync(userIds[person], pageIds[page]) != expected
                    || await SqlRoleAsync(userIds[person], pageIds[page]) != expected)
                {
                    throw new ShouldAssertException($"seed {seed}: person {person} on page {page} should be {expected}");
                }
            }

            // What the lists show (run 2.3): a member sees every page (none is in the trash here), anyone else exactly the
            // pages they have a role on.
            var shown = (await VisibleLiveAsync(userIds[person], workspaceId)).ToHashSet();
            var reached = (await VisibleAsync(userIds[person], workspaceId)).ToHashSet();
            for (var page = 0; page < pageCount; page++)
            {
                var wanted = members[person] != WorkspaceRole.None || Model(person, page) > WorkspaceRole.None;
                if (shown.Contains(pageIds[page]) != wanted)
                {
                    throw new ShouldAssertException($"seed {seed}: person {person} should{(wanted ? "" : " not")} see page {page}");
                }

                if (members[person] == WorkspaceRole.None && reached.Contains(pageIds[page]) != wanted)
                {
                    throw new ShouldAssertException($"seed {seed}: the shares should{(wanted ? "" : " not")} reach page {page} for person {person}");
                }
            }
        }

        return true;

        WorkspaceRole Model(int person, int page)
        {
            var role = members[person];
            for (int? at = page; at is { } here; at = parents[here])
            {
                foreach (var share in shares.Values.Where(s => s.Page == here && s.Person == person))
                {
                    if (members[share.Creator] >= share.Role && share.Role > role)
                    {
                        role = share.Role;
                    }
                }
            }

            return role;
        }
    }

    private static bool IsAtOrBelow(int page, int ancestor, int?[] parents)
    {
        for (int? at = page; at is { } here; at = parents[here])
        {
            if (here == ancestor)
            {
                return true;
            }
        }

        return false;
    }
}
