using Inkpact.Api.Attachments;
using Inkpact.Api.Import;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Tests.Import;

/// <summary>An import into a workspace whose owner has a limit on files (run 2.9c): all of it fits, or nothing is made.</summary>
public sealed class ImportRoomTests(PostgresFixture postgres) : ReimportHarness(postgres)
{
    private static byte[] Bytes(int size, int seed)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private Task StartWithAsync(long quota, Func<IAttachmentStore, IAttachmentStore>? store = null, params (string Name, string Value)[] more) => StartAsync(
        new Dictionary<string, string>(more.Select(m => KeyValuePair.Create(m.Name, m.Value))) { ["Storage:QuotaPerPerson"] = $"{quota}" }, attachmentStore: store);

    private Task SetQuotaAsync(long bytes) => UseDbAsync(db => db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.QuotaBytes, bytes)));

    private Task<long> UsedAsync() => UseDbAsync(db => FileQuota.UsedAsync(db, UserId, default));

    private static string Uses(params string[] names) => string.Join('\n', names.Select(n => $"[{n}](:/{JexBuilder.Id(n)})"));

    /// <summary>Two notes with 600 bytes of files together: one file is used by both, two have the same content, and one is used by none.</summary>
    private static JexBuilder Library() => new JexBuilder()
        .Folder("f")
        .Note("a", "f", body: Uses("one", "two"))
        .Note("b", "f", body: Uses("one", "same"))
        .Resource("one", "one.bin", Bytes(400, 1))
        .Resource("two", "two.bin", Bytes(200, 2))
        .Resource("same", "same.bin", Bytes(200, 2))
        .Resource("unused", "unused.bin", Bytes(5000, 3));

    [Fact]
    public async Task An_import_that_does_not_fit_makes_nothing_and_says_how_much_is_missing_and_fits_after_making_room()
    {
        await StartWithAsync(599);

        var refused = await ImportAsync(Library());

        (refused.State, refused.ErrorCode, CountsOf(refused).MissingBytes).ShouldBe((ImportStates.Failed, "import_no_room", 1));
        (await UseDbAsync(db => db.Pages.CountAsync())).ShouldBe(0);
        (await UseDbAsync(db => db.StoredFiles.CountAsync())).ShouldBe(0);

        await SetQuotaAsync(600);
        var imported = await ImportAsync(Library());

        imported.State.ShouldBe(ImportStates.Completed);
        CountsOf(imported).Notes.ShouldBe(2);
        (await UsedAsync()).ShouldBe(600);
    }

    [Fact]
    public async Task What_is_here_already_needs_no_room()
    {
        await StartWithAsync(600);
        await ImportAsync(Library());
        await SetQuotaAsync(100);

        // Nothing changed; then a note with new text and a new note, both with files that count already.
        (await ImportAsync(Library())).State.ShouldBe(ImportStates.Completed);
        var more = new JexBuilder().Folder("f").Note("a", "f", body: "New text\n" + Uses("two")).Note("c", "f", body: Uses("one"))
            .Resource("one", "one.bin", Bytes(400, 1)).Resource("two", "two.bin", Bytes(200, 2));
        var second = await ImportAsync(more);
        second.State.ShouldBe(ImportStates.Completed);
        (CountsOf(second).Notes, CountsOf(second).Updated, CountsOf(second).Failed).ShouldBe((1, 1, 0));

        // And one with a file that is new.
        var refused = await ImportAsync(new JexBuilder().Folder("f").Note("d", "f", body: Uses("new")).Resource("new", "new.bin", Bytes(10, 9)));
        (refused.ErrorCode, CountsOf(refused).MissingBytes).ShouldBe(("import_no_room", 510));
    }

    /// <summary>The import leaves such a note alone, so the file it has in the export is not going to be added again.</summary>
    [Theory]
    [InlineData("deleted")]
    [InlineData("in the trash")]
    [InlineData("unchanged")]
    [InlineData("another title")]
    public async Task A_note_that_is_left_alone_needs_no_room_for_a_file_that_went(string note)
    {
        await StartWithAsync(600);
        JexBuilder Export(string body, string title = "A") => new JexBuilder().Folder("f").Note("a", "f", body: body + Uses("one"), title: title).Resource("one", "one.bin", Bytes(400, 1));
        await ImportAsync(Export(""));
        var page = await PageOfAsync("a");
        await UseDbAsync(db => db.Attachments.ExecuteDeleteAsync());
        if (note == "deleted")
        {
            await UseDbAsync(db => db.Pages.Where(p => p.Id == page.Id).ExecuteDeleteAsync());
        }
        else if (note == "in the trash")
        {
            await EditPageAsync("a", p => p.DeletedAt = DateTimeOffset.UtcNow);
        }

        await SetQuotaAsync(1);

        (await ImportAsync(Export(note is "unchanged" or "another title" ? "" : "New text\n", note == "another title" ? "B" : "A"))).State.ShouldBe(ImportStates.Completed);
        (await UsedAsync()).ShouldBe(0);
    }

    /// <summary>What is new in a notebook that is in the trash or was deleted here stays out, however deep, and so do its files.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_new_in_a_notebook_that_went_needs_no_room(bool deleted)
    {
        await StartWithAsync(10);
        await ImportAsync(new JexBuilder().Folder("f"));
        if (deleted)
        {
            await UseDbAsync(db => db.Pages.ExecuteDeleteAsync());
        }
        else
        {
            await EditPageAsync("f", p => p.DeletedAt = DateTimeOffset.UtcNow);
        }

        var import = await ImportAsync(new JexBuilder().Folder("f").Folder("deeper", "f").Folder("other")
            .Note("a", "f", body: Uses("one")).Note("b", "deeper", body: Uses("two")).Note("c", "other", body: Uses("small"))
            .Resource("one", "one.bin", Bytes(400, 1)).Resource("two", "two.bin", Bytes(200, 2)).Resource("small", "small.bin", Bytes(10, 3)));

        import.State.ShouldBe(ImportStates.Completed);
        CountsOf(import).Notes.ShouldBe(1);
        (await UsedAsync()).ShouldBe(10);
    }

    [Fact]
    public async Task Nobody_takes_the_room_of_an_import_that_runs()
    {
        var tried = new List<bool>();
        WatchedStore? store = null;
        await StartWithAsync(700, inner => store = new WatchedStore(inner));
        var page = await UseDbAsync(async db =>
        {
            var made = new Page { WorkspaceId = WorkspaceId, Title = "Mine", SortKey = "a0", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            db.Pages.Add(made);
            await db.SaveChangesAsync();
            return made.Id;
        });
        async Task TryAsync(int size)
        {
            try
            {
                await UseScopeAsync<AttachmentService, AttachmentDto?>(files => files.AddAsync(page, UserId, "x", new MemoryStream(Bytes(size, 40 + size))));
                tried.Add(true);
            }
            catch (QuotaReachedException)
            {
                tried.Add(false);
            }
        }

        var first = true;
        store!.BeforeKeep = async _ =>
        {
            if (first)
            {
                first = false;
                await TryAsync(101);
                await TryAsync(100);
            }
        };

        var import = await ImportAsync(Library());

        tried.ShouldBe([false, true]);
        import.State.ShouldBe(ImportStates.Completed);
        (await UsedAsync()).ShouldBe(700);

        // It has ended: what it brought counts on its pages, and only there.
        await UseDbAsync(db => db.Attachments.ExecuteDeleteAsync());
        await TryAsync(700);
        tried[^1].ShouldBeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_note_that_turns_out_too_large_for_a_page_is_kept_as_a_file_only_when_that_fits(bool fits)
    {
        // Few bytes of text and many blocks: that it does not fit in a page is only known once it has been converted.
        var body = string.Concat(Enumerable.Range(0, 400).Select(i => $"- x{i % 10}\n"));
        await StartWithAsync(fits ? body.Length : body.Length - 1, null, ("Import:MaxNoteUpdateBytes", "3000"));

        var import = await ImportAsync(new JexBuilder().Folder("f").Note("big", "f", body: body).Note("small", "f", body: "Text"));

        import.State.ShouldBe(ImportStates.Completed);
        CountsOf(import).Notes.ShouldBe(fits ? 2 : 1);
        CodesOf(import, "big").ShouldBe([fits ? NoteCodes.StoredAsFile : NoteCodes.NoRoom]);
        (await UsedAsync()).ShouldBe(fits ? body.Length : 0);
    }

    [Fact]
    public async Task A_note_with_too_much_text_is_known_to_become_a_file()
    {
        await StartWithAsync(1000, null, ("Import:MaxNoteTextBytes", "2000"));

        var import = await ImportAsync(new JexBuilder().Folder("f").Note("big", "f", body: new string('x', 2001)));

        (import.ErrorCode, CountsOf(import).MissingBytes).ShouldBe(("import_no_room", 1001));
    }

    [Fact]
    public async Task A_file_that_is_too_large_to_be_added_needs_no_room()
    {
        await StartWithAsync(1000, null, ("Attachments:MaxFileSize", "2000"));

        var import = await ImportAsync(new JexBuilder().Folder("f").Note("a", "f", body: Uses("huge")).Resource("huge", "huge.bin", Bytes(2001, 1)));

        import.State.ShouldBe(ImportStates.Completed);
        CodesOf(import, "a").ShouldContain(NoteCodes.ResourceTooLarge);
    }
}
