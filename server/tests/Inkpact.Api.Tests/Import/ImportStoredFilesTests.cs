using System.Security.Cryptography;
using Inkpact.Api.Attachments;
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
}
