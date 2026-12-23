using FsCheck;
using FsCheck.Fluent;
using Inkpact.Api.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Tests.ShareLinks;

/// <summary>
/// What a share link gives on a page (run 2.4): the SQL function <c>link_role</c> and <see cref="LinkPermissions"/>, against
/// the real database. The link's role, while it is not revoked or expired, its creator is still a member with at least that
/// role, the page is the link's page or below it, and no page up to the top of the tree is in the trash.
/// </summary>
public class LinkRoleTests(PostgresFixture postgres) : DatabaseTestBase(postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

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

    private static Page NewPage(InkpactDbContext db, Workspace workspace, Page? parent, string key = "a0")
    {
        var page = new Page { WorkspaceId = workspace.Id, ParentId = parent?.Id, Title = "Page", SortKey = key, CreatedAt = Now, UpdatedAt = Now };
        db.Pages.Add(page);
        return page;
    }

    private static LinkShare NewLink(InkpactDbContext db, Page page, WorkspaceRole role, User creator, DateTimeOffset? expiresAt = null, bool revoked = false)
    {
        var link = new LinkShare
        {
            PageId = page.Id,
            Role = role,
            TokenHash = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32),
            ExpiresAt = expiresAt,
            CreatedById = creator.Id,
            CreatedAt = Now,
            RevokedAt = revoked ? Now : null,
        };
        db.LinkShares.Add(link);
        return link;
    }

    private async Task<WorkspaceRole> SqlRoleAsync(Guid linkId, Guid pageId, DateTimeOffset at)
    {
        await using var db = CreateContext();
        return (WorkspaceRole)await db.Database.SqlQuery<int>($"""SELECT link_role({linkId}, {pageId}, {at}) AS "Value" """).SingleAsync();
    }

    private async Task<WorkspaceRole> ServiceRoleAsync(Guid linkId, Guid pageId, DateTimeOffset at)
    {
        await using var db = CreateContext();
        return await new LinkPermissions(db, new MutableTimeProvider(at), new LinkCookies(CookieSecurePolicy.None)).GetPageRoleAsync(linkId, pageId);
    }

    /// <summary>Both ways of asking, which must agree.</summary>
    private async Task<WorkspaceRole> RoleAsync(Guid linkId, Guid pageId, DateTimeOffset? at = null)
    {
        var sql = await SqlRoleAsync(linkId, pageId, at ?? Now);
        (await ServiceRoleAsync(linkId, pageId, at ?? Now)).ShouldBe(sql);
        return sql;
    }

    /// <summary>A workspace with a notebook, its child and grandchild, a sibling of the notebook and a link on the child.</summary>
    private sealed record Tree(Guid Workspace, Guid Creator, Guid Notebook, Guid Child, Guid Grandchild, Guid Sibling, Guid Link);

    private async Task<Tree> TreeAsync(
        WorkspaceRole linkRole = WorkspaceRole.Viewer,
        WorkspaceRole creatorRole = WorkspaceRole.Editor,
        DateTimeOffset? expiresAt = null,
        bool revoked = false)
    {
        await using var db = CreateContext();
        var owner = NewUser(db);
        var workspace = NewWorkspace(db, owner);
        var creator = NewUser(db);
        db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = workspace.Id, UserId = creator.Id, Role = creatorRole, CreatedAt = Now });
        var notebook = NewPage(db, workspace, null, "a0");
        var sibling = NewPage(db, workspace, null, "a1");
        await db.SaveChangesAsync();
        var child = NewPage(db, workspace, notebook);
        await db.SaveChangesAsync();
        var grandchild = NewPage(db, workspace, child);
        var link = NewLink(db, child, linkRole, creator, expiresAt, revoked);
        await db.SaveChangesAsync();
        return new Tree(workspace.Id, creator.Id, notebook.Id, child.Id, grandchild.Id, sibling.Id, link.Id);
    }

    // ---- where a link reaches ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(WorkspaceRole.Viewer)]
    [InlineData(WorkspaceRole.Editor)]
    public async Task A_link_gives_its_role_on_its_page_and_every_page_below_it(WorkspaceRole role)
    {
        var t = await TreeAsync(linkRole: role);

        (await RoleAsync(t.Link, t.Child)).ShouldBe(role);
        (await RoleAsync(t.Link, t.Grandchild)).ShouldBe(role);
    }

    [Fact]
    public async Task A_link_gives_nothing_above_beside_or_outside_its_page()
    {
        var t = await TreeAsync();
        Guid elsewhere;
        await using (var db = CreateContext())
        {
            var other = NewWorkspace(db, NewUser(db));
            elsewhere = NewPage(db, other, null).Id;
            await db.SaveChangesAsync();
        }

        (await RoleAsync(t.Link, t.Notebook)).ShouldBe(WorkspaceRole.None);
        (await RoleAsync(t.Link, t.Sibling)).ShouldBe(WorkspaceRole.None);
        (await RoleAsync(t.Link, elsewhere)).ShouldBe(WorkspaceRole.None);
        (await RoleAsync(t.Link, Guid.NewGuid())).ShouldBe(WorkspaceRole.None);
        (await RoleAsync(Guid.NewGuid(), t.Child)).ShouldBe(WorkspaceRole.None);
    }

    // ---- when it stops -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_revoked_link_gives_nothing()
    {
        var t = await TreeAsync(revoked: true);

        (await RoleAsync(t.Link, t.Child)).ShouldBe(WorkspaceRole.None);
        (await RoleAsync(t.Link, t.Grandchild)).ShouldBe(WorkspaceRole.None);
    }

    [Fact]
    public async Task A_link_works_until_the_moment_it_expires()
    {
        var t = await TreeAsync(expiresAt: Now.AddHours(1));

        (await RoleAsync(t.Link, t.Child, Now)).ShouldBe(WorkspaceRole.Viewer);
        (await RoleAsync(t.Link, t.Child, Now.AddHours(1).AddTicks(-10))).ShouldBe(WorkspaceRole.Viewer);
        (await RoleAsync(t.Link, t.Child, Now.AddHours(1))).ShouldBe(WorkspaceRole.None);
        (await RoleAsync(t.Link, t.Grandchild, Now.AddDays(1))).ShouldBe(WorkspaceRole.None);
    }

    [Theory]
    [InlineData(WorkspaceRole.Viewer, WorkspaceRole.Owner, WorkspaceRole.Viewer)]
    [InlineData(WorkspaceRole.Editor, WorkspaceRole.Owner, WorkspaceRole.Editor)]
    [InlineData(WorkspaceRole.Editor, WorkspaceRole.Editor, WorkspaceRole.Editor)]
    [InlineData(WorkspaceRole.Viewer, WorkspaceRole.Viewer, WorkspaceRole.Viewer)]
    [InlineData(WorkspaceRole.Editor, WorkspaceRole.Viewer, WorkspaceRole.None)]
    [InlineData(WorkspaceRole.Editor, WorkspaceRole.None, WorkspaceRole.None)]
    [InlineData(WorkspaceRole.Viewer, WorkspaceRole.None, WorkspaceRole.None)]
    public async Task A_link_never_gives_more_than_its_creator_has(WorkspaceRole linkRole, WorkspaceRole creatorRole, WorkspaceRole expected)
    {
        var t = await TreeAsync(linkRole: linkRole, creatorRole: creatorRole == WorkspaceRole.None ? WorkspaceRole.Editor : creatorRole);
        if (creatorRole == WorkspaceRole.None)
        {
            await using var db = CreateContext();
            await db.WorkspaceMembers.Where(m => m.UserId == t.Creator).ExecuteDeleteAsync();
        }

        (await RoleAsync(t.Link, t.Child)).ShouldBe(expected);
        (await RoleAsync(t.Link, t.Grandchild)).ShouldBe(expected);
    }

    [Fact]
    public async Task A_creator_who_loses_the_role_and_gets_it_back_switches_the_link_off_and_on()
    {
        var t = await TreeAsync(linkRole: WorkspaceRole.Editor);

        await using var db = CreateContext();
        await db.WorkspaceMembers.Where(m => m.UserId == t.Creator).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Viewer));
        (await RoleAsync(t.Link, t.Child)).ShouldBe(WorkspaceRole.None);

        await db.WorkspaceMembers.Where(m => m.UserId == t.Creator).ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, WorkspaceRole.Editor));
        (await RoleAsync(t.Link, t.Child)).ShouldBe(WorkspaceRole.Editor);
    }

    [Fact]
    public async Task A_creator_who_is_blocked_switches_the_link_off_and_unblocked_on()
    {
        var t = await TreeAsync(linkRole: WorkspaceRole.Editor);

        await using var db = CreateContext();
        await db.Users.Where(u => u.Id == t.Creator).ExecuteUpdateAsync(set => set.SetProperty(u => u.BlockedAt, Now));
        (await RoleAsync(t.Link, t.Child)).ShouldBe(WorkspaceRole.None);
        (await RoleAsync(t.Link, t.Grandchild)).ShouldBe(WorkspaceRole.None);

        await db.Users.Where(u => u.Id == t.Creator).ExecuteUpdateAsync(set => set.SetProperty(u => u.BlockedAt, (DateTimeOffset?)null));
        (await RoleAsync(t.Link, t.Child)).ShouldBe(WorkspaceRole.Editor);
    }

    [Fact]
    public async Task A_creator_who_is_a_member_of_another_workspace_only_gives_nothing()
    {
        var t = await TreeAsync();
        await using var db = CreateContext();
        var other = NewWorkspace(db, NewUser(db));
        db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = other.Id, UserId = t.Creator, Role = WorkspaceRole.Owner, CreatedAt = Now });
        await db.SaveChangesAsync();
        await db.WorkspaceMembers.Where(m => m.UserId == t.Creator && m.WorkspaceId == t.Workspace).ExecuteDeleteAsync();

        (await RoleAsync(t.Link, t.Child)).ShouldBe(WorkspaceRole.None);
    }

    // ---- the trash and moves -------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_page_in_the_trash_is_not_reached_and_nor_is_anything_below_it()
    {
        var t = await TreeAsync();
        await using var db = CreateContext();

        await db.Pages.Where(p => p.Id == t.Grandchild).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, Now));
        (await RoleAsync(t.Link, t.Grandchild)).ShouldBe(WorkspaceRole.None);
        (await RoleAsync(t.Link, t.Child)).ShouldBe(WorkspaceRole.Viewer);

        await db.Pages.Where(p => p.Id == t.Grandchild).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, (DateTimeOffset?)null));
        await db.Pages.Where(p => p.Id == t.Child).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, Now));
        (await RoleAsync(t.Link, t.Child)).ShouldBe(WorkspaceRole.None);
        (await RoleAsync(t.Link, t.Grandchild)).ShouldBe(WorkspaceRole.None);

        // Restored, it works again.
        await db.Pages.Where(p => p.Id == t.Child).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, (DateTimeOffset?)null));
        (await RoleAsync(t.Link, t.Grandchild)).ShouldBe(WorkspaceRole.Viewer);
    }

    [Fact]
    public async Task A_page_above_the_links_page_in_the_trash_takes_the_link_with_it()
    {
        var t = await TreeAsync();
        await using var db = CreateContext();

        await db.Pages.Where(p => p.Id == t.Notebook).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, Now));

        (await RoleAsync(t.Link, t.Child)).ShouldBe(WorkspaceRole.None);
        (await RoleAsync(t.Link, t.Grandchild)).ShouldBe(WorkspaceRole.None);
    }

    [Fact]
    public async Task A_page_moved_out_of_the_shared_page_leaves_the_link_and_one_moved_in_joins_it()
    {
        var t = await TreeAsync();
        await using var db = CreateContext();

        await db.Pages.Where(p => p.Id == t.Grandchild).ExecuteUpdateAsync(set => set.SetProperty(p => p.ParentId, t.Sibling));
        (await RoleAsync(t.Link, t.Grandchild)).ShouldBe(WorkspaceRole.None);

        await db.Pages.Where(p => p.Id == t.Sibling).ExecuteUpdateAsync(set => set.SetProperty(p => p.ParentId, t.Child));
        (await RoleAsync(t.Link, t.Grandchild)).ShouldBe(WorkspaceRole.Viewer);
        (await RoleAsync(t.Link, t.Sibling)).ShouldBe(WorkspaceRole.Viewer);

        // The shared page moved under another page keeps its link: the link is on the page, not on a place.
        await db.Pages.Where(p => p.Id == t.Child).ExecuteUpdateAsync(set => set.SetProperty(p => p.ParentId, (Guid?)null).SetProperty(p => p.SortKey, "b0"));
        (await RoleAsync(t.Link, t.Grandchild)).ShouldBe(WorkspaceRole.Viewer);
    }

    // ---- against a model -----------------------------------------------------------------------------------------------

    /// <summary>
    /// Random trees of up to 25 pages, links with random roles, creators (some of them blocked), expiries and revocations, pages in the trash and
    /// moves: the function and the service give what a plain model of the rules gives, for every link and page.
    /// </summary>
    [Fact]
    public void The_role_always_matches_a_plain_model_of_the_rules()
    {
        var seeds = Arb.From(Gen.Choose(0, int.MaxValue), _ => []);
        var config = Config.QuickThrowOnFailure.WithMaxTest(30).WithQuietOnSuccess(true);

        Check.One(config, Prop.ForAll(seeds, seed => MatchesModelAsync(seed).GetAwaiter().GetResult()));
    }

    private sealed record ModelLink(int Page, WorkspaceRole Role, int Creator, int Expiry, bool Revoked);

    private async Task<bool> MatchesModelAsync(int seed)
    {
        var random = new Random(seed);
        const int people = 4; // person 0 owns the workspace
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
            members[p] = (WorkspaceRole)random.Next(4);
        }

        var trashed = Enumerable.Range(0, pageCount).Select(_ => random.Next(8) == 0).ToArray();
        var links = Enumerable.Range(0, random.Next(1, 5))
            .Select(_ => new ModelLink(random.Next(pageCount), (WorkspaceRole)random.Next(1, 3), random.Next(people), random.Next(3), random.Next(6) == 0))
            .ToList();

        var blocked = Enumerable.Range(0, people).Select(_ => random.Next(5) == 0).ToArray();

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

        // 0: never; 1: ended before Now; 2: ends after Now.
        DateTimeOffset? ExpiryOf(int kind) => kind switch { 1 => Now.AddMinutes(-5), 2 => Now.AddMinutes(5), _ => null };

        var linkIds = new Guid[links.Count];
        var pageIds = new Guid[pageCount];
        await using (var db = CreateContext())
        {
            var users = Enumerable.Range(0, people).Select(_ => NewUser(db)).ToArray();
            for (var p = 0; p < people; p++)
            {
                users[p].BlockedAt = blocked[p] ? Now : null;
            }

            var workspace = NewWorkspace(db, users[0]);
            for (var p = 1; p < people; p++)
            {
                if (members[p] != WorkspaceRole.None)
                {
                    db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = workspace.Id, UserId = users[p].Id, Role = members[p], CreatedAt = Now });
                }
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
                pages[i].DeletedAt = trashed[i] ? Now : null;
            }

            var made = links.Select(l => NewLink(db, pages[l.Page], l.Role, users[l.Creator], ExpiryOf(l.Expiry), l.Revoked)).ToArray();
            await db.SaveChangesAsync();
            linkIds = made.Select(l => l.Id).ToArray();
            pageIds = pages.Select(p => p.Id).ToArray();
        }

        for (var link = 0; link < links.Count; link++)
        {
            for (var page = 0; page < pageCount; page++)
            {
                var expected = Model(link, page);
                if (await SqlRoleAsync(linkIds[link], pageIds[page], Now) != expected
                    || await ServiceRoleAsync(linkIds[link], pageIds[page], Now) != expected)
                {
                    throw new ShouldAssertException($"seed {seed}: link {link} on page {page} should be {expected}");
                }
            }
        }

        return true;

        WorkspaceRole Model(int link, int page)
        {
            var l = links[link];
            if (l.Revoked || ExpiryOf(l.Expiry) is { } end && end <= Now || members[l.Creator] < l.Role || blocked[l.Creator])
            {
                return WorkspaceRole.None;
            }

            var reaches = false;
            for (int? at = page; at is { } here; at = parents[here])
            {
                if (trashed[here])
                {
                    return WorkspaceRole.None;
                }

                reaches |= here == l.Page;
            }

            return reaches ? l.Role : WorkspaceRole.None;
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
