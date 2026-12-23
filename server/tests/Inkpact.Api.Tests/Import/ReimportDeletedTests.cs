using Inkpact.Api.Compaction;
using Inkpact.Api.Import;
using Inkpact.Api.Pages;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Tests.Import;

/// <summary>
/// What an import does with a note or notebook that an earlier one made and somebody has deleted here for good since (run 2.9b,
/// decision 5): it stays away and is counted, unless the person asks to have what was deleted back.
/// </summary>
public sealed class ReimportDeletedTests(PostgresFixture postgres) : ReimportHarness(postgres)
{
    private static string Link(string note) => $"[link](:/{JexBuilder.Id(note)})";

    private static JexBuilder Library() => new JexBuilder()
        .Folder("work")
        .Folder("sub", "work")
        .Note("plan", "work", body: "The plan")
        .Note("deep", "sub", body: "Deep down")
        .Folder("home")
        .Note("list", "home", body: $"See {Link("plan")}");

    private async Task DeleteForGoodAsync(params string[] names)
    {
        foreach (var name in names)
        {
            await EditPageAsync(name, p => p.DeletedAt = DateTimeOffset.UtcNow);
        }

        await Service<PageDeletion>().EmptyTrashAsync(
            WorkspaceId, () => new AuditEvent { OccurredAt = DateTimeOffset.UtcNow, Type = AuditEventTypes.PagesDeleted, WorkspaceId = WorkspaceId }, default);
    }

    private Task<List<string>> TitlesAsync() => UseDbAsync(db => db.Pages.Where(p => p.ExternalId != null).Select(p => p.Title).Order().ToListAsync());

    [Fact]
    public async Task What_was_deleted_for_good_stays_away_and_is_counted()
    {
        await StartAsync();
        await ImportAsync(Library());
        await DeleteForGoodAsync("work");

        // As often as one likes, and also when the note changed in Joplin.
        foreach (var export in new[] { Library(), Library(), Library().Note("extra", "home") })
        {
            var import = await ImportAsync(export);

            var counts = CountsOf(import);
            (import.State, counts.DeletedHere, counts.Failed, counts.Skipped).ShouldBe((ImportStates.Completed, 4, 0, 0));
            EntriesOf(import).Where(e => e.ExternalId != JexBuilder.Id("list")).ShouldBeEmpty();
        }

        (await TitlesAsync()).ShouldBe(["extra", "home", "list"]);
    }

    [Fact]
    public async Task A_new_note_in_a_notebook_that_was_deleted_is_skipped_with_a_reason()
    {
        await StartAsync();
        await ImportAsync(Library());
        await DeleteForGoodAsync("work");

        var import = await ImportAsync(Library().Note("new", "work").Folder("newer", "sub").Note("inside", "newer"));

        CountsOf(import).Skipped.ShouldBe(3);
        foreach (var name in new[] { "new", "newer", "inside" })
        {
            EntryOf(import, name).Status.ShouldBe(ReportStatus.Skipped);
            CodesOf(import, name).ShouldBe([NoteCodes.NotebookDeleted]);
        }

        (await TitlesAsync()).ShouldBe(["home", "list"]);
        // They have no record, so they come once the notebook does.
        (await UseDbAsync(db => db.ImportItems.CountAsync(i => i.ExternalId == JexBuilder.Id("new")))).ShouldBe(0);
    }

    [Fact]
    public async Task A_new_note_that_links_to_a_deleted_one_says_that_the_link_goes_nowhere()
    {
        await StartAsync();
        await ImportAsync(Library());
        await DeleteForGoodAsync("work");

        var import = await ImportAsync(Library().Note("extra", "home", body: $"See {Link("plan")}").Note("fine", "home", body: $"See {Link("list")}"));

        CodesOf(import, "extra").ShouldBe([NoteCodes.NoteLinkMissing]);
        EntriesOf(import).ShouldNotContain(e => e.ExternalId == JexBuilder.Id("fine"));
    }

