using FsCheck;
using FsCheck.Fluent;
using Inkpact.Api.Import;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Inkpact.Api.Tests.Pages;

/// <summary>
/// The conversion of a workspace from before folders (run 2.10c): each row of the card's table, the trash, who can open what
/// before and after it, and that it is done once and as a whole. Against real Postgres, on rows as the app left them then.
/// </summary>
public class FolderConversionTests(PostgresFixture postgres) : DatabaseTestBase(postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    /// <summary>An update that is not the first paragraph. The conversion compares bytes and decodes nothing.</summary>
    private static readonly byte[] Typed = [1, 1, 2, 3];

    private int _people;

    private async Task<T> InDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var db = CreateContext();
        var result = await action(db);
        await db.SaveChangesAsync();
        return result;
    }

    private Task AddAsync(params object[] rows) => InDbAsync(db =>
    {
        db.AddRange(rows);
        return Task.FromResult(0);
    });

    private async Task<User> AddUserAsync()
    {
        var user = new User { Email = $"person{++_people}@example.com", DisplayName = "Person", CreatedAt = Now };
        await AddAsync(user);
        return user;
    }

    private async Task<Workspace> AddWorkspaceAsync()
    {
        var owner = await AddUserAsync();
        var workspace = new Workspace { Name = "Workspace", OwnerId = owner.Id, CreatedAt = Now, OnlyFoldersHold = false };
        await AddAsync(workspace);
        await AddAsync(new WorkspaceMember { WorkspaceId = workspace.Id, UserId = owner.Id, Role = WorkspaceRole.Owner, CreatedAt = Now });
        return workspace;
    }

    private async Task<Guid> AddPageAsync(Workspace workspace, string title, Guid? parent = null, string key = "a0", string text = "", Action<PageDraft>? edit = null)
    {
        var draft = new PageDraft();
        edit?.Invoke(draft);
        var page = new Page
        {
            WorkspaceId = workspace.Id,
            ParentId = parent,
            Title = title,
            SortKey = key,
            ContentText = text,
            Icon = draft.Icon,
            DeletedAt = draft.DeletedAt,
            TrashCountsFrom = draft.TrashCountsFrom,
            CreatedAt = Now.AddDays(-10),
            UpdatedAt = Now.AddDays(-5),
        };
        await AddAsync(page);
        return page.Id;
    }

    private sealed class PageDraft
    {
        public string? Icon { get; set; }

        public DateTimeOffset? DeletedAt { get; set; }

        public DateTimeOffset? TrashCountsFrom { get; set; }
    }

    /// <summary>As an import before folders left an item: its page has the id of the other app too.</summary>
    private Task ImportedAsync(Workspace workspace, Guid pageId, string kind) => InDbAsync(async db =>
    {
        var run = new ImportRun
        {
            WorkspaceId = workspace.Id,
            UserId = workspace.OwnerId,
            SourceType = "joplin",
            FileName = "export.jex",
            State = ImportStates.Completed,
            CreatedAt = Now,
        };
        db.Imports.Add(run);
        await db.SaveChangesAsync();
        var externalId = pageId.ToString("N");
        db.ImportItems.Add(new ImportItem
        {
            WorkspaceId = workspace.Id,
            SourceType = "joplin",
            ExternalId = externalId,
            Kind = kind,
            InkpactId = pageId,
            ContentHash = "x",
            ImportId = run.Id,
            ImportedAt = Now,
        });
        var page = await db.Pages.SingleAsync(p => p.Id == pageId);
        (page.ExternalSourceType, page.ExternalId) = ("joplin", externalId);
        return 0;
    });

    private Task<FolderConversionCounts> ConvertAsync() =>
        new FolderConversion(new TestDbContextFactory(ConnectionString), NullLogger<FolderConversion>.Instance).RunAsync();

    private Task<Page> RowAsync(Guid id) => InDbAsync(db => db.Pages.AsNoTracking().SingleAsync(p => p.Id == id));

    private Task<List<Page>> RowsAsync(Guid workspaceId) => InDbAsync(db => db.Pages.AsNoTracking().Where(p => p.WorkspaceId == workspaceId).ToListAsync());

    /// <summary>Every row that is not in the trash itself, in tree order, indented, with a slash after a folder.</summary>
    private async Task<List<string>> OutlineAsync(Guid workspaceId)
    {
        var rows = (await RowsAsync(workspaceId)).Where(p => p.DeletedAt is null).ToLookup(p => p.ParentId);
        var lines = new List<string>();
        void Walk(Guid? parent, int depth)
        {
            foreach (var page in rows[parent].OrderBy(p => p.SortKey, StringComparer.Ordinal))
            {
                lines.Add(new string(' ', depth * 2) + page.Title + (page.Kind == PageKind.Folder ? "/" : ""));
                Walk(page.Id, depth + 1);
            }
        }

        Walk(null, 0);
        return lines;
    }

    // ---- the table ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_empty_page_with_pages_in_it_becomes_a_folder_with_the_same_id()
    {
        var workspace = await AddWorkspaceAsync();
        var list = await AddPageAsync(workspace, "Household");
        var note = await AddPageAsync(workspace, "Boiler", list, text: "Manual");
        // Everybody who opened it stored the first paragraph, and the compactor folded it.
        await AddAsync(
            new PageUpdate { PageId = list, Data = FolderConversion.FirstParagraph, CreatedAt = Now },
            new PageSnapshot { PageId = list, State = FolderConversion.FirstParagraph, StateVector = [1, 1, 3], UpdatedAt = Now },
            new PageVersion(list, FolderConversion.FirstParagraph, "House", "", Now, null, PageVersionKind.Rename),
            new Favorite { UserId = workspace.OwnerId, PageId = list, CreatedAt = Now });

        (await ConvertAsync()).ShouldBe(new FolderConversionCounts(1, 0));

        (await OutlineAsync(workspace.Id)).ShouldBe(["Household/", "  Boiler"]);
        var row = await RowAsync(list);
        (row.Kind, row.Version, row.UpdatedAt).ShouldBe((PageKind.Folder, 2, Now.AddDays(-5)));
        (await RowAsync(note)).Version.ShouldBe(1);
        (await InDbAsync(db => db.Favorites.SingleAsync())).PageId.ShouldBe(list);
    }

    [Fact]
    public async Task An_empty_notebook_and_an_empty_page_with_the_folder_icon_become_folders_with_nothing_in_them()
    {
        var workspace = await AddWorkspaceAsync();
        await ImportedAsync(workspace, await AddPageAsync(workspace, "Notebook", key: "a0"), "notebook");
        var made = await AddPageAsync(workspace, "Made on the phone", key: "a1", edit: p => p.Icon = FolderConversion.FolderIcon);
        await AddPageAsync(workspace, "Empty page", key: "a2");
        await AddPageAsync(workspace, "Note", key: "a3", text: "Text", edit: p => p.Icon = FolderConversion.FolderIcon);

        (await ConvertAsync()).ShouldBe(new FolderConversionCounts(2, 0));

        (await OutlineAsync(workspace.Id)).ShouldBe(["Notebook/", "Made on the phone/", "Empty page", "Note"]);
        (await RowAsync(made)).Icon.ShouldBeNull("a folder has a sign of its own");
    }

    [Fact]
    public async Task A_page_with_text_and_pages_goes_into_a_new_folder_as_the_first_one()
    {
        var workspace = await AddWorkspaceAsync();
        await AddPageAsync(workspace, "Before", key: "a0");
        var trip = await AddPageAsync(workspace, "Trip", key: "a1", text: "We go in May", edit: p => p.Icon = "🏝️");
        await AddPageAsync(workspace, "After", key: "a2");
        var packing = await AddPageAsync(workspace, "Packing", trip, "a0");
        await AddPageAsync(workspace, "Route", trip, "a1");
        await AddAsync(
            new PageUpdate { PageId = trip, Data = Typed, CreatedAt = Now },
            new PageVersion(trip, Typed, "Trip", "", Now, null, PageVersionKind.Automatic),
            new Favorite { UserId = workspace.OwnerId, PageId = trip, CreatedAt = Now },
            new Inkpact.Data.Entities.PageLink { SourcePageId = packing, TargetPageId = trip });

        (await ConvertAsync()).ShouldBe(new FolderConversionCounts(0, 1));

        (await OutlineAsync(workspace.Id)).ShouldBe(["Before", "Trip/", "  Trip", "  Packing", "  Route", "After"]);
        var page = await RowAsync(trip);
        (page.Kind, page.ContentText, page.Icon, page.Version, page.UpdatedAt).ShouldBe((PageKind.Page, "We go in May", "🏝️", 2, Now.AddDays(-5)));
        var folder = await RowAsync(page.ParentId!.Value);
        (folder.Icon, folder.CreatedAt, folder.UpdatedAt).ShouldBe(("🏝️", page.CreatedAt, page.UpdatedAt));
        (await RowAsync(packing)).Version.ShouldBe(2, "its place changed");
        // What belongs to the page stays with it.
        await InDbAsync(async db =>
        {
            (await db.PageUpdates.SingleAsync()).PageId.ShouldBe(trip);
            (await db.PageVersions.SingleAsync()).PageId.ShouldBe(trip);
            (await db.Favorites.SingleAsync()).PageId.ShouldBe(trip);
            (await db.PageLinks.SingleAsync()).TargetPageId.ShouldBe(trip);
            return 0;
        });
    }

    [Fact]
    public async Task Pages_with_text_in_each_other_each_get_a_folder_and_the_order_stays()
    {
        var workspace = await AddWorkspaceAsync();
        // Keys with no room between them but for longer ones, and two neighbours that both get a folder.
        var a = await AddPageAsync(workspace, "A", key: "a0", text: "a");
        var b = await AddPageAsync(workspace, "B", key: "a0V", text: "b");
        await AddPageAsync(workspace, "C", key: "a1", text: "c");
        var a1 = await AddPageAsync(workspace, "A1", a, "a0", "a1");
        await AddPageAsync(workspace, "A2", a, "a1", "a2");
        await AddPageAsync(workspace, "A1x", a1, "a0", "a1x");
        await AddPageAsync(workspace, "B1", b, "Zz", "b1");

        (await ConvertAsync()).ShouldBe(new FolderConversionCounts(0, 3));

        (await OutlineAsync(workspace.Id)).ShouldBe(["A/", "  A", "  A1/", "    A1", "    A1x", "  A2", "B/", "  B", "  B1", "C"]);
    }

    public static TheoryData<string> OwnThings => new()
    {
        "text", "file text", "to-do", "tag", "file", "update", "snapshot", "archived update", "version", "version of a file note", "imported note",
    };

    [Theory]
    [MemberData(nameof(OwnThings))]
    public async Task A_page_with_anything_of_its_own_is_not_empty(string what)
    {
        var workspace = await AddWorkspaceAsync();
        var page = await AddPageAsync(workspace, "Page", text: what == "text" ? "x" : " \n");
        await AddPageAsync(workspace, "Inside", page);
        switch (what)
        {
            case "file text":
                await InDbAsync(db => db.Pages.Where(p => p.Id == page).ExecuteUpdateAsync(s => s.SetProperty(p => p.FileText, "note")));
                break;
            case "to-do":
                await InDbAsync(db => db.Pages.Where(p => p.Id == page).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsTodo, true)));
                break;
            case "tag":
                var tag = new Tag { WorkspaceId = workspace.Id, Name = "home", NormalizedName = "home" };
                await AddAsync(tag);
                await AddAsync(new PageTag { PageId = page, TagId = tag.Id });
                break;
            case "file":
                await AddAsync(new Attachment { PageId = page, FileName = "a.pdf", ContentType = "application/pdf", Sha256 = new string('a', 64), CreatedAt = Now });
                break;
            case "update":
                // Not compacted yet, so the page's text does not say it.
                await AddAsync(new PageUpdate { PageId = page, Data = FolderConversion.FirstParagraph, CreatedAt = Now }, new PageUpdate { PageId = page, Data = Typed, CreatedAt = Now });
                break;
            case "snapshot":
                // Text that was deleted again, or something without text, such as a line.
                await AddAsync(new PageSnapshot { PageId = page, State = Typed, StateVector = [0], UpdatedAt = Now });
                break;
            case "archived update":
                await AddAsync(new ArchivedPageUpdate { Seq = 1, PageId = page, Data = Typed, CreatedAt = Now, ArchivedAt = Now });
                break;
            case "version":
                await AddAsync(new PageVersion(page, Typed, "Page", "", Now, null, PageVersionKind.Automatic));
                break;
            case "version of a file note":
                await AddAsync(new PageVersion(page, FolderConversion.FirstParagraph, "Page", "note", Now, null, PageVersionKind.Automatic));
                break;
            case "imported note":
                await ImportedAsync(workspace, page, "note");
                break;
        }

        (await ConvertAsync()).ShouldBe(new FolderConversionCounts(0, 1), what);

        (await OutlineAsync(workspace.Id)).ShouldBe(["Page/", "  Page", "  Inside"]);
        (await RowAsync(page)).Kind.ShouldBe(PageKind.Page);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_notebook_with_text_gets_a_folder_that_the_import_finds_also_without_pages_in_it(bool withPage)
    {
        // Without a folder the next import would put its new notes into a page.
        var workspace = await AddWorkspaceAsync();
        var notebook = await AddPageAsync(workspace, "Work", text: "Typed here");
        await ImportedAsync(workspace, notebook, "notebook");
        if (withPage)
        {
            await ImportedAsync(workspace, await AddPageAsync(workspace, "Note", notebook, text: "x"), "note");
        }

        (await ConvertAsync()).ShouldBe(new FolderConversionCounts(0, 1));

        (await OutlineAsync(workspace.Id)).ShouldBe(withPage ? ["Work/", "  Work", "  Note"] : ["Work/", "  Work"]);
        var page = await RowAsync(notebook);
        var folder = await RowAsync(page.ParentId!.Value);
        (page.ExternalSourceType, page.ExternalId).ShouldBe((null, null));
        (folder.ExternalSourceType, folder.ExternalId).ShouldBe(("joplin", notebook.ToString("N")));
        (await InDbAsync(db => db.ImportItems.SingleAsync(i => i.Kind == "notebook"))).InkpactId.ShouldBe(folder.Id);
    }

    // ---- the trash ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task What_is_in_the_trash_goes_through_the_same_and_keeps_its_dates()
    {
        var workspace = await AddWorkspaceAsync();
        var (deleted, counts) = (Now.AddDays(-20), Now.AddDays(-3));
        var list = await AddPageAsync(workspace, "List", key: "a0", edit: p => p.DeletedAt = deleted);
        await AddPageAsync(workspace, "In list", list);
        var text = await AddPageAsync(workspace, "Text", key: "a0", text: "x", edit: p => (p.DeletedAt, p.TrashCountsFrom) = (deleted, counts));
        var inText = await AddPageAsync(workspace, "In text", text, "a0");
        var gone = await AddPageAsync(workspace, "Gone before", text, "a0", edit: p => p.DeletedAt = deleted.AddDays(-1));

        (await ConvertAsync()).ShouldBe(new FolderConversionCounts(1, 1));

        var row = await RowAsync(list);
        (row.Kind, row.DeletedAt).ShouldBe((PageKind.Folder, deleted));
        // The folder is what is in the trash now, with everything that was hidden with the page in it.
        var page = await RowAsync(text);
        (page.DeletedAt, page.TrashCountsFrom).ShouldBe((null, null));
        var folder = await RowAsync(page.ParentId!.Value);
        (folder.Title, folder.ParentId, folder.DeletedAt, folder.TrashCountsFrom).ShouldBe(("Text", null, deleted, counts));
        (await RowAsync(inText)).ParentId.ShouldBe(folder.Id);
        var before = await RowAsync(gone);
        (before.ParentId, before.DeletedAt).ShouldBe((folder.Id, deleted.AddDays(-1)));
    }

    [Fact]
    public async Task A_page_that_only_had_something_in_the_trash_stays_a_page_and_that_is_restored_at_the_top_level()
    {
        var workspace = await AddWorkspaceAsync();
        var page = await AddPageAsync(workspace, "Ideas", text: "Mine");
        var gone = await AddPageAsync(workspace, "Old", page, edit: p => p.DeletedAt = Now);

        (await ConvertAsync()).ShouldBe(FolderConversionCounts.None);
        await using var db = CreateContext();
        var restored = await new TreeService(db, new MutableTimeProvider(Now), NullLogger<TreeService>.Instance).RestoreAsync(gone, null);

        (restored.Value?.RestoredTo).ShouldBe("root");
        (await OutlineAsync(workspace.Id)).ShouldBe(["Ideas", "Old"]);
    }

    // ---- shares ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Shares_and_links_move_to_the_new_folder_so_everyone_opens_what_they_could()
    {
        var workspace = await AddWorkspaceAsync();
        var (viewer, editor) = (await AddUserAsync(), await AddUserAsync());
        var trip = await AddPageAsync(workspace, "Trip", text: "x");
        var packing = await AddPageAsync(workspace, "Packing", trip, "a0", "y");
        var socks = await AddPageAsync(workspace, "Socks", packing, "a0");
        var other = await AddPageAsync(workspace, "Other", key: "a1");
        var link = new LinkShare { PageId = trip, Role = WorkspaceRole.Viewer, TokenHash = new byte[32], CreatedById = workspace.OwnerId, CreatedAt = Now };
        await AddAsync(
            new PageShare { PageId = trip, UserId = viewer.Id, Role = WorkspaceRole.Viewer, CreatedById = workspace.OwnerId, CreatedAt = Now, UpdatedAt = Now },
            new PageShare { PageId = packing, UserId = editor.Id, Role = WorkspaceRole.Editor, CreatedById = workspace.OwnerId, CreatedAt = Now, UpdatedAt = Now },
            link);
        Guid[] pages = [trip, packing, socks, other];
        async Task<List<string>> RolesAsync()
        {
            await using var db = CreateContext();
            var roles = new List<string>();
            foreach (var id in pages)
            {
                var linkRole = await db.Database.SqlQuery<int>($"""SELECT link_role({link.Id}, {id}, {Now}) AS "Value" """).SingleAsync();
                roles.Add($"{await new PermissionService(db).GetPageRoleAsync(viewer.Id, id)} {await new PermissionService(db).GetPageRoleAsync(editor.Id, id)} {linkRole}");
            }

            return roles;
        }

        var before = await RolesAsync();
        before.ShouldBe(["Viewer None 1", "Viewer Editor 1", "Viewer Editor 1", "None None 0"]);

        await ConvertAsync();

        (await RolesAsync()).ShouldBe(before);
        // The folders themselves: who had the page may open what holds it, which is how a new page in it is theirs too.
        var (tripFolder, packingFolder) = ((await RowAsync(trip)).ParentId!.Value, (await RowAsync(packing)).ParentId!.Value);
        await using var after = CreateContext();
        (await new PermissionService(after).GetPageRoleAsync(viewer.Id, tripFolder)).ShouldBe(WorkspaceRole.Viewer);
        (await new PermissionService(after).GetPageRoleAsync(editor.Id, tripFolder)).ShouldBe(WorkspaceRole.None);
        (await new PermissionService(after).GetPageRoleAsync(editor.Id, packingFolder)).ShouldBe(WorkspaceRole.Editor);
        (await after.LinkShares.SingleAsync()).PageId.ShouldBe(tripFolder);
    }

    // ---- once, and as a whole ----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_second_start_changes_nothing_also_when_a_new_page_looks_like_an_old_folder()
    {
        var workspace = await AddWorkspaceAsync();
        var page = await AddPageAsync(workspace, "Page", text: "x");
        await AddPageAsync(workspace, "Inside", page);
        await ConvertAsync();
        await AddPageAsync(workspace, "New", key: "a5", edit: p => p.Icon = FolderConversion.FolderIcon);
        var before = await RowsAsync(workspace.Id);

        (await ConvertAsync()).ShouldBe(FolderConversionCounts.None);

        (await RowsAsync(workspace.Id)).Select(p => (p.Id, p.ParentId, p.Kind, p.Version, p.SortKey))
            .ShouldBe(before.Select(p => (p.Id, p.ParentId, p.Kind, p.Version, p.SortKey)), ignoreOrder: true);
    }

    [Fact]
    public async Task A_workspace_made_after_folders_is_not_converted()
    {
        var workspace = await AddWorkspaceAsync();
        await InDbAsync(db => db.Workspaces.ExecuteUpdateAsync(s => s.SetProperty(w => w.OnlyFoldersHold, new Workspace().OnlyFoldersHold)));
        await AddPageAsync(workspace, "New", edit: p => p.Icon = FolderConversion.FolderIcon);

        (await ConvertAsync()).ShouldBe(FolderConversionCounts.None);

        (await OutlineAsync(workspace.Id)).ShouldBe(["New"]);
    }

    [Fact]
    public async Task One_that_breaks_off_leaves_its_workspace_as_it_was_and_the_next_start_does_it()
    {
        var done = await AddWorkspaceAsync();
        await AddPageAsync(done, "Inside", await AddPageAsync(done, "Page", text: "x"));
        var broken = await AddWorkspaceAsync();
        await AddPageAsync(broken, "Empty", edit: p => p.Icon = FolderConversion.FolderIcon);
        var page = await AddPageAsync(broken, "Page", key: "a1", text: "x");
        // A key that no key can go beside: the second step fails after the first one was written.
        var inside = await AddPageAsync(broken, "Inside", page, "!");

        await Should.ThrowAsync<FormatException>(ConvertAsync);

        (await OutlineAsync(done.Id)).ShouldBe(["Page/", "  Page", "  Inside"]);
        (await OutlineAsync(broken.Id)).ShouldBe(["Empty", "Page", "  Inside"]);

        await InDbAsync(db => db.Pages.Where(p => p.Id == inside).ExecuteUpdateAsync(s => s.SetProperty(p => p.SortKey, "a0")));
        (await ConvertAsync()).ShouldBe(new FolderConversionCounts(1, 1));
        (await OutlineAsync(broken.Id)).ShouldBe(["Empty/", "Page/", "  Page", "  Inside"]);
    }

    [Fact]
    public async Task The_app_converts_at_start_up()
    {
        var workspace = await AddWorkspaceAsync();
        await AddPageAsync(workspace, "Inside", await AddPageAsync(workspace, "Page", text: "x"));

        await using (var factory = new InkpactFactory(ConnectionString))
        {
            using var client = factory.CreateClient();
            (await client.GetAsync("/api/health")).EnsureSuccessStatusCode();
        }

        (await OutlineAsync(workspace.Id)).ShouldBe(["Page/", "  Page", "  Inside"]);
    }

    // ---- any tree ----------------------------------------------------------------------------------------------------

    /// <summary>Random old trees: five numbers make a page (its parent, its key, what it has, whether it is in the trash, whether it is a notebook).</summary>
    [Fact]
    public void Any_old_tree_keeps_its_pages_and_their_order_and_only_folders_hold_something()
    {
        var pages = Gen.Choose(1, 25).SelectMany(count => Gen.ArrayOf(Gen.Choose(0, 9999), count * 5));
        var (became, wrapped) = (0, 0);

        Check.One(Config.QuickThrowOnFailure.WithMaxTest(40).WithQuietOnSuccess(true), Prop.ForAll(Arb.From(pages), numbers =>
        {
            var counts = RunTreeAsync(numbers).GetAwaiter().GetResult();
            became += counts.BecameFolder;
            wrapped += counts.PutInFolder;
        }));

        became.ShouldBeGreaterThan(20);
        wrapped.ShouldBeGreaterThan(20);
    }

    private async Task<FolderConversionCounts> RunTreeAsync(int[] numbers)
    {
        var workspace = await AddWorkspaceAsync();
        var ids = new List<Guid>();
        for (var at = 0; at + 5 <= numbers.Length; at += 5)
        {
            Guid? parent = ids.Count == 0 || numbers[at] % 4 == 0 ? null : ids[numbers[at] / 4 % ids.Count];
            // One key after the other, so that no two siblings share one.
            var key = FractionalIndex.KeysBetween(null, null, ids.Count + 1)[^1];
            var id = await AddPageAsync(
                workspace, $"P{ids.Count}", parent, key, numbers[at + 2] % 2 == 0 ? "x" : "",
                p =>
                {
                    p.DeletedAt = numbers[at + 3] % 5 == 0 ? Now : null;
                    p.Icon = numbers[at + 1] % 6 == 0 ? FolderConversion.FolderIcon : null;
                });
            if (numbers[at + 4] % 4 == 0)
            {
                await ImportedAsync(workspace, id, "notebook");
            }

            ids.Add(id);
        }

        var old = (await RowsAsync(workspace.Id)).ToDictionary(p => p.Id);
        var counts = await ConvertAsync();
        var now = (await RowsAsync(workspace.Id)).ToDictionary(p => p.Id);

        now.Count.ShouldBe(old.Count + counts.PutInFolder);
        old.Keys.ShouldAllBe(id => now.ContainsKey(id));
        // Something in the trash by itself may have been in a page; everything else is in a folder.
        now.Values.ShouldAllBe(p => p.ParentId == null || p.DeletedAt != null || now[p.ParentId.Value].Kind == PageKind.Folder);
        // A page with text is still a page, and nothing became a folder that had some.
        old.Values.Where(p => p.ContentText != "").ShouldAllBe(p => now[p.Id].Kind == PageKind.Page);

        // A new folder stands for the page that went into it: with that read back, every page is where it was, in the same order.
        var pageOf = now.Values.Where(p => !old.ContainsKey(p.Id))
            .ToDictionary(f => f.Id, f => now.Values.Where(p => p.ParentId == f.Id && p.DeletedAt is null).MinBy(p => p.SortKey, StringComparer.Ordinal)!.Id);
        List<(Guid Id, Guid? Parent, bool InTrash)> Read(Dictionary<Guid, Page> rows)
        {
            var children = rows.Values.Where(p => p.DeletedAt is null).ToLookup(p => p.ParentId);
            var order = new List<Guid>();
            void Walk(Guid? parent)
            {
                foreach (var page in children[parent].OrderBy(p => p.SortKey, StringComparer.Ordinal))
                {
                    if (!pageOf.ContainsKey(page.Id))
                    {
                        order.Add(page.Id);
                    }

                    Walk(page.Id);
                }
            }

            Walk(null);
            foreach (var top in rows.Values.Where(p => p.DeletedAt is not null).OrderBy(p => pageOf.GetValueOrDefault(p.Id, p.Id)))
            {
                order.Add(pageOf.GetValueOrDefault(top.Id, top.Id));
                Walk(top.Id);
            }

            return [.. order.Distinct().Select(id =>
            {
                var (page, parent) = (rows[id], rows[id].ParentId);
                var holder = parent is { } folder && pageOf.TryGetValue(folder, out var of) && of == id ? rows[folder] : page;
                return (id, holder.ParentId is { } above ? pageOf.GetValueOrDefault(above, above) : (Guid?)null, holder.DeletedAt is not null);
            })];
        }

        Read(now).ShouldBe(Read(old));
        return counts;
    }
}
