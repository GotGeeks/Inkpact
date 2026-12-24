using System.Security.Cryptography;
using Inkpact.Api.Attachments;
using Inkpact.Api.Crdt;
using Inkpact.Api.History;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Tests.Import;

/// <summary>An import and the look at the stored files that no page has (run 2.9b).</summary>
public class ImportStoredFilesTests(PostgresFixture postgres) : ReimportHarness(postgres)
{
    private static readonly byte[] Picture = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];
    private static readonly byte[] Other = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 2];

    private static string HashOf(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>An import that runs for a month, in which the first page with a picture was deleted for good before the last one gets it.</summary>
    [Fact]
    public async Task A_file_that_went_during_a_long_import_is_stored_again_for_the_next_note()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        WatchedStore store = null!;
        await StartAsync(time: clock, attachmentStore: inner => store = new WatchedStore(inner));
        var files = Service<StoredFiles>();
        var removed = 0;
        store.BeforeKeep = async hash =>
        {
            if (hash != HashOf(Other))
            {
                return;
            }

            await UseDbAsync(db => db.Attachments.ExecuteDeleteAsync());
            clock.Advance(TimeSpan.FromDays(1));
            await files.RunRoundAsync(default);
            clock.Advance(TimeSpan.FromDays(30));
            removed = (await files.RunRoundAsync(default)).Removed;
        };

        var import = await ImportAsync(new JexBuilder().Folder("f")
            .Note("a", "f", body: $"![x](:/{JexBuilder.Id("picture")})")
            .Note("b", "f", body: $"![x](:/{JexBuilder.Id("other")})")
            .Note("c", "f", body: $"![x](:/{JexBuilder.Id("picture")})")
            .Resource("picture", "picture.png", Picture)
            .Resource("other", "other.png", Other));

        import.State.ShouldBe(ImportStates.Completed);
        removed.ShouldBe(1);
        var last = (await PageOfAsync("c")).Id;
        (await UseDbAsync(db => db.Attachments.SingleAsync(a => a.PageId == last))).Sha256.ShouldBe(HashOf(Picture));
        await using var content = await store.OpenReadAsync(HashOf(Picture), default);
        content.ShouldNotBeNull();
        (await UseDbAsync(db => db.StoredFiles.CountAsync(f => f.UnusedSince == null))).ShouldBe(2);
    }

    /// <summary>The note comes back to a picture that its page still has a row for, and that row goes while the import is at work on the note.</summary>
    [Fact]
    public async Task A_file_of_the_page_that_goes_during_a_re_import_is_stored_again()
    {
        var deleted = 0;
        var armed = false;
        await StartAsync(attachmentStore: inner => new WatchedStore(inner)
        {
            BeforeKeep = async hash =>
            {
                if (armed && hash == HashOf(Other))
                {
                    deleted += await UseDbAsync(db => db.Attachments.Where(a => a.Sha256 == HashOf(Picture)).ExecuteDeleteAsync());
                    armed = false;
                }
            },
        });
        JexBuilder Export(string body) => new JexBuilder().Folder("f")
            .Note("a", "f", body: body)
            .Resource("picture", "picture.png", Picture)
            .Resource("other", "other.png", Other);
        var picture = $"![x](:/{JexBuilder.Id("picture")})";
        await ImportAsync(Export(picture));
        await ImportAsync(Export("nothing"));
        armed = true;

        var import = await ImportAsync(Export($"{picture}\n\n![y](:/{JexBuilder.Id("other")})"));

        (import.State, deleted).ShouldBe((ImportStates.Completed, 1));
        var page = (await PageOfAsync("a")).Id;
        var content = await Service<PageUpdateStore>().LoadAsync(page, default);
        var shown = HistoryRestore.AttachmentIds((await Service<IYjsCodec>().ReadAsync(content.Inputs, default)).Json);
        shown.Count.ShouldBe(2);
        (await UseDbAsync(db => db.Attachments.Where(a => a.PageId == page).Select(a => a.Id).ToListAsync())).Order().ShouldBe(shown.Order());
    }
}
