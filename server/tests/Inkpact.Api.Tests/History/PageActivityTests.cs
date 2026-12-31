using System.Globalization;
using FsCheck;
using FsCheck.Fluent;
using Inkpact.Api.Pages;
using Inkpact.Api.Tags;
using Inkpact.Api.Tests.Pages;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;

namespace Inkpact.Api.Tests.History;

/// <summary>What the tree and tag services record of a page's changes outside its text (run 2.7b), with the real database.</summary>
public class PageActivityTests(PostgresFixture postgres, ITestOutputHelper output) : TreeTestBase(postgres)
{
    private static readonly DateTimeOffset Due = Start.AddDays(3);

    private static TodoChange Change(bool? IsTodo = null, bool? Completed = null, bool DueGiven = false, DateTimeOffset? Due = null) =>
        new(IsTodo, Completed, DueGiven, Due);

    private async Task<T> WithTags<T>(Func<TagService, Task<T>> action)
    {
        await using var db = CreateContext();
        return await action(new TagService(db, Clock));
    }

    private Task<TreeResult<PageChange>> TodoAsync(Guid pageId, TodoChange change, Guid? who = null) =>
        WithTree(tree => tree.ChangeTodoAsync(pageId, change, who ?? UserId));

    private Task<TreeResult<PageChange>> MoveAsync(Guid pageId, Guid? parentId, Guid? who = null) =>
        WithTree(tree => tree.MoveAsync(pageId, new Position(parentId, null, null), null, changedBy: who ?? UserId));

    private Task<TreeResult<PageChange>> TrashAsync(Guid pageId, Guid? who = null) => WithTree(tree => tree.TrashAsync(pageId, null, changedBy: who ?? UserId));

    private Task<TreeResult<PageChange>> RestoreAsync(Guid pageId, Guid? who = null) =>
        WithTree(tree => tree.RestoreAsync(pageId, null, changedBy: who ?? UserId));

    private Task<TagResult<IReadOnlyList<TagDto>>> TagAsync(Guid pageId, string[] add, Guid[]? remove = null, Guid? who = null) =>
        WithTags(tags => tags.ChangeTagsAsync(pageId, add, remove, changedBy: who ?? UserId));

    /// <summary>A page's activity, oldest first.</summary>
    private async Task<List<PageActivity>> ActivityAsync(Guid pageId)
    {
        await using var db = CreateContext();
        return await db.PageActivities.AsNoTracking().Where(a => a.PageId == pageId).OrderBy(a => a.At).ThenBy(a => a.Id).ToListAsync();
    }

    private async Task<string[]> KindsAsync(Guid pageId) => [.. (await ActivityAsync(pageId)).Select(a => a.Kind)];

    // ---- what is recorded ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Each_change_of_a_to_do_is_recorded_with_who_and_when()
    {
        var page = await CreateAsync("Page");
        await Succeeded(TodoAsync(page, Change(IsTodo: true)));
        Clock.Advance(TimeSpan.FromMinutes(1));
        await Succeeded(TodoAsync(page, Change(DueGiven: true, Due: Due)));
        Clock.Advance(TimeSpan.FromMinutes(1));
        await Succeeded(TodoAsync(page, Change(Completed: true)));
        Clock.Advance(TimeSpan.FromMinutes(1));
        await Succeeded(TodoAsync(page, Change(Completed: false)));
        Clock.Advance(TimeSpan.FromMinutes(1));
        await Succeeded(TodoAsync(page, Change(DueGiven: true)));

        var rows = await ActivityAsync(page);

        rows.Select(a => (a.Kind, a.At, a.DueAt)).ShouldBe(
        [
            (PageActivityKinds.TodoOn, Start, (DateTimeOffset?)null),
            (PageActivityKinds.DueSet, Start.AddMinutes(1), Due),
            (PageActivityKinds.Completed, Start.AddMinutes(2), null),
            (PageActivityKinds.Reopened, Start.AddMinutes(3), null),
            (PageActivityKinds.DueCleared, Start.AddMinutes(4), null),
        ]);
        rows.ShouldAllBe(a => a.UserId == UserId && !a.ByImport && a.TagName == null && a.FromParentId == null && a.ToParentId == null);
    }

