using Inkpact.Api.Compaction;
using Inkpact.Api.Tests.Attachments;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Pages;

/// <summary>
/// A page that is deleted for good while something else names a file that was added to it (run 2.9b): the file goes to the page that
/// still needs it, and otherwise with its own page.
/// </summary>
public class PageDeletionFilesTests(PostgresFixture postgres) : FilesInUseHarness(postgres)
{
    private async Task<(Guid Page, Guid File)> PageWithFileAsync()
    {
        var page = await PageAsync();
        var file = await FileAsync(page, externalId: "x", adoptedFrom: Guid.NewGuid());
        await ShowCompactedAsync(page, file);
        return (page, file);
    }

    public enum Named
    {
        Compacted,
        Waiting,
        BeforeTheIndex,
        InVersion,
        InVersionBeforeTheIndex,
    }

    [Theory]
    [InlineData(Named.Compacted)]
    [InlineData(Named.Waiting)]
    [InlineData(Named.BeforeTheIndex)]
    [InlineData(Named.InVersion)]
    [InlineData(Named.InVersionBeforeTheIndex)]
    public async Task A_file_that_another_page_names_becomes_that_pages_file(Named how)
    {
        var (page, file) = await PageWithFileAsync();
        var onlyItsOwn = await FileAsync(page);
        var other = await PageAsync();
        await ShowAsync(other, file);
        if (how is not Named.Waiting)
        {
            await CompactAsync(other);
        }

        if (how is Named.InVersion or Named.InVersionBeforeTheIndex)
        {
            await CaptureAsync(other);
            await ShowCompactedAsync(other);
        }

        if (how is Named.BeforeTheIndex or Named.InVersionBeforeTheIndex)
        {
            await ForgetIndexAsync();
        }

        await DeleteForGoodAsync(page);

        var row = (await RowAsync(file)).ShouldNotBeNull();
        row.PageId.ShouldBe(other);
        // It is not the file of an import there, nor a copy of another one.
        (row.ExternalSourceType, row.ExternalId, row.AdoptedFromId).ShouldBe((null, null, null));
        (await IsThereAsync(onlyItsOwn)).ShouldBeFalse();
        (await LookAsync()).ShouldBe(0);
        (await LookAsync(how is Named.InVersion or Named.InVersionBeforeTheIndex ? 31 : 400)).ShouldBe(0);
    }

    [Fact]
    public async Task It_goes_to_a_page_that_shows_it_now_before_one_whose_version_has_it_and_to_one_in_the_trash_last()
    {
        var (page, file) = await PageWithFileAsync();
        var (trashed, below, versioned, shows) = (await PageAsync(), Guid.Empty, await PageAsync(), await PageAsync());
        below = await PageAsync(trashed);
        await ShowCompactedAsync(trashed, file);
        await ShowCompactedAsync(below, file);
        await ShowCompactedAsync(versioned, file);
        await CaptureAsync(versioned);
        await ShowCompactedAsync(versioned);
        await ShowCompactedAsync(shows, file);
        await TrashAsync(trashed);

        await DeleteForGoodAsync(page);
        (await RowAsync(file))!.PageId.ShouldBe(shows);
        await DeleteForGoodAsync(shows);
        (await RowAsync(file))!.PageId.ShouldBe(versioned);
        await DeleteForGoodAsync(versioned);
        (await RowAsync(file))!.PageId.ShouldBeOneOf(trashed, below);
        await DeleteForGoodAsync(trashed, pages: 2);
        (await IsThereAsync(file)).ShouldBeFalse();
    }

    [Fact]
    public async Task Of_two_pages_that_show_it_the_oldest_gets_it()
    {
        var (page, file) = await PageWithFileAsync();
        var (first, second) = (await PageAsync(), await PageAsync());
        await ShowCompactedAsync(second, file);
        await ShowAsync(first, file);

        await DeleteForGoodAsync(page);

        (await RowAsync(file))!.PageId.ShouldBe(first);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_page_that_goes_as_well_does_not_get_it(bool compacted)
    {
        var notebook = await PageAsync();
        var (one, two, stays) = (await PageAsync(notebook), await PageAsync(notebook), await PageAsync());
        var file = await FileAsync(one);
        await ShowAsync(two, file);
        await ShowAsync(stays, file);
        if (compacted)
        {
            await CompactAsync(two);
            await CompactAsync(stays);
        }

        await TrashAsync(stays);

        await DeleteForGoodAsync(notebook, pages: 3);

        (await RowAsync(file))!.PageId.ShouldBe(stays);
    }

    [Fact]
    public async Task A_file_does_not_go_to_another_workspace()
    {
        var (page, file) = await PageWithFileAsync();
        var elsewhere = await OtherWorkspaceAsync();
        await ShowCompactedAsync(await PageAsync(workspaceId: elsewhere), file);
        await ShowAsync(await PageAsync(workspaceId: elsewhere), file);

        await DeleteForGoodAsync(page);

        (await IsThereAsync(file)).ShouldBeFalse();
    }

    [Fact]
    public async Task What_a_page_gets_while_the_deletion_waits_counts()
    {
        var (page, file) = await PageWithFileAsync();
        var second = await FileAsync(page);
        var (compacted, versioned) = (await PageAsync(), await PageAsync());
        await TrashAsync(page);

        await WhileLockedAsync(
            async () =>
            {
                await DeleteForGoodAsync(page);
                return 0;
            },
            async () =>
            {
                await ShowCompactedAsync(compacted, file);
                await ShowAsync(versioned, second);
                await CaptureAsync(versioned);
                await UseDbAsync(db => db.PageUpdates.Where(u => u.PageId == versioned).ExecuteDeleteAsync());
            });

        (await RowAsync(file))!.PageId.ShouldBe(compacted);
        (await RowAsync(second))!.PageId.ShouldBe(versioned);
    }

    /// <summary>A compaction holds its page and then takes the mark off a file it names, so a deletion must not hold the file while it waits for the page.</summary>
    [Fact]
    public async Task A_deletion_holds_its_pages_before_it_touches_their_files()
    {
        var notebook = await PageAsync();
        var (one, two, stays) = (await PageAsync(notebook), await PageAsync(notebook), await PageAsync());
        var file = await FileAsync(one);
        await ShowCompactedAsync(stays, file);
        await TrashAsync(notebook);
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        await using var compaction = await db.Database.BeginTransactionAsync();
        (await Compactor.HoldPageAsync(db, two, default)).ShouldBeTrue();

        var deleting = Task.Run(() => DeleteForGoodAsync(notebook, pages: 3));
        await UntilSomethingWaitsAsync(deleting);
        await db.Attachments.Where(a => a.Id == file).ExecuteUpdateAsync(set => set.SetProperty(a => a.UnusedSince, (DateTimeOffset?)null));
        await compaction.CommitAsync();
        await deleting.WaitAsync(Patience);

        (await RowAsync(file))!.PageId.ShouldBe(stays);
        Factory.Logs.Entries.ShouldNotContain(e => e.Message.Contains("trying again"));
    }

    [Fact]
    public async Task Both_pages_that_show_a_file_can_go_at_once()
    {
        var notebook = await PageAsync();
        var (one, two) = (await PageAsync(notebook), await PageAsync(notebook));
        var file = await FileAsync(one);
        await ShowCompactedAsync(one, file);
        await ShowCompactedAsync(two, file);

        await DeleteForGoodAsync(notebook, pages: 3);

        (await IsThereAsync(file)).ShouldBeFalse();
        (await UseDbAsync(db => db.PageFiles.CountAsync())).ShouldBe(0);
    }
}
