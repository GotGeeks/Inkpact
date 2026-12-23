using System.Security.Cryptography;
using System.Text;
using FsCheck;
using FsCheck.Fluent;
using Inkpact.Api.Crdt;
using Inkpact.Api.Attachments;
using Inkpact.Api.Compaction;
using Inkpact.Api.Import;
using Inkpact.Api.Pages;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Inkpact.Api.Tests.Import;

/// <summary>
/// Importing an export again (run 1.16a): the content of a note is compared three ways, between what Joplin had when it was
/// last imported, what it has now and what the page is now. The real database, hub and Yjs sidecar, with people editing the
/// pages the way a client does: by appending a Yjs update.
/// </summary>
public sealed class ReimportContentTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];
    private static readonly byte[] OtherPng = [.. Png, 0x01];

    private InkpactFactory _factory = null!;
    private YjsSidecar? _sidecar;
    private SyncUser _jos = null!;
    private Guid _workspaceId;
    private Guid _userId;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_sidecar is not null)
        {
            await YjsSidecars.StopAsync(_sidecar);
        }

        NpgsqlConnection.ClearAllPools();
    }

    private string _connectionString = null!;

    private async Task StartAsync(Func<IYjsCodec, IYjsCodec>? wrapCodec = null, IReadOnlyDictionary<string, string>? settings = null)
    {
        IYjsCodec? codec = null;
        if (wrapCodec is not null)
        {
            _sidecar = await YjsSidecars.StartAsync(YjsSidecars.Create());
            codec = wrapCodec(_sidecar);
        }

        _connectionString = await postgres.CreateMigratedDatabaseAsync(pooled: true);
        _factory = new InkpactFactory(_connectionString, settings: settings, sidecar: codec is null, codec: codec);
        _jos = await SyncUser.SetUpAdministratorAsync(_factory);
        if (codec is null)
        {
            await _factory.Services.GetRequiredService<YjsSidecar>().WaitUntilReadyAsync(new CancellationTokenSource(YjsSidecars.StartTimeout).Token);
        }

        (_workspaceId, _userId) = await UseDbAsync(async db => (
            await db.Workspaces.Select(w => w.Id).SingleAsync(),
            await db.Users.Select(u => u.Id).SingleAsync()));
    }

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private IYjsCodec Codec => _factory.Services.GetRequiredService<IYjsCodec>();

    private T Service<T>()
        where T : notnull => _factory.Services.GetRequiredService<T>();

    /// <summary>The conflict copy's title the English client sends with the upload.</summary>
    private const string CopyTitle = "{title} (Joplin)";

    private async Task<ImportRun> ImportAsync(JexBuilder jex, string? copyTitle = CopyTitle)
    {
        var options = _factory.Services.GetRequiredService<ImportOptions>();
        var id = Guid.CreateVersion7();
        Directory.CreateDirectory(options.Directory);
        await File.WriteAllBytesAsync(ImportFiles.PathOf(options, id), jex.ToBytes());
        await UseDbAsync(async db =>
        {
            db.Imports.Add(new ImportRun
            {
                Id = id,
                WorkspaceId = _workspaceId,
                UserId = _userId,
                SourceType = ImportRunner.SourceType,
                FileName = "export.jex",
                CopyTitle = copyTitle,
                State = ImportStates.Queued,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
            return 0;
        });

        await _factory.Services.GetRequiredService<ImportRunner>().RunAsync(id, default);
        return await UseDbAsync(db => db.Imports.AsNoTracking().SingleAsync(i => i.Id == id));
    }

    private static ImportCounts CountsOf(ImportRun run) => ImportJson.Read<ImportCounts>(run.Counts);

    private static List<ReportEntry> EntriesOf(ImportRun run) => ImportJson.Read<List<ReportEntry>>(run.Report);

    private Task<Page> PageOfAsync(string name) =>
        UseDbAsync(db => db.Pages.AsNoTracking().SingleAsync(p => p.ExternalId == JexBuilder.Id(name)));

    private Task<ImportItem> ItemOfAsync(string name) =>
        UseDbAsync(db => db.ImportItems.AsNoTracking().SingleAsync(i => i.ExternalId == JexBuilder.Id(name)));

    private Task<int> UpdateCountAsync() => UseDbAsync(db => db.PageUpdates.CountAsync());

    private async Task<IReadOnlyList<byte[]>> InputsAsync(Guid pageId) =>
        (await _factory.Services.GetRequiredService<PageUpdateStore>().LoadAsync(pageId, default)).Inputs;

    /// <summary>The text of a page as the search extract reads it, from what is stored.</summary>
    private async Task<string> TextOfAsync(Guid pageId) =>
        (await Codec.CompactAsync(await InputsAsync(pageId), default)).Text.Trim();

    private static byte[] Document(string text) =>
        Encoding.UTF8.GetBytes($$"""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"{{text}}"}]}]}""");

    /// <summary>A person types: the page's content becomes this text, as an update of a client of their own.</summary>
    private async Task PersonEditsAsync(Guid pageId, string text)
    {
        var replacement = await Codec.ReplaceAsync(await InputsAsync(pageId), Document(text), default);
        await AppendAsync(pageId, replacement.Update);
    }

    private Task AppendAsync(Guid pageId, byte[] update) =>
        _factory.Services.GetRequiredService<PageUpdateStore>().AppendAsync(pageId, _userId, update, default);

    /// <summary>An update that only deletes the first block the import wrote: no item is made, so no state vector moves.</summary>
    private async Task<byte[]> DeleteOnlyUpdateAsync(Guid pageId)
    {
        var stateVector = (await Codec.CompactAsync(await InputsAsync(pageId), default)).StateVector;
        var writer = new Lib0Writer();
        writer.WriteVarUint(0);
        writer.WriteVarUint(1);
        writer.WriteVarUint(StateVectors.TryDecode(stateVector)!.Keys.Single(client => client != 1));
        writer.WriteVarUint(1);
        writer.WriteVarUint(0);
        writer.WriteVarUint(1);
        return writer.ToArray();
    }


    /// <summary>A notebook with two notes. "Aplan" sorts before "Bother", so a copy of it has a note after it to go before.</summary>
    private static JexBuilder Library(string plan = "Original text", string? updatedTime = null) => new JexBuilder()
        .Folder("work")
        .Note("plan", "work", body: plan, title: "Aplan", extra: updatedTime is null ? null : new() { ["updated_time"] = updatedTime })
        .Note("other", "work", body: "Another note", title: "Bother");

    private Task<List<Page>> PagesAsync() => UseDbAsync(db => db.Pages.AsNoTracking().ToListAsync());

    // ---- changed only in Joplin ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_note_that_changed_only_in_Joplin_gets_its_new_content_and_the_same_export_again_changes_nothing()
    {
        await StartAsync();
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        var itemBefore = await ItemOfAsync("plan");

        var import = await ImportAsync(Library("Changed in Joplin"));

        var counts = CountsOf(import);
        (counts.Updated, counts.AlreadyImported, counts.Conflicts, counts.Failed, counts.Notes).ShouldBe((1, 2, 0, 0, 0));
        (await TextOfAsync(plan.Id)).ShouldBe("Changed in Joplin");
        (await PageOfAsync("plan")).ContentText.Trim().ShouldBe("Changed in Joplin");
        EntriesOf(import).ShouldBeEmpty();
        var item = await ItemOfAsync("plan");
        ImportBase.FromJson(item.Base)!.ContentKey.ShouldNotBe(ImportBase.FromJson(itemBefore.Base)!.ContentKey);
        item.ContentHash.ShouldNotBe(itemBefore.ContentHash);
        item.PageFingerprint.ShouldNotBe(itemBefore.PageFingerprint);
        item.ImportId.ShouldBe(import.Id);

        var updates = await UpdateCountAsync();
        var again = await ImportAsync(Library("Changed in Joplin"));
        (CountsOf(again).AlreadyImported, CountsOf(again).Updated).ShouldBe((3, 0));
        (await UpdateCountAsync()).ShouldBe(updates);
    }

    [Fact]
    public async Task A_page_that_is_open_gets_the_new_content_without_reloading()
    {
        await StartAsync();
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        await using var editor = await _jos.ConnectAsync();
        var synced = await editor.SyncAsync(plan.Id);

        await ImportAsync(Library("Changed in Joplin"));

        // A replacement comes as the announcement and a Sync that holds it, so that the client checks what it deletes.
        (await editor.ReceiveAsync()).Type.ShouldBe(MessageType.Replaced);
        var update = await editor.ReceiveAsync(MessageType.Sync);
        update.PageId.ShouldBe(plan.Id);
        // What the editor holds with the update applied.
        (await Codec.CompactAsync([.. synced.Updates, .. update.Updates], default)).Text.Trim().ShouldBe("Changed in Joplin");
        await editor.ExpectSilenceAsync();
    }

    [Fact]
    public async Task An_edit_stored_while_the_new_content_was_made_is_not_overwritten_and_Joplins_version_becomes_a_copy()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner));
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        // Someone types while the import makes the replacement from the page as it read it.
        codec!.WhileReplacing = () => PersonEditsAsync(plan.Id, "typed meanwhile");

        var import = await ImportAsync(Library("Changed in Joplin"));

        (CountsOf(import).Updated, CountsOf(import).Conflicts, CountsOf(import).Failed).ShouldBe((0, 1, 0));
        (await TextOfAsync(plan.Id)).ShouldBe("typed meanwhile");
        var copy = (await PagesAsync()).Single(p => p.Title == "Aplan (Joplin)");
        (await TextOfAsync(copy.Id)).ShouldBe("Changed in Joplin");
    }

    [Fact]
    public async Task A_page_put_in_the_trash_while_its_new_content_was_made_is_left_there_as_it_was()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner));
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        var before = await ItemOfAsync("plan");
        var updates = await UpdateCountAsync();
        codec!.WhileReplacing = () => TrashAsync(plan.Id);

        var import = await ImportAsync(Library("Changed in Joplin"));

        (CountsOf(import).Updated, CountsOf(import).AlreadyInTrash, CountsOf(import).Failed).ShouldBe((0, 1, 0));
        (await TextOfAsync(plan.Id)).ShouldBe("Original text");
        (await UpdateCountAsync()).ShouldBe(updates);
        (await ItemOfAsync("plan")).ContentHash.ShouldBe(before.ContentHash);
    }

    [Fact]
    public async Task An_edit_that_the_compactor_folded_away_while_the_new_content_was_made_still_stops_the_replacement()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner));
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        codec!.WhileReplacing = async () =>
        {
            await PersonEditsAsync(plan.Id, "typed meanwhile");
            (await _factory.Services.GetRequiredService<Compactor>().CompactAsync(plan.Id, default)).ShouldBe(CompactionResult.Compacted);
            // The edit is in the snapshot now, not in the log.
            (await UseDbAsync(db => db.PageUpdates.CountAsync(u => u.PageId == plan.Id))).ShouldBe(0);
        };

        var import = await ImportAsync(Library("Changed in Joplin"));

        (CountsOf(import).Updated, CountsOf(import).Conflicts).ShouldBe((0, 1));
        (await TextOfAsync(plan.Id)).ShouldBe("typed meanwhile");
    }

    [Fact]
    public async Task A_page_the_sidecar_cannot_replace_is_a_failed_item_and_refused_content_a_fault_in_the_conversion()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner));
        await ImportAsync(Library());

        codec!.Rejection = new YjsRejectedException("The request is over the size the sidecar accepts");
        var tooLarge = await ImportAsync(Library("Changed in Joplin"));
        codec.Rejection = new YjsRejectedException("unknown node iframe", invalidContent: true);
        var refused = await ImportAsync(Library("Changed in Joplin"));

        EntriesOf(tooLarge).Single().Reasons.Single().Code.ShouldBe(NoteCodes.ItemFailed);
        EntriesOf(refused).Single().Reasons.Single().Code.ShouldBe(NoteCodes.ConversionFailed);
    }

    [Fact]
    public async Task A_page_whose_own_log_does_not_decode_is_a_failed_item_not_a_fault_in_the_conversion()
    {
        await StartAsync();
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        await AppendAsync(plan.Id, [1, 2, 3]);

        var import = await ImportAsync(Library("Changed in Joplin"));

        EntriesOf(import).Single().Reasons.Single().Code.ShouldBe(NoteCodes.ItemFailed);
    }

    [Fact]
    public async Task A_note_that_changed_in_Joplin_reads_the_page_once_to_be_replaced()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner));
        await ImportAsync(Library());

        await ImportAsync(Library("Changed in Joplin"));

        // One replacement, which says what the page was before as well; no separate look at the page.
        (codec!.Replacements, codec.Fingerprints).ShouldBe((1, 0));
    }

    [Fact]
    public async Task A_note_whose_markup_changed_from_Markdown_to_HTML_with_the_same_body_is_converted_again()
    {
        await StartAsync();
        // Emphasis in Markdown, the same characters as they are in HTML.
        const string body = "*stars*";
        await ImportAsync(new JexBuilder().Folder("work").Note("plan", "work", body: body, title: "Aplan"));
        var plan = await PageOfAsync("plan");
        (await TextOfAsync(plan.Id)).ShouldBe("stars");

        var import = await ImportAsync(new JexBuilder().Folder("work").Note("plan", "work", body: body, title: "Aplan", html: true));

        CountsOf(import).Updated.ShouldBe(1);
        (await TextOfAsync(plan.Id)).ShouldBe("*stars*");
    }

    [Fact]
    public async Task A_file_whose_bytes_changed_in_Joplin_reaches_the_page_though_the_note_itself_did_not_change()
    {
        await StartAsync();
        await ImportAsync(WithPicture("Same text", Png));
        var plan = await PageOfAsync("plan");
        var first = await UseDbAsync(db => db.Attachments.AsNoTracking().SingleAsync(a => a.PageId == plan.Id));

        // Joplin rewrites the resource's item (its size and time) when its file is replaced; the note's own item stays.
        var import = await ImportAsync(WithPicture("Same text", OtherPng));

        CountsOf(import).Updated.ShouldBe(1);
        var rows = await UseDbAsync(db => db.Attachments.AsNoTracking().Where(a => a.PageId == plan.Id).ToListAsync());
        rows.Single(a => a.ExternalId == JexBuilder.Id("pic")).Sha256.ShouldBe(Convert.ToHexStringLower(SHA256.HashData(OtherPng)));
        rows.Single(a => a.Id == first.Id).ExternalId.ShouldBeNull();
        CountsOf(await ImportAsync(WithPicture("Same text", OtherPng))).AlreadyImported.ShouldBe(2);
    }

    [Fact]
    public async Task A_file_whose_item_changed_but_not_its_bytes_does_not_change_the_note()
    {
        await StartAsync();
        await ImportAsync(WithPicture("Same text", Png));
        var plan = await PageOfAsync("plan");
        await PersonEditsAsync(plan.Id, "my own words");

        // Joplin's OCR wrote the text it found into the resource's item, and bumped its time; the picture is the same.
        var import = await ImportAsync(new JexBuilder()
            .Folder("work")
            .Note("plan", "work", body: $"Same text\n\n![a picture](:/{JexBuilder.Id("pic")})", title: "Aplan")
            .Resource("pic", "picture.png", Png, "image/png", new() { ["ocr_text"] = "found text", ["ocr_status"] = "2", ["updated_time"] = "2026-06-01T00:00:00.000Z" }));

        (CountsOf(import).Conflicts, CountsOf(import).Updated).ShouldBe((0, 0));
        (await TextOfAsync(plan.Id)).ShouldBe("my own words");
    }

    [Fact]
    public async Task A_note_changed_in_both_places_builds_no_replacement_it_would_not_use()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner));
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        await PersonEditsAsync(plan.Id, "my own words");
        var replacementsBefore = codec!.Replacements;

        await ImportAsync(Library("Changed in Joplin"));

        // The page's log has an update after the import's: the page is read once, and only the copy is built.
        (codec.Replacements - replacementsBefore, codec.Fingerprints).ShouldBe((0, 1));
    }

    [Fact]
    public async Task Pages_the_sidecar_cannot_replace_are_failed_items_and_never_stop_the_import()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner));
        JexBuilder Many(string text)
        {
            var jex = new JexBuilder().Folder("work");
            for (var i = 0; i < 15; i++)
            {
                jex.Note($"n{i}", "work", body: $"{text} {i}");
            }

            return jex;
        }

        await ImportAsync(Many("First"));
        codec!.Rejection = new YjsRejectedException("Some page log the sidecar cannot read");

        var import = await ImportAsync(Many("Second"));

        import.State.ShouldBe(ImportStates.Completed);
        CountsOf(import).Failed.ShouldBe(15);
    }

    [Fact]
    public async Task A_notes_title_that_is_not_taken_over_gives_no_reason_in_the_report()
    {
        await StartAsync();
        var title = new string('t', TreeService.MaxTitleLength + 20);
        await ImportAsync(new JexBuilder().Folder("work").Note("plan", "work", body: "Original text", title: title));

        var import = await ImportAsync(new JexBuilder().Folder("work").Note("plan", "work", body: "Changed in Joplin", title: title));

        CountsOf(import).Updated.ShouldBe(1);
        EntriesOf(import).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_file_stored_for_one_page_is_not_read_and_stored_again_for_the_next()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner));
        var store = (LocalAttachmentStore)_factory.Services.GetRequiredService<IAttachmentStore>();
        var sha = Convert.ToHexStringLower(SHA256.HashData(Png));
        // After the first note stored the picture, and before the second note's turn: the stored file goes away.
        codec!.WhileBuilding = () =>
        {
            File.Delete(store.PathFor(sha));
            return Task.CompletedTask;
        };

        var import = await ImportAsync(new JexBuilder()
            .Folder("work")
            .Note("a", "work", body: $"![a](:/{JexBuilder.Id("pic")})")
            .Note("b", "work", body: $"![b](:/{JexBuilder.Id("pic")})")
            .Resource("pic", "picture.png", Png, "image/png"));

        CountsOf(import).Notes.ShouldBe(2);
        (await UseDbAsync(db => db.Attachments.CountAsync(a => a.Sha256 == sha))).ShouldBe(2);
        File.Exists(store.PathFor(sha)).ShouldBeFalse();
    }

    private async Task TrashAsync(Guid pageId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TreeService>().TrashAsync(pageId, null)).Succeeded.ShouldBeTrue();
    }

    // ---- changed only here -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_note_that_changed_only_in_Inkpact_is_left_alone_also_when_Joplin_only_touched_its_file()
    {
        await StartAsync();
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        await PersonEditsAsync(plan.Id, "my own words");
        var updates = await UpdateCountAsync();
        var item = await ItemOfAsync("plan");

        var same = await ImportAsync(Library());
        // Joplin rewrites updated_time and other lines without a change a person can see.
        var touched = await ImportAsync(Library(updatedTime: "2026-05-05T01:02:03.000Z"));

        CountsOf(same).AlreadyImported.ShouldBe(3);
        CountsOf(touched).AlreadyImported.ShouldBe(3);
        (CountsOf(touched).Updated, CountsOf(touched).Conflicts).ShouldBe((0, 0));
        (await TextOfAsync(plan.Id)).ShouldBe("my own words");
        (await UpdateCountAsync()).ShouldBe(updates);
        (await PagesAsync()).Count.ShouldBe(3);

        // The file's hash moved on, so the next import passes over it unparsed; the base is what Joplin had, untouched.
        var after = await ItemOfAsync("plan");
        after.ContentHash.ShouldNotBe(item.ContentHash);
        after.Base.ShouldBe(item.Base);
    }

    // ---- changed in both -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_note_that_changed_in_both_keeps_the_version_here_and_gets_Joplins_as_a_copy_beside_it()
    {
        await StartAsync();
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        var other = await PageOfAsync("other");
        await PersonEditsAsync(plan.Id, "my own words");

        var import = await ImportAsync(Library("Changed in Joplin"));

        var counts = CountsOf(import);
        (counts.Conflicts, counts.Updated, counts.AlreadyImported, counts.Failed).ShouldBe((1, 0, 2, 0));
        (await TextOfAsync(plan.Id)).ShouldBe("my own words");

        var copy = (await PagesAsync()).Single(p => p.Title == "Aplan (Joplin)");
        (await TextOfAsync(copy.Id)).ShouldBe("Changed in Joplin");
        copy.ParentId.ShouldBe(plan.ParentId);
        copy.ExternalId.ShouldBeNull();
        copy.ExternalSourceType.ShouldBeNull();
        (await UseDbAsync(db => db.ImportItems.CountAsync(i => i.InkpactId == copy.Id))).ShouldBe(0);
        (await PageOfAsync("plan")).Title.ShouldBe("Aplan");

        // Right after the original, before the page that came after it.
        string.CompareOrdinal(plan.SortKey, copy.SortKey).ShouldBeLessThan(0);
        string.CompareOrdinal(copy.SortKey, other.SortKey).ShouldBeLessThan(0);

        var entry = EntriesOf(import).Single();
        (entry.Status, entry.PageId, entry.OriginalPageId, entry.Kind).ShouldBe((ReportStatus.ConflictCopy, copy.Id, plan.Id, "note"));
        entry.Reasons.Select(r => r.Code).ShouldContain(NoteCodes.ContentConflict);
    }

    [Fact]
    public async Task A_conflict_copy_is_titled_in_the_words_the_upload_came_with_or_keeps_the_notes_title_without_them()
    {
        await StartAsync();
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        await PersonEditsAsync(plan.Id, "my own words");

        await ImportAsync(Library("Changed in Joplin"), "{title} (uit Joplin)");
        await ImportAsync(Library("Changed in Joplin again"), copyTitle: null);

        var titles = (await PagesAsync()).Where(p => p.ExternalId == null && p.ParentId == plan.ParentId).Select(p => p.Title).Order();
        titles.ShouldBe(["Aplan", "Aplan (uit Joplin)"]);
    }

    [Fact]
    public async Task A_long_title_is_cut_so_that_the_copys_title_still_fits()
    {
        await StartAsync();
        // 300 characters outside the basic plane: 600 UTF-16 units, so any cut lands next to half a character.
        var title = string.Concat(Enumerable.Repeat("😀", 300));
        await ImportAsync(new JexBuilder().Folder("work").Note("plan", "work", body: "Original text", title: title));
        var plan = await PageOfAsync("plan");
        await PersonEditsAsync(plan.Id, "my own words");

        await ImportAsync(new JexBuilder().Folder("work").Note("plan", "work", body: "Changed in Joplin", title: title));

        var copy = (await PagesAsync()).Single(p => p.ExternalId == null && p.Id != plan.Id && p.ParentId == plan.ParentId);
        copy.Title.Length.ShouldBeLessThanOrEqualTo(TreeService.MaxTitleLength);
        copy.Title.ShouldEndWith(" (Joplin)");
        // Never half a character.
        for (var i = 0; i < copy.Title.Length; i++)
        {
            if (char.IsHighSurrogate(copy.Title[i]))
            {
                char.IsLowSurrogate(copy.Title[++i]).ShouldBeTrue();
            }
            else
            {
                char.IsLowSurrogate(copy.Title[i]).ShouldBeFalse();
            }
        }
    }

    [Fact]
    public async Task The_same_export_after_a_conflict_makes_no_second_copy_and_a_later_change_in_Joplin_makes_another_and_never_overwrites()
    {
        await StartAsync();
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        await PersonEditsAsync(plan.Id, "my own words");
        await ImportAsync(Library("Changed in Joplin"));
        var pages = (await PagesAsync()).Count;
        var updates = await UpdateCountAsync();

        var again = await ImportAsync(Library("Changed in Joplin"));

        CountsOf(again).AlreadyImported.ShouldBe(3);
        (await PagesAsync()).Count.ShouldBe(pages);
        (await UpdateCountAsync()).ShouldBe(updates);

        var later = await ImportAsync(Library("Changed in Joplin again"));

        CountsOf(later).Conflicts.ShouldBe(1);
        (await PagesAsync()).Count.ShouldBe(pages + 1);
        (await TextOfAsync(plan.Id)).ShouldBe("my own words");
        var texts = new List<string>();
        foreach (var copy in (await PagesAsync()).Where(p => p.Title == "Aplan (Joplin)"))
        {
            texts.Add(await TextOfAsync(copy.Id));
        }

        texts.Order().ShouldBe(["Changed in Joplin", "Changed in Joplin again"]);
    }

    [Fact]
    public async Task No_copy_is_made_beside_a_page_whose_notebook_was_put_in_the_trash_while_the_copy_was_made()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner));
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        await PersonEditsAsync(plan.Id, "my own words");
        var work = await PageOfAsync("work");
        codec!.WhileBuilding = () => TrashAsync(work.Id);

        var import = await ImportAsync(Library("Changed in Joplin"));

        (CountsOf(import).Conflicts, CountsOf(import).AlreadyInTrash).ShouldBe((0, 1));
        (await PagesAsync()).ShouldNotContain(p => p.Title == "Aplan (Joplin)");
        (await TextOfAsync(plan.Id)).ShouldBe("my own words");
    }

    [Fact]
    public async Task A_deletion_alone_counts_as_a_change_here()
    {
        await StartAsync();
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        var item = await ItemOfAsync("plan");
        await AppendAsync(plan.Id, await DeleteOnlyUpdateAsync(plan.Id));
        var current = await Codec.CompactAsync(await InputsAsync(plan.Id), default);
        // The premise: deleting moves no state vector, so the vector alone cannot see it.
        StateVectors.HasGonePast(current.StateVector, item.StateVector!).ShouldBeFalse();
        (await TextOfAsync(plan.Id)).ShouldBeEmpty();

        var import = await ImportAsync(Library("Changed in Joplin"));

        (CountsOf(import).Conflicts, CountsOf(import).Updated).ShouldBe((1, 0));
        (await TextOfAsync(plan.Id)).ShouldBeEmpty();
    }

    // ---- a newer converter -----------------------------------------------------------------------------------------------

    private Task SetConverterVersionAsync(string name, int version) =>
        UseDbAsync(db => db.ImportItems.Where(i => i.ExternalId == JexBuilder.Id(name)).ExecuteUpdateAsync(set => set.SetProperty(i => i.ConverterVersion, version)));

    [Fact]
    public async Task A_page_made_by_an_older_converter_that_nobody_touched_is_converted_again()
    {
        await StartAsync();
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        await SetConverterVersionAsync("plan", ImportOptions.ConverterVersion - 1);
        var updates = await UpdateCountAsync();

        var import = await ImportAsync(Library());

        var counts = CountsOf(import);
        (counts.Reconverted, counts.Updated, counts.AlreadyImported, counts.KeptInInkpact).ShouldBe((1, 0, 2, 0));
        (await UpdateCountAsync()).ShouldBe(updates + 1);
        (await TextOfAsync(plan.Id)).ShouldBe("Original text");
        (await ItemOfAsync("plan")).ConverterVersion.ShouldBe(ImportOptions.ConverterVersion);

        (CountsOf(await ImportAsync(Library())).AlreadyImported).ShouldBe(3);
    }

    [Fact]
    public async Task A_page_made_by_an_older_converter_that_someone_changed_is_left_alone()
    {
        await StartAsync();
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        await PersonEditsAsync(plan.Id, "my own words");
        await SetConverterVersionAsync("plan", ImportOptions.ConverterVersion - 1);
        var updates = await UpdateCountAsync();

        var import = await ImportAsync(Library());

        var counts = CountsOf(import);
        (counts.KeptInInkpact, counts.Reconverted, counts.Conflicts).ShouldBe((1, 0, 0));
        (await TextOfAsync(plan.Id)).ShouldBe("my own words");
        (await UpdateCountAsync()).ShouldBe(updates);
        (await ItemOfAsync("plan")).ConverterVersion.ShouldBe(ImportOptions.ConverterVersion);
        CountsOf(await ImportAsync(Library())).KeptInInkpact.ShouldBe(0);
    }

    // ---- items of run 1.15 -----------------------------------------------------------------------------------------------

    /// <summary>The item as run 1.15 left it: no base, no fingerprint, no sequence number, and a hash of the note's file alone.</summary>
    private Task MakeItLikeRun115Async(string name, JexBuilder export)
    {
        var fileHash = Convert.ToHexStringLower(SHA256.HashData(export.ItemBytes(name)));
        return UseDbAsync(db => db.ImportItems.Where(i => i.ExternalId == JexBuilder.Id(name)).ExecuteUpdateAsync(
            set => set.SetProperty(i => i.Base, (string?)null)
                .SetProperty(i => i.PageFingerprint, (byte[]?)null)
                .SetProperty(i => i.PageSeq, (long?)null)
                .SetProperty(i => i.ContentHash, fileHash)));
    }

    [Fact]
    public async Task An_item_without_a_base_is_compared_by_its_files_hash_and_the_state_vector()
    {
        await StartAsync();
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        var other = await PageOfAsync("other");
        await MakeItLikeRun115Async("plan", Library());
        await MakeItLikeRun115Async("other", Library());
        await PersonEditsAsync(other.Id, "my own words");

        var import = await ImportAsync(new JexBuilder()
            .Folder("work")
            .Note("plan", "work", body: "Changed in Joplin", title: "Aplan")
            .Note("other", "work", body: "Also changed in Joplin", title: "Bother"));

        var counts = CountsOf(import);
        (counts.Updated, counts.Conflicts, counts.AlreadyImported).ShouldBe((1, 1, 1));
        (await TextOfAsync(plan.Id)).ShouldBe("Changed in Joplin");
        (await TextOfAsync(other.Id)).ShouldBe("my own words");
        // The base is there from now on.
        ImportBase.FromJson((await ItemOfAsync("plan")).Base)!.ContentKey.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_note_of_run_115_that_did_not_change_is_left_alone_and_gets_its_base_also_when_it_uses_a_file()
    {
        await StartAsync();
        var export = WithPicture("Same text", Png);
        await ImportAsync(export);
        var plan = await PageOfAsync("plan");
        await MakeItLikeRun115Async("plan", export);
        await PersonEditsAsync(plan.Id, "my own words");

        var import = await ImportAsync(WithPicture("Same text", Png));

        (CountsOf(import).AlreadyImported, CountsOf(import).Conflicts, CountsOf(import).Updated).ShouldBe((2, 0, 0));
        (await PagesAsync()).ShouldNotContain(p => p.Title.EndsWith(" (Joplin)"));
        (await TextOfAsync(plan.Id)).ShouldBe("my own words");
        // It has a base now, and the next import passes over it unparsed.
        (await ItemOfAsync("plan")).Base.ShouldNotBeNull();
        CountsOf(await ImportAsync(WithPicture("Same text", Png))).AlreadyImported.ShouldBe(2);
    }

    // ---- files -----------------------------------------------------------------------------------------------------------

    private static JexBuilder WithPicture(string text, byte[] picture) => new JexBuilder()
        .Folder("work")
        .Note("plan", "work", body: $"{text}\n\n![a picture](:/{JexBuilder.Id("pic")})", title: "Aplan")
        .Resource("pic", "picture.png", picture, "image/png");

    [Fact]
    public async Task A_file_with_the_same_bytes_is_reused_and_one_that_changed_gets_a_new_row_while_the_old_one_stays()
    {
        await StartAsync();
        await ImportAsync(WithPicture("First", Png));
        var plan = await PageOfAsync("plan");
        var first = await UseDbAsync(db => db.Attachments.AsNoTracking().SingleAsync(a => a.PageId == plan.Id));

        // Gone from the store: if the import stored the same bytes again, the file would be back.
        var store = (LocalAttachmentStore)_factory.Services.GetRequiredService<IAttachmentStore>();
        File.Delete(store.PathFor(first.Sha256));

        var sameFile = await ImportAsync(WithPicture("Second", Png));

        CountsOf(sameFile).Updated.ShouldBe(1);
        CountsOf(sameFile).Images.ShouldBe(0);
        (await UseDbAsync(db => db.Attachments.AsNoTracking().Where(a => a.PageId == plan.Id).Select(a => a.Id).ToListAsync())).ShouldBe([first.Id]);
        File.Exists(store.PathFor(first.Sha256)).ShouldBeFalse();

        var newBytes = await ImportAsync(WithPicture("Third", OtherPng));

        CountsOf(newBytes).Images.ShouldBe(1);
        var rows = await UseDbAsync(db => db.Attachments.AsNoTracking().Where(a => a.PageId == plan.Id).ToListAsync());
        rows.Count.ShouldBe(2);
        rows.Single(a => a.Id == first.Id).ExternalId.ShouldBeNull();
        var current = rows.Single(a => a.Id != first.Id);
        (current.ExternalId, current.Sha256).ShouldBe((JexBuilder.Id("pic"), Convert.ToHexStringLower(SHA256.HashData(OtherPng))));
        (await TextOfAsync(plan.Id)).ShouldBe("Third");
    }

    // ---- a large page is compacted right after its replacement (run 1.22) -------------------------------------------------------

    private Task<int> LiveUpdatesAsync(Guid pageId) => UseDbAsync(db => LargePages.LiveUpdatesAsync(db, pageId));

    private Task<PageSnapshot?> SnapshotOfAsync(Guid pageId) => UseDbAsync(db => LargePages.SnapshotOfAsync(db, pageId));

    private static JexBuilder Large(string start, int bytes) => Library(LargePages.Words(start, bytes));

    /// <summary>A large page that Joplin then changed, imported twice: the old content, then the new one, which the import compacts.</summary>
    private async Task<Guid> ReplacedLargePageAsync()
    {
        await ImportAsync(Large("old ", 2500));
        var plan = await PageOfAsync("plan");
        await ImportAsync(Large("new ", 2600));
        return plan.Id;
    }

    [Fact]
    public async Task A_client_that_opens_a_large_page_after_its_replacement_is_sent_the_new_content_only_and_is_not_dropped()
    {
        await StartAsync(settings: LargePages.Settings());
        var plan = await ReplacedLargePageAsync();

        await using var late = await _jos.ConnectAsync();
        var synced = await late.SyncAsync(plan);

        // The old and new content together are more than a page may be; the page after the compaction is not.
        synced.Updates.Sum(update => (long)update.Length).ShouldBeLessThanOrEqualTo(LargePages.UpdateLimit);
        (await Codec.CompactAsync(synced.Updates, default)).Text.Trim().ShouldStartWith("new ");
        await late.ExpectSilenceAsync();
    }

    [Fact]
    public async Task A_client_that_has_a_large_page_open_gets_the_replacement_and_ends_as_a_client_that_opens_it_later_does()
    {
        await StartAsync(settings: LargePages.Settings());
        await ImportAsync(Large("old ", 2500));
        var plan = await PageOfAsync("plan");
        await using var editor = await _jos.ConnectAsync();
        var synced = await editor.SyncAsync(plan.Id);

        await ImportAsync(Large("new ", 2600));

        // A replacement comes as the announcement and a Sync that holds it, so that the client checks what it deletes.
        (await editor.ReceiveAsync()).Type.ShouldBe(MessageType.Replaced);
        var update = await editor.ReceiveAsync(MessageType.Sync);
        update.PageId.ShouldBe(plan.Id);
        var open = (await Codec.CompactAsync([.. synced.Updates, .. update.Updates], default)).Text.Trim();
        await using var later = await _jos.ConnectAsync();
        var fresh = (await Codec.CompactAsync((await later.SyncAsync(plan.Id)).Updates, default)).Text.Trim();
        open.ShouldStartWith("new ");
        fresh.ShouldBe(open);
        await editor.ExpectSilenceAsync();
    }

    [Fact]
    public async Task A_page_the_import_compacted_is_still_unchanged_here_for_the_next_import_which_does_not_read_it()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner), LargePages.Settings());
        var plan = await ReplacedLargePageAsync();
        var seq = (await ItemOfAsync("plan")).PageSeq;
        var fingerprints = codec!.Fingerprints;
        var updates = await UpdateCountAsync();

        // Joplin touched the note's file but not its body.
        var again = await ImportAsync(Library(LargePages.Words("new ", 2600), updatedTime: "2026-05-05T01:02:03.000Z"));

        var counts = CountsOf(again);
        (counts.Updated, counts.Conflicts, counts.Failed).ShouldBe((0, 0, 0));
        codec.Fingerprints.ShouldBe(fingerprints);
        (await UpdateCountAsync()).ShouldBe(updates);
        (await ItemOfAsync("plan")).PageSeq.ShouldBe(seq);
        (await SnapshotOfAsync(plan)).ShouldNotBeNull().Watermark.ShouldBe(seq!.Value);
    }

    [Fact]
    public async Task A_compaction_that_cannot_run_leaves_the_replacement_in_the_log_and_the_page_is_compacted_later()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner), LargePages.Settings());
        await ImportAsync(Large("old ", 2500));
        var plan = await PageOfAsync("plan");
        // The next compaction, the import's, finds the sidecar down.
        codec!.UnavailableFromCompaction = codec.Compactions + 1;

        var import = await ImportAsync(Large("new ", 2600));

        CountsOf(import).Updated.ShouldBe(1);
        EntriesOf(import).ShouldBeEmpty();
        (await SnapshotOfAsync(plan.Id)).ShouldBeNull();
        (await LiveUpdatesAsync(plan.Id)).ShouldBeGreaterThan(1);

        codec.UnavailableFromCompaction = 0;
        (await Service<Compactor>().CompactAsync(plan.Id, default)).ShouldBe(CompactionResult.Compacted);
        (await TextOfAsync(plan.Id)).ShouldStartWith("new ");
        (await LiveUpdatesAsync(plan.Id)).ShouldBe(0);
    }

    [Fact]
    public async Task A_compaction_that_does_not_verify_leaves_the_replacement_in_the_log_and_changes_nothing_else()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner), LargePages.Settings());
        await ImportAsync(Large("old ", 2500));
        var plan = await PageOfAsync("plan");
        codec!.BrokenFromCompaction = codec.Compactions + 1;

        var import = await ImportAsync(Large("new ", 2600));

        CountsOf(import).Updated.ShouldBe(1);
        (CountsOf(import).Failed, CountsOf(import).Conflicts).ShouldBe((0, 0));
        (await SnapshotOfAsync(plan.Id)).ShouldBeNull();
        (await TextOfAsync(plan.Id)).ShouldStartWith("new ");
        (await PageOfAsync("plan")).ContentText.ShouldStartWith("new ");
        (await UseDbAsync(db => db.ArchivedPageUpdates.CountAsync(a => a.PageId == plan.Id))).ShouldBe(0);
    }

    [Fact]
    public async Task A_page_whose_last_compaction_could_not_run_is_compacted_before_its_next_replacement_so_that_one_is_text()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner), LargePages.Settings());
        await ImportAsync(Large("old ", 2500));
        var plan = await PageOfAsync("plan");
        codec!.UnavailableFromCompaction = codec.Compactions + 1;
        await ImportAsync(Large("new ", 2600));
        codec.UnavailableFromCompaction = 0;
        (await LiveUpdatesAsync(plan.Id)).ShouldBeGreaterThan(1);

        // Old, new and this one together would be over three quarters of the queue; the page as it is, and this one, are not.
        var third = await ImportAsync(Large("third ", 2700));

        CountsOf(third).Updated.ShouldBe(1);
        EntriesOf(third).ShouldBeEmpty();
        (await TextOfAsync(plan.Id)).ShouldStartWith("third ");
        (await LiveUpdatesAsync(plan.Id)).ShouldBe(0);
    }

    /// <summary>A second connection holding the compactor's lock for a page, as a worker that is compacting it does.</summary>
    private async Task<NpgsqlConnection> HoldCompactionLockAsync(Guid pageId)
    {
        var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"select pg_advisory_lock({Compactor.LockClass}, hashtext('{pageId}'))", connection);
        await command.ExecuteNonQueryAsync();
        return connection;
    }

    [Fact]
    public async Task A_page_the_worker_is_compacting_is_left_to_it_and_the_worker_takes_it_at_its_next_round_for_its_size()
    {
        // A page's live updates over this many bytes make it a candidate at once (the app's is 2 MiB).
        await StartAsync(settings: LargePages.Settings(new Dictionary<string, string> { ["Compaction:LiveBytesThreshold"] = "1000" }));
        await ImportAsync(Large("old ", 2500));
        var plan = await PageOfAsync("plan");

        ImportRun run;
        await using (var held = await HoldCompactionLockAsync(plan.Id))
        {
            // The import does not wait for the worker: it would hold up nothing, but it has no reason to either.
            run = await ImportAsync(Large("new ", 2600)).WaitAsync(TimeSpan.FromSeconds(30));
            await using var unlock = new NpgsqlCommand("select pg_advisory_unlock_all()", held);
            await unlock.ExecuteNonQueryAsync();
        }

        CountsOf(run).Updated.ShouldBe(1);
        (await SnapshotOfAsync(plan.Id)).ShouldBeNull();
        (await LiveUpdatesAsync(plan.Id)).ShouldBeGreaterThan(1);

        // Fresh and few updates, but large: the worker's next round takes the page.
        var worker = Service<IEnumerable<IHostedService>>().OfType<CompactionWorker>().Single();
        (await worker.RunRoundAsync(default)).Compacted.ShouldBe(1);
        (await LiveUpdatesAsync(plan.Id)).ShouldBe(0);
        (await TextOfAsync(plan.Id)).ShouldStartWith("new ");
    }

    // ---- a note that fails -----------------------------------------------------------------------------------------------

    /// <summary>
    /// The real sidecar, with what a test makes happen at the moment the import builds or replaces a page's content: a
    /// failure, or something a person does meanwhile (each hook runs once).
    /// </summary>
    private sealed class HookCodec(IYjsCodec inner) : IYjsCodec
    {
        public bool Fail { get; set; }

        public Func<Task>? WhileReplacing { get; set; }

        public Func<Task>? WhileBuilding { get; set; }

        /// <summary>When set, replacing is refused by the sidecar with this.</summary>
        public YjsRejectedException? Rejection { get; set; }

        /// <summary>How often the import asked for the pages' fingerprints, and for replacements.</summary>
        public int Fingerprints { get; private set; }

        public int Replacements { get; private set; }

        /// <summary>
        /// How often anything asked the codec to compact: the import to size a page, the compactor to merge it, a test to read it.
        /// From the call with this number on (0: never) compacting fails as a sidecar that is down does.
        /// </summary>
        public int Compactions { get; private set; }

        public int UnavailableFromCompaction { get; set; }

        /// <summary>From the call with this number on (0: never) the merged state does not match its replay.</summary>
        public int BrokenFromCompaction { get; set; }

        public Task<YjsDiff> DiffAsync(ReadOnlyMemory<byte> stateVector, IReadOnlyList<byte[]> updates, CancellationToken cancellationToken) =>
            inner.DiffAsync(stateVector, updates, cancellationToken);

        public async Task<YjsCompaction> CompactAsync(IReadOnlyList<byte[]> inputs, CancellationToken cancellationToken)
        {
            var call = ++Compactions;
            if (UnavailableFromCompaction > 0 && call >= UnavailableFromCompaction)
            {
                throw new YjsUnavailableException("the sidecar is down");
            }

            var result = await inner.CompactAsync(inputs, cancellationToken);
            if (BrokenFromCompaction > 0 && call >= BrokenFromCompaction)
            {
                result = result with { ReplayFingerprint = [1, 2, 3] };
            }

            return result;
        }

        public Task<YjsRead> ReadAsync(IReadOnlyList<byte[]> inputs, CancellationToken cancellationToken) =>
            inner.ReadAsync(inputs, cancellationToken);

        public Task<YjsEffects> EffectsAsync(IReadOnlyList<byte[]> before, IReadOnlyList<byte[]> updates, CancellationToken cancellationToken) =>
            inner.EffectsAsync(before, updates, cancellationToken);

        public Task<IReadOnlyList<Guid>> LinksAsync(IReadOnlyList<byte[]> inputs, CancellationToken cancellationToken) =>
            inner.LinksAsync(inputs, cancellationToken);

        public Task<byte[]> FingerprintAsync(IReadOnlyList<byte[]> updates, CancellationToken cancellationToken)
        {
            Fingerprints++;
            return inner.FingerprintAsync(updates, cancellationToken);
        }

        public async Task<byte[]> BuildAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            await RunOnceAsync(() => WhileBuilding, () => WhileBuilding = null);
            return await inner.BuildAsync(content, cancellationToken);
        }

        public async Task<YjsReplacement> ReplaceAsync(IReadOnlyList<byte[]> inputs, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new InvalidOperationException("the sidecar broke");
            }

            if (Rejection is { } rejection)
            {
                throw rejection;
            }

            Replacements++;

            var replacement = await inner.ReplaceAsync(inputs, content, cancellationToken);
            // After the replacement is made from the inputs, as a person's edit that lands while the import works would.
            await RunOnceAsync(() => WhileReplacing, () => WhileReplacing = null);
            return replacement;
        }

        private static async Task RunOnceAsync(Func<Func<Task>?> get, Action clear)
        {
            if (get() is { } hook)
            {
                clear();
                await hook();
            }
        }
    }

    [Fact]
    public async Task A_note_that_is_deleted_for_good_while_the_import_replaces_it_stays_gone_and_is_no_failure()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner));
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        codec!.WhileReplacing = async () =>
        {
            await UseDbAsync(db => db.Pages.Where(p => p.Id == plan.Id).ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)));
            (await Service<Inkpact.Api.Pages.PageDeletion>().EmptyTrashAsync(plan.WorkspaceId, () => new AuditEvent { Type = AuditEventTypes.PagesDeleted }, default)).ShouldBe(1);
        };

        var import = await ImportAsync(Library("Changed in Joplin"));

        (import.State, CountsOf(import).Failed, CountsOf(import).Updated).ShouldBe((ImportStates.Completed, 0, 0));
        (await UseDbAsync(db => db.Pages.CountAsync(p => p.Id == plan.Id))).ShouldBe(0);
        // And at the next one it counts as deleted here.
        CountsOf(await ImportAsync(Library("Changed in Joplin"))).DeletedHere.ShouldBe(1);
    }

    [Fact]
    public async Task A_note_whose_replacement_fails_stays_as_it_was_with_its_base_and_the_next_import_takes_the_change()
    {
        HookCodec? codec = null;
        await StartAsync(inner => codec = new HookCodec(inner));
        await ImportAsync(Library());
        var plan = await PageOfAsync("plan");
        var before = await ItemOfAsync("plan");
        codec!.Fail = true;

        var failed = await ImportAsync(Library("Changed in Joplin"));

        var counts = CountsOf(failed);
        (counts.Failed, counts.Updated).ShouldBe((1, 0));
        EntriesOf(failed).Single().Status.ShouldBe(ReportStatus.Failed);
        (await TextOfAsync(plan.Id)).ShouldBe("Original text");
        var after = await ItemOfAsync("plan");
        (after.ContentHash, after.Base, after.ImportId).ShouldBe((before.ContentHash, before.Base, before.ImportId));

        codec.Fail = false;
        var retried = await ImportAsync(Library("Changed in Joplin"));

        CountsOf(retried).Updated.ShouldBe(1);
        (await TextOfAsync(plan.Id)).ShouldBe("Changed in Joplin");
    }

    // ---- whatever happens, in any order ----------------------------------------------------------------------------------

    private enum Step { EditInJoplin, EditInInkpact, ImportAgain }

    /// <summary>
    /// For any sequence of "edit in Joplin", "edit in Inkpact" and "import again": no edit made in Inkpact is ever gone from
    /// the page, a page nobody edited here has what Joplin has, and the Joplin version of the last import is on the page
    /// (now or once) or in a copy.
    /// </summary>
    [Fact]
    public async Task Whatever_the_order_of_edits_and_imports_no_edit_here_is_lost_and_every_Joplin_version_is_somewhere()
    {
        await StartAsync();
        var run = 0;
        var sequences = Arb.From(Gen.Choose(1, 9).SelectMany(length => Gen.ArrayOf(Gen.Elements(Step.EditInJoplin, Step.EditInInkpact, Step.ImportAgain), length)), _ => []);
        var config = Config.QuickThrowOnFailure.WithMaxTest(15).WithQuietOnSuccess(true);

        Check.One(config, Prop.ForAll(sequences, steps => CheckSequenceAsync(++run, steps).GetAwaiter().GetResult()));
    }

    private async Task<bool> CheckSequenceAsync(int run, Step[] steps)
    {
        var name = $"seq{run}";
        JexBuilder Export(string body) => new JexBuilder().Folder("work").Note(name, "work", body: body, title: name);

        var joplin = "J0";
        await ImportAsync(Export(joplin));
        var page = await PageOfAsync(name);

        // What the page held at some point, and the last text a person gave it.
        var held = new HashSet<string> { "J0" };
        string? mine = null;
        var edits = 0;
        var versions = 0;
        var ok = true;

        foreach (var step in steps)
        {
            switch (step)
            {
                case Step.EditInJoplin:
                    joplin = $"J{++versions}";
                    break;

                case Step.EditInInkpact:
                    mine = $"I{++edits}";
                    await PersonEditsAsync(page.Id, mine);
                    held.Add(mine);
                    break;

                case Step.ImportAgain:
                    var import = await ImportAsync(Export(joplin));
                    ok &= CountsOf(import).Failed == 0;
                    var text = await TextOfAsync(page.Id);
                    held.Add(text);
                    var copies = new List<string>();
                    foreach (var copy in (await PagesAsync()).Where(p => p.ExternalId == null && p.Title == $"{name} (Joplin)"))
                    {
                        copies.Add(await TextOfAsync(copy.Id));
                    }

                    // No edit here is gone: once a person typed, the page is theirs.
                    ok &= mine is null || text == mine;
                    // The Joplin version of this import is on the page now or once, or in a copy.
                    ok &= held.Contains(joplin) || copies.Contains(joplin);
                    // A page nobody edited has what Joplin has.
                    ok &= mine is not null || text == joplin;
                    break;
            }
        }

        return ok;
    }
}