    [Fact]
    public async Task A_note_that_moved_in_Joplin_into_a_deleted_notebook_stays_where_it_is_here()
    {
        await StartAsync();
        await ImportAsync(Library());
        var home = await PageOfAsync("home");
        await DeleteForGoodAsync("work");

        var import = await ImportAsync(new JexBuilder().Folder("work").Folder("home").Note("list", "work", body: $"See {Link("plan")}"));

        CodesOf(import, "list").ShouldContain(NoteCodes.MoveTargetDeleted);
        (await PageOfAsync("list")).ParentId.ShouldBe(home.Id);
    }

    [Fact]
    public async Task A_note_that_was_moved_out_of_a_notebook_before_it_was_deleted_goes_on_as_before()
    {
        await StartAsync();
        await ImportAsync(Library());
        (await PersonMovesAsync("plan", (await PageOfAsync("home")).Id)).ShouldBeNull();
        await DeleteForGoodAsync("work");

        var import = await ImportAsync(new JexBuilder().Folder("work").Folder("sub", "work").Note("plan", "work", body: "A better plan").Note("deep", "sub").Folder("home").Note("list", "home"));

        var plan = await PageOfAsync("plan");
        plan.ParentId.ShouldBe((await PageOfAsync("home")).Id);
        (await TextOfAsync(plan.Id)).ShouldBe("A better plan");
        CountsOf(import).DeletedHere.ShouldBe(3);
    }

    [Fact]
    public async Task Asked_for_what_was_deleted_comes_back_as_new_pages_that_the_links_know()
    {
        await StartAsync();
        await ImportAsync(Library());
        var old = new Dictionary<string, Guid>();
        foreach (var name in new[] { "work", "sub", "plan", "deep" })
        {
            old[name] = (await PageOfAsync(name)).Id;
        }

        await DeleteForGoodAsync("work");

        // With a link to a page that comes back, in one that is new, and between two that come back.
        var export = new JexBuilder().Folder("work").Folder("sub", "work").Note("plan", "work", body: $"See {Link("deep")}").Note("deep", "sub", body: "Deep down")
            .Folder("home").Note("list", "home", body: $"See {Link("plan")}").Note("fresh", "home", body: $"See {Link("plan")}");
        var import = await ImportAsync(export, bringBackDeleted: true);

        var counts = CountsOf(import);
        (import.State, counts.DeletedHere, counts.Failed, counts.Notes, counts.Notebooks).ShouldBe((ImportStates.Completed, 0, 0, 3, 2));
        var (work, sub, plan, deep) = (await PageOfAsync("work"), await PageOfAsync("sub"), await PageOfAsync("plan"), await PageOfAsync("deep"));
        (sub.ParentId, plan.ParentId, deep.ParentId).ShouldBe((work.Id, work.Id, sub.Id));
        (await TextOfAsync(deep.Id)).ShouldBe("Deep down");
        // Not the ids they had: a device may still have the old document under those, and would add it to the new.
        foreach (var page in new[] { ("work", work), ("sub", sub), ("plan", plan), ("deep", deep) })
        {
            page.Item2.Id.ShouldNotBe(old[page.Item1]);
        }

        await CompactAsync("plan", "fresh");
        (await TargetsOfAsync("plan")).ShouldBe([deep.Id]);
        (await TargetsOfAsync("fresh")).ShouldBe([plan.Id]);
        EntriesOf(import).Where(e => e.Reasons.Any(r => r.Code == NoteCodes.NoteLinkMissing)).ShouldBeEmpty();

        // One record each, and the next import knows them.
        (await UseDbAsync(db => db.ImportItems.GroupBy(i => i.ExternalId).CountAsync(g => g.Count() > 1))).ShouldBe(0);
        (await ItemOfAsync("plan")).InkpactId.ShouldBe(plan.Id);
        var next = CountsOf(await ImportAsync(export));
        (next.DeletedHere, next.Notes, next.Notebooks, next.AlreadyImported).ShouldBe((0, 0, 0, 7));
    }

