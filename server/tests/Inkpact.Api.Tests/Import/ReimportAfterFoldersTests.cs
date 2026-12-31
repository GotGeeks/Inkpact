using Inkpact.Api.Import;
using Inkpact.Api.Pages;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Tests.Import;

/// <summary>
/// The import and folders (run 2.10c): a notebook is a folder and a note is a page, and a library that was imported while notebooks were
/// pages goes on being imported after they became folders at the start of the app.
/// </summary>
public sealed class ReimportAfterFoldersTests(PostgresFixture postgres) : ReimportHarness(postgres)
{
    private static JexBuilder Library() => new JexBuilder()
        .Folder("work").Folder("empty")
        .Folder("garden", "work")
        .Note("plan", "garden", body: "the plan")
        .Note("list", "work", body: "the list");

    [Fact]
    public async Task A_notebook_is_a_folder_and_a_note_is_a_page()
    {
        await StartAsync();

        await ImportAsync(Library());

        foreach (var notebook in new[] { "work", "empty", "garden" })
        {
            (await PageOfAsync(notebook)).Kind.ShouldBe(PageKind.Folder, notebook);
        }

        foreach (var note in new[] { "plan", "list" })
        {
            (await PageOfAsync(note)).Kind.ShouldBe(PageKind.Page, note);
        }

        await ShouldHoldOnlyInFoldersAsync();
    }

    [Fact]
    public async Task After_the_notebooks_became_folders_the_next_import_makes_nothing_twice_and_puts_new_notes_in_them()
    {
        await StartAsync();
        await ImportAsync(Library());
        // As it was before there were folders: each notebook is a page, and someone wrote on one of them.
        await UseDbAsync(db => db.Pages.ExecuteUpdateAsync(set => set.SetProperty(p => p.Kind, PageKind.Page)));
        await UseDbAsync(db => db.Workspaces.ExecuteUpdateAsync(set => set.SetProperty(w => w.OnlyFoldersHold, false)));
        var written = (await PageOfAsync("garden")).Id;
        await PersonEditsAsync(written, "sow in March");
        (await Service<FolderConversion>().RunAsync()).ShouldBe(new FolderConversionCounts(BecameFolder: 2, PutInFolder: 1));
        var garden = (await ItemOfAsync("garden")).InkpactId;
        garden.ShouldNotBe(written);
        var pages = await UseDbAsync(db => db.Pages.CountAsync());

        var import = await ImportAsync(Library().Note("new", "garden", body: "new").Note("other", "work", body: "other"));

        (CountsOf(import).Notebooks, CountsOf(import).Notes, CountsOf(import).Updated).ShouldBe((0, 2, 0));
        EntriesOf(import).ShouldBeEmpty();
        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(pages + 2);
        (await PageOfAsync("new")).ParentId.ShouldBe(garden);
        (await PageOfAsync("plan")).ParentId.ShouldBe(garden);
        (await PageOfAsync("other")).ParentId.ShouldBe((await ItemOfAsync("work")).InkpactId);
        (await TextOfAsync(written)).ShouldBe("sow in March");
        await ShouldHoldOnlyInFoldersAsync();
    }

    private async Task ShouldHoldOnlyInFoldersAsync() => (await UseDbAsync(db =>
        db.Pages.CountAsync(p => p.ParentId != null && !db.Pages.Any(f => f.Id == p.ParentId && f.Kind == PageKind.Folder)))).ShouldBe(0);
}
