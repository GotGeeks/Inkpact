using FsCheck;
using FsCheck.Fluent;
using Inkpact.Api.Account;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Account;

/// <summary>
/// Generated people, workspaces, memberships, pages and shares, and some of the accounts deleted one after the other (run 2.9c),
/// against a model in memory that says what should be left. After each one: exactly the workspaces that nobody else was in are gone
/// with their pages, every other one has one owner who is a member, and nobody else lost a membership, a page or a share.
/// </summary>
public class AccountDeletionPropertyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const int People = 5;
    private static readonly DateTimeOffset Start = MutableTimeProvider.Today(9);

    private static int Runs =>
        int.TryParse(Environment.GetEnvironmentVariable("INKPACT_PROPERTY_RUNS"), out var runs) && runs > 0 ? runs : 60;

    private InkpactFactory _factory = null!;
    private int _handedOver;
    private int _gone;
    private int _schedule;

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        await SyncUser.SetUpAdministratorAsync(_factory);
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public void Exactly_what_nobody_else_uses_goes_and_everything_else_keeps_one_owner()
    {
        var config = Config.QuickThrowOnFailure.WithMaxTest(Runs).WithEndSize(60).WithQuietOnSuccess(true);

        Check.One(config, Prop.ForAll(
            Gen.Choose(0, 9999).ArrayOf(90).ToArbitrary(),
            numbers => RunAsync(numbers).GetAwaiter().GetResult()));

        // Or the property proves nothing about one of the two.
        _gone.ShouldBeGreaterThan(Runs / 2);
        _handedOver.ShouldBeGreaterThan(Runs / 2);
    }

    private sealed record Membership(Guid WorkspaceId, int Person, bool Editor, int Order);

    private async Task RunAsync(int[] numbers)
    {
        var next = 0;
        int Take(int below) => below <= 0 ? 0 : (next < numbers.Length ? numbers[next++] : next++ * 7) % below;
        var schedule = ++_schedule;

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        var users = Enumerable.Range(0, People).Select(i => new User { Email = $"p{schedule}-{i}@example.com", DisplayName = $"P{i}", CreatedAt = Start }).ToArray();
        db.AddRange(users);
        var owners = new Dictionary<Guid, int>();
        var memberships = new List<Membership>();
        var pages = new List<(Guid Id, Guid WorkspaceId)>();
        var shares = new List<(Guid PageId, int To, int By)>();
        for (var i = 0; i < 3 + Take(5); i++)
        {
            var owner = Take(People);
            var workspace = new Workspace { Name = $"W{i}", OwnerId = users[owner].Id, CreatedAt = Start };
            owners[workspace.Id] = owner;
            db.AddRange(workspace, new WorkspaceMember { WorkspaceId = workspace.Id, UserId = users[owner].Id, Role = WorkspaceRole.Owner, CreatedAt = Start });
            var others = Enumerable.Range(0, People).Where(p => p != owner && Take(4) == 0).ToList();
            foreach (var (person, order) in others.OrderBy(_ => Take(100)).Select((p, n) => (p, n)))
            {
                var editor = Take(2) == 0;
                memberships.Add(new Membership(workspace.Id, person, editor, order));
                db.Add(new WorkspaceMember
                {
                    WorkspaceId = workspace.Id,
                    UserId = users[person].Id,
                    Role = editor ? WorkspaceRole.Editor : WorkspaceRole.Viewer,
                    CreatedAt = Start.AddMinutes(order),
                });
            }

            for (var n = 0; n < 1 + Take(3); n++)
            {
                var page = new Page { WorkspaceId = workspace.Id, Title = "Page", SortKey = $"a{n}", CreatedAt = Start, UpdatedAt = Start, DeletedAt = Take(3) == 0 ? Start : null };
                pages.Add((page.Id, workspace.Id));
                db.Add(page);
                var (to, by) = (Take(People), Take(People));
                if (to != by)
                {
                    shares.Add((page.Id, to, by));
                    db.Add(new PageShare { PageId = page.Id, UserId = users[to].Id, CreatedById = users[by].Id, Role = WorkspaceRole.Viewer, CreatedAt = Start, UpdatedAt = Start });
                }
            }
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var alive = Enumerable.Range(0, People).ToList();
        for (var i = 0; i < 1 + Take(People); i++)
        {
            var leaving = alive[Take(alive.Count)];
            alive.Remove(leaving);

            // The model.
            memberships.RemoveAll(m => m.Person == leaving);
            foreach (var workspaceId in owners.Where(o => o.Value == leaving).Select(o => o.Key).ToList())
            {
                var heir = memberships.Where(m => m.WorkspaceId == workspaceId).OrderBy(m => !m.Editor).ThenBy(m => m.Order).FirstOrDefault();
                if (heir is null)
                {
                    owners.Remove(workspaceId);
                    pages.RemoveAll(p => p.WorkspaceId == workspaceId);
                    _gone++;
                }
                else
                {
                    owners[workspaceId] = heir.Person;
                    memberships.Remove(heir);
                    _handedOver++;
                }
            }

            shares.RemoveAll(s => s.To == leaving || s.By == leaving || pages.All(p => p.Id != s.PageId));

            var error = await _factory.Services.GetRequiredService<AccountDeletion>().DeleteAsync(
                users[leaving].Id, null, (type, person, email, workspaceId) => new AuditEvent { OccurredAt = Start, Type = type, UserId = person, WorkspaceId = workspaceId }, default);

            error.ShouldBeNull();
            var ids = users.Select(u => u.Id).ToList();
            (await db.Users.Where(u => ids.Contains(u.Id)).Select(u => u.Id).ToListAsync()).ShouldBe(alive.Select(a => users[a].Id), ignoreOrder: true);
            (await db.Workspaces.AsNoTracking().Where(w => ids.Contains(w.OwnerId)).ToListAsync()).Select(w => (w.Id, w.OwnerId))
                .ShouldBe(owners.Select(o => (o.Key, users[o.Value].Id)), ignoreOrder: true);
            var expected = memberships.Select(m => (m.WorkspaceId, users[m.Person].Id, m.Editor ? WorkspaceRole.Editor : WorkspaceRole.Viewer))
                .Concat(owners.Select(o => (o.Key, users[o.Value].Id, WorkspaceRole.Owner)));
            (await db.WorkspaceMembers.AsNoTracking().Where(m => ids.Contains(m.UserId)).ToListAsync()).Select(m => (m.WorkspaceId, m.UserId, m.Role))
                .ShouldBe(expected, ignoreOrder: true);
            // The database is this test's own, and what earlier schedules left has other people.
            var left = owners.Keys.ToList();
            (await db.Pages.Where(p => left.Contains(p.WorkspaceId)).Select(p => p.Id).ToListAsync()).ShouldBe(pages.Select(p => p.Id), ignoreOrder: true);
            (await db.PageShares.Where(s => ids.Contains(s.UserId)).Select(s => s.PageId).ToListAsync()).ShouldBe(shares.Select(s => s.PageId), ignoreOrder: true);
        }
    }
}
