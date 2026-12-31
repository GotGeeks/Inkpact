using FsCheck;
using FsCheck.Fluent;
using Inkpact.Api.Pages;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Inkpact.Api.Tests.Pages;

/// <summary>
/// Random trees that people work in while days pass, with pages deleted for good by the owner and by the daily job (run 2.9b), held
/// against a plain model. After every step exactly the pages of the model are left, the trash says of each when it goes and how
/// many go with it, and the other workspace is as it was. <c>INKPACT_PROPERTY_RUNS</c> sets the number of sequences.
/// </summary>
public class PageDeletionModelTests(PostgresFixture postgres, ITestOutputHelper output) : TreeTestBase(postgres)
{
    private readonly Dictionary<string, int> _outcomes = [];
    private InkpactFactory _factory = null!;

    private static int Runs => int.TryParse(Environment.GetEnvironmentVariable("INKPACT_PROPERTY_RUNS"), out var runs) && runs > 0 ? runs : 60;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _factory = new InkpactFactory(ConnectionString, time: Clock);
        _ = _factory.Services;
    }

    public override async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await base.DisposeAsync();
    }

    private sealed class Node(Guid id)
    {
        public Guid Id { get; } = id;

        public bool IsFolder { get; init; }

        public Guid? Parent { get; set; }

        public DateTimeOffset? Trashed { get; set; }

        public DateTimeOffset? CountsFrom { get; set; }

        /// <summary>When its days are over: thirty after the later of its own day and the day of the update.</summary>
        public DateTimeOffset? Ends => Trashed is not { } trashed ? null : (CountsFrom > trashed ? CountsFrom.Value : trashed).AddDays(30);

    }

    private sealed class Model
    {
        public Dictionary<Guid, Node> Nodes { get; } = [];

        public IEnumerable<Node> ChainOf(Guid id)
        {
            for (Guid? at = id; at is { } current; at = Nodes[current].Parent)
            {
                yield return Nodes[current];
            }
        }

        public bool InTrash(Guid id) => ChainOf(id).Any(n => n.Trashed is not null);

        public List<Guid> Subtree(Guid id) => [.. Nodes.Keys.Where(k => ChainOf(k).Any(n => n.Id == id))];

        /// <summary>Removes these pages and everything below them, and says how many went.</summary>
        public int Delete(IEnumerable<Guid> tops)
        {
            var gone = tops.SelectMany(Subtree).ToHashSet();
            foreach (var id in gone)
            {
                Nodes.Remove(id);
            }

            return gone.Count;
        }
    }

    [Fact]
    public void Exactly_what_is_deleted_goes_and_the_trash_says_when()
    {
        var operation = Gen.ArrayOf(Gen.Choose(0, 9999), 3);
        var sequences = Gen.Choose(8, 40).SelectMany(count => Gen.ArrayOf(operation, count));
        IEnumerable<int[][]> Shrink(int[][] steps)
        {
            if (steps.Length > 3)
            {
                yield return steps[..(steps.Length / 2)];
            }

            for (var i = 0; i < steps.Length; i++)
            {
                yield return [.. steps[..i], .. steps[(i + 1)..]];
            }
        }

        Check.One(
            Config.QuickThrowOnFailure.WithMaxTest(Runs).WithQuietOnSuccess(true),
            Prop.ForAll(Arb.From(sequences, Shrink), steps => RunAsync(steps).GetAwaiter().GetResult()));

        output.WriteLine(string.Join(Environment.NewLine, _outcomes.OrderBy(o => o.Key).Select(o => $"{o.Key,-30} {o.Value}")));
        // Without these the sequences would prove nothing.
        foreach (var needed in new[] { "deleted with pages below", "deleted under a trashed page", "refused, not in the trash", "emptied", "job deleted", "job left some trash", "update" })
        {
            _outcomes.GetValueOrDefault(needed).ShouldBeGreaterThan(Runs / 20, needed);
        }
    }

    private void Count(string outcome) => _outcomes[outcome] = _outcomes.GetValueOrDefault(outcome) + 1;

    private async Task<bool> RunAsync(int[][] steps)
    {
        var deletion = _factory.Services.GetRequiredService<PageDeletion>();
        var worker = new TrashWorker(new TestDbContextFactory(ConnectionString), deletion, new TrashOptions(), Clock, NullLogger<TrashWorker>.Instance);
        var (userId, workspaceId) = await AddWorkspaceAsync($"{Guid.NewGuid():N}@example.com");
        // Another one, with a page of a day old in its trash at every look: a job or an empty trash that reached it would show.
        var (_, otherId) = await AddWorkspaceAsync($"{Guid.NewGuid():N}@example.com");
        var otherLive = await CreateAsync("live", workspaceId: otherId, folder: true);
        var otherTrashed = await CreateAsync("trashed", otherLive, workspaceId: otherId);
        var model = new Model();
        var expectedAudit = 0;
        AuditEvent Audit(Guid id) => new() { OccurredAt = Clock.GetUtcNow(), Type = AuditEventTypes.PagesDeleted, UserId = userId, WorkspaceId = id };

        foreach (var numbers in steps)
        {
            var pages = model.Nodes.Keys.Order().ToList();
            var live = pages.Where(p => !model.InTrash(p)).ToList();
            var folders = live.Where(p => model.Nodes[p].IsFolder).ToList();
            var inTrash = pages.Where(model.InTrash).ToList();
            var now = Clock.GetUtcNow();
            Guid Pick(List<Guid> from, int number) => from[number % from.Count];
            var kind = pages.Count < 3 ? 0 : numbers[0] % 20;
            var step = "";
            switch (kind)
            {
                case < 7:
                    {
                        // Half of them in the newest live folder, so that the tree gets deep. Only a folder holds something.
                        Guid? parent = folders.Count == 0 || numbers[1] % 5 == 0 ? null : numbers[1] % 2 == 0 ? folders[^1] : Pick(folders, numbers[2]);
                        var isFolder = numbers[2] % 3 > 0;
                        var id = await CreateAsync("page", parent, workspaceId: workspaceId, folder: isFolder);
                        model.Nodes[id] = new Node(id) { IsFolder = isFolder, Parent = parent };
                        step = "create";
                        break;
                    }

                case < 9 when folders.Count > 0:
                    {
                        var (page, target) = (Pick(live, numbers[1]), Pick(folders, numbers[2]));
                        if (!model.Subtree(page).Contains(target))
                        {
                            await Succeeded(WithTree(tree => tree.MoveAsync(page, new Position(target, null, null), null)));
                            model.Nodes[page].Parent = target;
                        }

                        step = "move";
                        break;
                    }

                case < 12 when live.Count > 0:
                    {
                        var page = Pick(live, numbers[1]);
                        await Succeeded(WithTree(tree => tree.TrashAsync(page, null)));
                        model.Nodes[page].Trashed = now;
                        step = "trash";
                        break;
                    }

                case 12 when pages.Any(p => model.Nodes[p].Trashed is not null):
                    {
                        var page = Pick([.. pages.Where(p => model.Nodes[p].Trashed is not null)], numbers[1]);
                        await Succeeded(WithTree(tree => tree.RestoreAsync(page, null)));
                        var node = model.Nodes[page];
                        node.Trashed = null;
                        // Its old place is in the trash: it comes back at the top.
                        node.Parent = node.Parent is { } parent && model.InTrash(parent) ? null : node.Parent;
                        step = "restore";
                        break;
                    }

                case 13 when numbers[1] % 3 == 0:
                    {
                        // The update that began to empty the trash, as its migration does it.
                        await using var db = CreateContext();
                        await db.Pages.Where(p => p.WorkspaceId == workspaceId && p.DeletedAt != null).ExecuteUpdateAsync(set => set.SetProperty(p => p.TrashCountsFrom, now));
                        foreach (var node in model.Nodes.Values.Where(n => n.Trashed is not null))
                        {
                            node.CountsFrom = now;
                        }

                        Count("update");
                        step = "update";
                        break;
                    }

                case < 16:
                    {
                        var page = Pick(numbers[2] % 4 > 0 && inTrash.Count > 0 ? inTrash : pages, numbers[1]);
                        var result = await deletion.DeletePageAsync(page, Audit, default);
                        if (model.InTrash(page))
                        {
                            Count(model.Subtree(page).Count > 1 ? "deleted with pages below" : "deleted alone");
                            if (model.Nodes[page].Trashed is null)
                            {
                                Count("deleted under a trashed page");
                            }

                            (result.Error, result.Value).ShouldBe((null, model.Delete([page])));
                            expectedAudit++;
                        }
                        else
                        {
                            Count("refused, not in the trash");
                            result.Error!.Code.ShouldBe("page_not_in_trash");
                        }

                        step = "delete";
                        break;
                    }

                case 16:
                    {
                        var deleted = await deletion.EmptyTrashAsync(workspaceId, () => Audit(workspaceId), default);
                        deleted.ShouldBe(model.Delete([.. pages.Where(p => model.Nodes[p].Trashed is not null)]));
                        if (deleted > 0)
                        {
                            expectedAudit++;
                            Count("emptied");
                        }

                        step = "empty";
                        break;
                    }

                default:
                    {
                        // Days pass, and the job looks.
                        Clock.Advance(TimeSpan.FromDays(numbers[1] % 32));
                        now = Clock.GetUtcNow();
                        await using (var db = CreateContext())
                        {
                            await db.Pages.Where(p => p.Id == otherTrashed).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, now.AddDays(-1)));
                        }

                        var round = await worker.RunRoundAsync(default);
                        var deleted = model.Delete([.. pages.Where(p => model.Nodes[p].Ends <= now)]);
                        // Other sequences leave pages behind in this database, whose days pass too: at least ours went.
                        round.Failed.ShouldBe(0);
                        round.Deleted.ShouldBeGreaterThanOrEqualTo(deleted);
                        Count(deleted > 0 ? "job deleted" : "job found nothing");
                        if (model.Nodes.Values.Any(n => n.Trashed is not null))
                        {
                            Count("job left some trash");
                        }

                        step = "job";
                        break;
                    }
            }

            await CheckAsync(step);
        }

        return true;

        async Task CheckAsync(string step)
        {
            await using var db = CreateContext();
            var rows = await db.Pages.AsNoTracking().Where(p => p.WorkspaceId == workspaceId).Select(p => new { p.Id, p.ParentId }).ToListAsync();
            rows.Select(r => (r.Id, r.ParentId)).Order().ShouldBe(model.Nodes.Values.Select(n => (n.Id, n.Parent)).Order(), $"after {step}");
            (await db.Pages.Where(p => p.WorkspaceId == otherId).Select(p => p.Id).Order().ToListAsync()).ShouldBe([.. new[] { otherLive, otherTrashed }.Order()], $"after {step}");
            (await db.AuditEvents.CountAsync(e => e.WorkspaceId == workspaceId)).ShouldBe(expectedAudit, $"after {step}");

            var tops = model.Nodes.Values.Where(n => n.Trashed is not null && (n.Parent is not { } parent || !model.InTrash(parent)));
            var trash = await WithTree(tree => tree.GetVisibleTrashAsync(userId, workspaceId, new TrashOptions()));
            trash.Select(p => (p.Id, p.DeletesAt, p.PagesBelow)).OrderBy(p => p.Id)
                .ShouldBe(tops.Select(n => (n.Id, n.Ends, (int?)(model.Subtree(n.Id).Count - 1))).OrderBy(p => p.Id), $"the trash after {step}");
        }
    }
}