    [Fact]
    public async Task A_link_to_a_deleted_note_reaches_it_when_a_later_import_brings_it_back()
    {
        await StartAsync();
        await ImportAsync(Library());
        await DeleteForGoodAsync("work", "home");

        // First the notebook with the link, without the one it points to; then the other, with nothing new for the first.
        JexBuilder Home() => new JexBuilder().Folder("home").Note("list", "home", body: $"See {Link("plan")}").Note("asked", "home", body: $"And {Link("deep")}");
        await ImportAsync(Home(), bringBackDeleted: true);
        await ImportAsync(Library(), bringBackDeleted: true);

        await CompactAsync("list", "asked");
        (await TargetsOfAsync("list")).ShouldBe([(await PageOfAsync("plan")).Id]);
        (await TargetsOfAsync("asked")).ShouldBe([(await PageOfAsync("deep")).Id]);

        // Deleted once more, it gets another one again.
        var second = (await PageOfAsync("plan")).Id;
        await DeleteForGoodAsync("plan");
        await ImportAsync(Library(), bringBackDeleted: true);
        (await PageOfAsync("plan")).Id.ShouldNotBe(second);
    }

    [Fact]
    public async Task Nothing_the_imports_kept_still_says_what_a_deleted_note_was_called()
    {
        await StartAsync(settings: new Dictionary<string, string> { ["Attachments:MaxFileSize"] = "20" });
        JexBuilder Export() => new JexBuilder().Folder("work", title: "SECRETBOOK").Note("plan", "work", title: "SECRETNOTE", body: $"See {Link("nowhere")} and [it](:/{JexBuilder.Id("large")})")
            .Resource("large", "SECRETFILE.pdf", new byte[21])
            .Folder("home").Note("list", "home", title: "Ordinary", body: $"See {Link("nowhere")}");
        var first = await ImportAsync(Export());
        EntriesOf(first).Select(e => e.Title).Order().ShouldBe(["Ordinary", "SECRETNOTE"]);
        EntriesOf(first).SelectMany(e => e.Reasons).ShouldContain(r => r.Detail == "SECRETFILE.pdf");

        await DeleteForGoodAsync("work");

        var kept = await UseDbAsync(async db => string.Join(
            '\n',
            (await db.ImportItems.Select(i => i.Base).ToListAsync()).Concat((await db.Imports.Select(i => i.Report).ToListAsync()))));
        kept.ShouldNotContain("SECRET");
        kept.ShouldContain("Ordinary");
        (await ItemOfAsync("plan")).ShouldSatisfyAllConditions(i => i.StateVector.ShouldBeNull(), i => i.PageFingerprint.ShouldBeNull());
        // The line itself stays, and so does what the next import needs.
        (await UseDbAsync(db => db.Imports.AsNoTracking().SingleAsync())).ShouldSatisfyAllConditions(i => EntriesOf(i).Count.ShouldBe(2));
        CountsOf(await ImportAsync(Export())).DeletedHere.ShouldBe(2);
    }

    [Fact]
    public async Task What_an_import_did_not_get_to_bring_back_stays_deleted()
    {
        await StartAsync();
        await ImportAsync(Library());
        await DeleteForGoodAsync("work", "home");

        // The export has only one of the two notebooks: the other's records are left as they are.
        await ImportAsync(new JexBuilder().Folder("home").Note("list", "home"), bringBackDeleted: true);
        (await TitlesAsync()).ShouldBe(["home", "list"]);

        CountsOf(await ImportAsync(Library())).DeletedHere.ShouldBe(4);
        (await TitlesAsync()).ShouldBe(["home", "list"]);
    }

    private async Task CompactAsync(params string[] names)
    {
        foreach (var name in names)
        {
            await Service<Compactor>().CompactAsync((await PageOfAsync(name)).Id, default);
        }
    }

    private async Task<List<Guid>> TargetsOfAsync(string name)
    {
        var id = (await PageOfAsync(name)).Id;
        return await UseDbAsync(db => db.PageLinks.Where(l => l.SourcePageId == id).Select(l => l.TargetPageId).ToListAsync());
    }
}