    [Fact]
    public async Task A_request_that_changes_several_things_leaves_them_in_order_and_one_that_ends_a_to_do_leaves_one()
    {
        var page = await CreateAsync("Page");
        await Succeeded(TodoAsync(page, Change(IsTodo: true, Completed: true, DueGiven: true, Due: Due)));

        (await KindsAsync(page)).ShouldBe([PageActivityKinds.TodoOn, PageActivityKinds.DueSet, PageActivityKinds.Completed]);
        (await ActivityAsync(page)).Select(a => a.At).ShouldBeUnique();

        Clock.Advance(TimeSpan.FromMinutes(1));
        await Succeeded(TodoAsync(page, Change(IsTodo: false)));
        (await KindsAsync(page))[3..].ShouldBe([PageActivityKinds.TodoOff]);
    }

    [Fact]
    public async Task A_move_the_trash_and_a_restore_are_recorded_on_the_page_itself_with_where_it_was_and_went()
    {
        var from = await CreateAsync("From", folder: true);
        var to = await CreateAsync("To", folder: true);
        // A folder, so that something can be in it.
        var page = await CreateAsync("Page", from, folder: true);
        var child = await CreateAsync("Child", page);
        await Succeeded(MoveAsync(page, to));
        Clock.Advance(TimeSpan.FromMinutes(1));
        await Succeeded(MoveAsync(page, null));
        Clock.Advance(TimeSpan.FromMinutes(1));
        await Succeeded(TrashAsync(page));
        Clock.Advance(TimeSpan.FromMinutes(1));
        await Succeeded(RestoreAsync(page));

        (await ActivityAsync(page)).Select(a => (a.Kind, a.FromParentId, a.ToParentId)).ShouldBe(
        [
            (PageActivityKinds.Moved, (Guid?)from, (Guid?)to),
            (PageActivityKinds.Moved, to, null),
            (PageActivityKinds.Trashed, null, null),
            (PageActivityKinds.Restored, null, null),
        ]);
        (await KindsAsync(child)).ShouldBeEmpty();
        (await KindsAsync(from)).ShouldBeEmpty();
        (await KindsAsync(to)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_restore_to_the_top_level_because_the_old_place_is_gone_says_where_it_was()
    {
        var parent = await CreateAsync("Parent", folder: true);
        var page = await CreateAsync("Page", parent);
        await Succeeded(TrashAsync(page));
        await Succeeded(TrashAsync(parent));
        Clock.Advance(TimeSpan.FromMinutes(1));
        (await Succeeded(RestoreAsync(page))).RestoredTo.ShouldBe("root");

        var restored = (await ActivityAsync(page))[^1];
        (restored.Kind, restored.FromParentId, restored.ToParentId).ShouldBe((PageActivityKinds.Restored, parent, null));
    }

    [Fact]
    public async Task Tags_are_recorded_by_the_name_they_had_then()
    {
        var page = await CreateAsync("Page");
        var tags = (await TagAsync(page, ["work", "Home"])).Value!;
        Clock.Advance(TimeSpan.FromMinutes(1));
        var home = tags.Single(t => t.Name == "Home").Id;
        (await WithTags(service => service.RenameTagAsync(WorkspaceId, home, "House"))).Error.ShouldBeNull();
        (await TagAsync(page, ["garden"], [home])).Error.ShouldBeNull();

        (await ActivityAsync(page)).Select(a => (a.Kind, a.TagName)).ShouldBe(
        [
            (PageActivityKinds.TagAdded, "Home"),
            (PageActivityKinds.TagAdded, "work"),
            (PageActivityKinds.TagRemoved, "House"),
            (PageActivityKinds.TagAdded, "garden"),
        ]);
    }

    // ---- what is not --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task What_changes_nothing_or_is_refused_leaves_nothing()
    {
        var parent = await CreateAsync("Parent", folder: true);
        var page = await CreateAsync("Page", parent);
        var sibling = await CreateAsync("Sibling", parent);
        await Succeeded(TodoAsync(page, Change(IsTodo: true, Completed: true, DueGiven: true, Due: Due)));
        var tag = (await TagAsync(page, ["work"])).Value!.Single().Id;
        var before = (await ActivityAsync(page)).Count;

        await Succeeded(TodoAsync(page, Change(IsTodo: true, Completed: true, DueGiven: true, Due: Due)));
        // A new order under the same parent.
        await Succeeded(WithTree(tree => tree.MoveAsync(page, new Position(parent, sibling, null), null, changedBy: UserId)));
        (await Failed(MoveAsync(page, page))).Code.ShouldBe("parent_not_folder");
        await Succeeded(RestoreAsync(page));
        // A tag that is there, one that is not, and one taken off and put back in one request.
        (await TagAsync(page, ["WORK"], [Guid.NewGuid()])).Error.ShouldBeNull();
        (await TagAsync(page, ["work"], [tag])).Error.ShouldBeNull();
        (await TagAsync(page, [""])).Error.ShouldNotBeNull();
        (await Failed(TodoAsync(sibling, Change(Completed: true)))).Code.ShouldBe("page_not_todo");
        // A title is a version's.
        await Succeeded(WithTree(tree => tree.RenameAsync(page, "Another", null, changedBy: UserId)));

        (await ActivityAsync(page)).Count.ShouldBe(before);
        (await KindsAsync(sibling)).ShouldBeEmpty();

        Clock.Advance(TimeSpan.FromMinutes(1));
        await Succeeded(TrashAsync(page));
        await Succeeded(TrashAsync(page));
        (await Failed(MoveAsync(page, null))).Code.ShouldBe("page_in_trash");
        (await TagAsync(page, ["late"])).Error.ShouldNotBeNull();
        (await KindsAsync(page))[before..].ShouldBe([PageActivityKinds.Trashed]);
    }

    [Fact]
    public async Task Nothing_is_recorded_while_the_workspace_keeps_no_history_and_what_was_there_stays()
    {
        var page = await CreateAsync("Page");
        await Succeeded(TodoAsync(page, Change(IsTodo: true)));
        await using (var db = CreateContext())
        {
            await db.Workspaces.ExecuteUpdateAsync(w => w.SetProperty(x => x.HistoryEnabled, false));
        }

        await Succeeded(TodoAsync(page, Change(Completed: true)));
        await Succeeded(TrashAsync(page));
        await Succeeded(RestoreAsync(page));
        (await TagAsync(page, ["work"])).Error.ShouldBeNull();

        (await KindsAsync(page)).ShouldBe([PageActivityKinds.TodoOn]);
    }

    [Fact]
    public async Task The_rows_of_a_deleted_account_stay_without_a_name_and_those_of_a_deleted_page_go()
    {
        var (other, _) = await AddWorkspaceAsync("other@example.com");
        var page = await CreateAsync("Page");
        await Succeeded(TodoAsync(page, Change(IsTodo: true), other));

        await using var db = CreateContext();
        await db.Workspaces.Where(w => w.OwnerId == other).ExecuteDeleteAsync();
        await db.Users.Where(u => u.Id == other).ExecuteDeleteAsync();
        (await ActivityAsync(page)).ShouldHaveSingleItem().UserId.ShouldBeNull();

        await db.Pages.Where(p => p.Id == page).ExecuteDeleteAsync();
        (await db.PageActivities.CountAsync()).ShouldBe(0);
    }

    // ---- together they are the page's state -----------------------------------------------------------------------------------

    /// <summary>
    /// Random changes by two people to one page, among refusals and changes that do nothing. Replayed from the start, the rows
    /// give the page's to-do fields, tags, place and trash; and each row carries the name of whoever made that change.
    /// </summary>
    [Fact]
    public async Task Replaying_the_rows_gives_the_page_as_it_is()
    {
        var (second, _) = await AddWorkspaceAsync("second@example.com");
        Guid[] parents = [await CreateAsync("One", folder: true), await CreateAsync("Two", folder: true)];
        Guid?[] places = [null, .. parents];
        Guid[] people = [UserId, second];
        var seen = new Dictionary<string, int>();
        var steps = Arb.From(
            Gen.Choose(1, 40).SelectMany(length => Gen.ArrayOf(Gen.Choose(0, 9999), length)),
            numbers => Enumerable.Range(0, numbers.Length).Select(i => numbers.Where((_, at) => at != i).ToArray()));

        async Task<bool> RunAsync(int[] numbers)
        {
            var page = await CreateAsync("Page");
            var expected = new List<Guid>();
            foreach (var number in numbers)
            {
                var (kind, value, who) = (number % 14, number / 14 % 6, people[number / 84 % 2]);
                var before = (await ActivityAsync(page)).Count;
                Clock.Advance(TimeSpan.FromSeconds(1));
                switch (kind)
                {
                    case 0 or 1:
                        await TodoAsync(page, Change(IsTodo: value > 0), who);
                        break;
                    case 2 or 3 or 4:
                        await TodoAsync(page, Change(Completed: value % 2 == 0), who);
                        break;
                    case 5 or 6 or 7:
                        await TodoAsync(page, Change(DueGiven: true, Due: value < 3 ? null : Due.AddDays(value)), who);
                        break;
                    case 8 or 9:
                        await MoveAsync(page, places[value % 3], who);
                        break;
                    case 10 or 11:
                        await (value < 2 ? TrashAsync(page, who) : RestoreAsync(page, who));
                        break;
                    default:
                        var tags = await WithTags(service => service.GetPageTagsAsync(page));
                        await TagAsync(
                            page, value % 2 == 0 ? [((char)('a' + value)).ToString(CultureInfo.InvariantCulture)] : [],
                            value < 4 ? [.. tags.Take(1).Select(t => t.Id)] : [], who);
                        break;
                }

                expected.AddRange(Enumerable.Repeat(who, (await ActivityAsync(page)).Count - before));
            }

            var rows = await ActivityAsync(page);
            rows.Select(a => a.UserId).ShouldBe(expected.Select(id => (Guid?)id));
            var (todo, done, due, trashed, parent, names) = (false, false, (DateTimeOffset?)null, false, (Guid?)null, new HashSet<string>());
            foreach (var row in rows)
            {
                seen[row.Kind] = seen.GetValueOrDefault(row.Kind) + 1;
                switch (row.Kind)
                {
                    case PageActivityKinds.TodoOn:
                        todo.ShouldBeFalse();
                        todo = true;
                        break;
                    case PageActivityKinds.TodoOff:
                        (todo, done, due) = (false, false, null);
                        break;
                    case PageActivityKinds.Completed or PageActivityKinds.Reopened:
                        done.ShouldBe(row.Kind == PageActivityKinds.Reopened);
                        done = !done;
                        break;
                    case PageActivityKinds.DueSet or PageActivityKinds.DueCleared:
                        row.DueAt.ShouldNotBe(due);
                        due = row.DueAt;
                        break;
                    case PageActivityKinds.Moved or PageActivityKinds.Restored:
                        row.FromParentId.ShouldBe(parent);
                        parent = row.ToParentId;
                        trashed = false;
                        break;
                    case PageActivityKinds.Trashed:
                        trashed.ShouldBeFalse();
                        trashed = true;
                        break;
                    case PageActivityKinds.TagAdded:
                        names.Add(row.TagName!).ShouldBeTrue();
                        break;
                    case PageActivityKinds.TagRemoved:
                        names.Remove(row.TagName!).ShouldBeTrue();
                        break;
                    default:
                        throw new InvalidOperationException(row.Kind);
                }
            }

            var stored = await RowAsync(page);
            (todo, done, due, trashed, parent).ShouldBe(
                (stored.IsTodo, stored.CompletedAt is not null, stored.DueAt, stored.DeletedAt is not null, stored.ParentId));
            (await WithTags(service => service.GetPageTagsAsync(page))).Select(t => t.Name).ShouldBe(names, ignoreOrder: true);
            return true;
        }

        var config = Config.QuickThrowOnFailure.WithMaxTest(60).WithQuietOnSuccess(true);
        await Task.Run(() => Check.One(config, Prop.ForAll(steps, numbers => RunAsync(numbers).GetAwaiter().GetResult())));

        output.WriteLine(string.Join(", ", seen.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value}")));

        // Every kind came by often enough for this to have proved something.
        foreach (var kind in new[]
                 {
                     PageActivityKinds.TodoOn, PageActivityKinds.TodoOff, PageActivityKinds.Completed, PageActivityKinds.Reopened, PageActivityKinds.DueSet,
                     PageActivityKinds.DueCleared, PageActivityKinds.Moved, PageActivityKinds.TagAdded, PageActivityKinds.TagRemoved, PageActivityKinds.Trashed,
                     PageActivityKinds.Restored,
                 })
        {
            seen.GetValueOrDefault(kind).ShouldBeGreaterThan(3, kind);
        }
    }
}
