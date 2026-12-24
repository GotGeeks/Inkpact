using System.Text;
using Inkpact.Api.Attachments;
using Inkpact.Api.Crdt;
using Inkpact.Api.Tests.Testing;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Tests.Attachments;

/// <summary>Finding the ids in the stored bytes: against bytes made here, and against what the real sidecar makes and reads.</summary>
public class FilesInUseTests(PostgresFixture postgres) : FilesInUseHarness(postgres)
{
    private const string A = "0193f0aa-1111-7abc-8def-0123456789ab";
    private const string B = "0193f0aa-2222-7abc-8def-0123456789ab";

    [Theory]
    [InlineData(A, A)]
    [InlineData("x" + A + "y", A)]
    [InlineData(A + A, A)]
    [InlineData(A + B, A, B)]
    [InlineData("-" + A + "-" + B + "-", A, B)]
    [InlineData("a-b-c--------" + A, A)]
    [InlineData("0193F0AA-1111-7ABC-8DEF-0123456789AB", A)]
    [InlineData("/p/" + A + " und é " + B, A, B)]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("0193f0aa-")]
    [InlineData("0193f0aa-1111-7abc-8def-0123456789a")]
    [InlineData("0193f0aa-1111-7abc-8def-0123456789ag")]
    [InlineData("0193f0aa111-1-7abc-8def-0123456789ab")]
    public void Every_id_that_is_written_out_is_found(string content, params string[] expected) =>
        FilesInUse.IdsIn(Encoding.UTF8.GetBytes(content)).Order().ShouldBe(expected.Select(Guid.Parse).Order());

    [Fact]
    public void States_are_read_many_at_once_but_never_more_than_fit()
    {
        static int[] Sizes(params long[] bytes) => [.. FilesInUse.InBatches(bytes.Select(b => (Guid.NewGuid(), b))).Select(batch => batch.Length)];

        Sizes().ShouldBeEmpty();
        Sizes([.. Enumerable.Repeat(1L, (2 * FilesInUse.StatesAtOnce) + 1)]).ShouldBe([FilesInUse.StatesAtOnce, FilesInUse.StatesAtOnce, 1]);
        Sizes(FilesInUse.BytesAtOnce, 0, 1, FilesInUse.BytesAtOnce - 1, 1, FilesInUse.BytesAtOnce + 1, 1).ShouldBe([2, 2, 1, 1, 1]);
    }

    [Fact]
    public async Task The_index_has_what_the_page_shows_after_every_compaction()
    {
        var random = new Random(29);
        var page = await PageAsync();
        var files = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            files.Add(await FileAsync(page));
        }

        for (var step = 0; step < 25; step++)
        {
            for (var edits = random.Next(1, 4); edits > 0; edits--)
            {
                await ShowAsync(page, [.. files.Where(_ => random.Next(2) == 0)]);
            }

            await CompactAsync(page);
            (await IndexedAsync(page)).ShouldBe((await ShownAsync(page)).Order());
            (await UseDbAsync(db => db.PageSnapshots.SingleAsync())).FilesRead.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task What_waits_for_an_update_that_is_not_there_counts_and_what_is_no_file_does_not()
    {
        var page = await PageAsync();
        var file = await FileAsync(page);
        var other = await FileAsync(page);
        await ShowAsync(page, file);
        var store = Service<Api.Sync.PageUpdateStore>();
        var first = await store.LoadAsync(page, default);
        await ShowAsync(page, file, other);
        var second = (await store.LoadAsync(page, default)).Updates[^1];
        first.Updates.Count.ShouldBe(1);

        // A page that only has the second of the two updates shows nothing, and has the picture once the first one comes.
        var late = await PageAsync();
        await store.AppendAsync(late, UserId, second, default);
        await CompactAsync(late);
        (await ShownAsync(late)).ShouldBeEmpty();
        (await IndexedAsync(late)).ShouldContain(other);

        // Its own id is no file, nor is one that nobody has.
        await ShowCompactedAsync(page, file, page, Guid.NewGuid());
        (await IndexedAsync(page)).ShouldBe([file]);
        (await Service<IYjsCodec>().LinksAsync([second], default)).ShouldBeEmpty();
    }
}
