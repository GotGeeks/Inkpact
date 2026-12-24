using Inkpact.Api.Attachments;
using Inkpact.Api.History;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Inkpact.Api.Tests.Attachments;

/// <summary>
/// Which files a page loses because it does not use them (run 2.9b): only what no page has named for the time that is set and no
/// version can bring back, and never what someone is putting back at that moment.
/// </summary>
public class UnusedAttachmentsTests(PostgresFixture postgres) : FilesInUseHarness(postgres)
{
    /// <summary>A file that the page showed and has not since a look, which marked it.</summary>
    private async Task<(Guid Page, Guid File)> TakenOutAsync()
    {
        var page = await PageAsync();
        var file = await FileAsync(page);
        await ShowCompactedAsync(page, file);
        await ShowCompactedAsync(page);
        (await LookAsync()).ShouldBe(0);
        (await RowAsync(file))!.UnusedSince.ShouldNotBeNull();
        return (page, file);
    }

    private UnusedAttachments With(int keep) => new(
        Service<IDbContextFactory<InkpactDbContext>>(), new AttachmentOptions { KeepUnusedDays = keep }, Clock, NullLogger<UnusedAttachments>.Instance);

    // ---- when it goes -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_picture_that_was_taken_out_goes_thirty_days_after_the_look_that_found_it()
    {
        var page = await PageAsync();
        var (file, kept) = (await FileAsync(page), await FileAsync(page));
        await ShowCompactedAsync(page, file, kept);
        (await LookAsync(100)).ShouldBe(0);
        await ShowCompactedAsync(page, kept);

        (await LookAsync()).ShouldBe(0);
        (await LookAsync(29.9)).ShouldBe(0);
        (await IsThereAsync(file)).ShouldBeTrue();
        (await LookAsync(0.1)).ShouldBe(1);

        (await IsThereAsync(file)).ShouldBeFalse();
        (await RowAsync(kept))!.UnusedSince.ShouldBeNull();
        (await LookAsync(100)).ShouldBe(0);
        (await IsThereAsync(kept)).ShouldBeTrue();
    }

    [Fact]
    public async Task An_upload_that_never_got_into_the_text_goes_too()
    {
        var file = await FileAsync(await PageAsync());

        (await LookAsync()).ShouldBe(0);
        (await LookAsync(30)).ShouldBe(1);

        (await IsThereAsync(file)).ShouldBeFalse();
    }

    [Fact]
    public async Task Nothing_goes_when_the_setting_is_zero()
    {
        var (_, file) = await TakenOutAsync();
        Clock.Advance(TimeSpan.FromDays(400));

        (await With(keep: 0).RunRoundAsync(default)).ShouldBe(0);
        (await IsThereAsync(file)).ShouldBeTrue();
        (await With(keep: 1).RunRoundAsync(default)).ShouldBe(1);
    }

    // ---- who still uses it --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_that_only_another_page_shows_stays(bool inAnotherWorkspace)
    {
        var (_, file) = await TakenOutAsync();
        await ShowCompactedAsync(await PageAsync(workspaceId: inAnotherWorkspace ? await OtherWorkspaceAsync() : null), file);

        (await LookAsync(30)).ShouldBe(0);

        (await RowAsync(file))!.UnusedSince.ShouldBeNull();
    }

    [Fact]
    public async Task A_file_that_only_a_version_has_stays_until_that_version_goes()
    {
        var page = await PageAsync();
        var file = await FileAsync(page);
        await ShowCompactedAsync(page, file);
        await CaptureAsync(page);
        await ShowCompactedAsync(page);

        (await LookAsync()).ShouldBe(0);
        (await LookAsync(200)).ShouldBe(0);
        (await IsThereAsync(file)).ShouldBeTrue();
        await UseDbAsync(db => db.PageVersions.ExecuteDeleteAsync());

        (await LookAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task A_picture_that_is_put_back_stays_also_before_the_page_is_compacted_and_gets_the_full_time_again()
    {
        var (page, file) = await TakenOutAsync();
        Clock.Advance(TimeSpan.FromDays(30));
        await ShowAsync(page, file);
        (await LookAsync()).ShouldBe(0);
        (await IsThereAsync(file)).ShouldBeTrue();

        await CompactAsync(page);
        (await RowAsync(file))!.UnusedSince.ShouldBeNull();
        await ShowCompactedAsync(page);

        (await LookAsync()).ShouldBe(0);
        (await LookAsync(29)).ShouldBe(0);
        (await LookAsync(1)).ShouldBe(1);
    }

    [Fact]
    public async Task A_picture_that_was_put_back_and_taken_out_again_before_a_compaction_gets_the_full_time_too()
    {
        var (page, file) = await TakenOutAsync();
        Clock.Advance(TimeSpan.FromDays(30));
        await ShowAsync(page, file);
        await ShowAsync(page);
        await CompactAsync(page);
        (await IndexedAsync(page)).ShouldBeEmpty();

        (await LookAsync()).ShouldBe(0);
        (await LookAsync(30)).ShouldBe(1);
    }

    [Fact]
    public async Task A_mark_that_was_set_during_a_compaction_goes_at_the_next_look()
    {
        var page = await PageAsync();
        var file = await FileAsync(page);
        await ShowCompactedAsync(page, file);
        await UseDbAsync(db => db.Attachments.ExecuteUpdateAsync(set => set.SetProperty(a => a.UnusedSince, Clock.GetUtcNow().AddDays(-90))));

        (await LookAsync()).ShouldBe(0);

        (await RowAsync(file))!.UnusedSince.ShouldBeNull();
    }

    // ---- what was there before, and what cannot be read --------------------------------------------------------------------

    [Fact]
    public async Task Pages_and_versions_from_before_the_index_are_read_first()
    {
        var page = await PageAsync();
        var (shown, inVersion, unused) = (await FileAsync(page), await FileAsync(page), await FileAsync(page));
        await ShowCompactedAsync(page, shown, inVersion);
        await CaptureAsync(page);
        await ShowCompactedAsync(page, shown);
        await ForgetIndexAsync();

        (await LookAsync()).ShouldBe(0);
        (await LookAsync(30)).ShouldBe(1);

        (await IndexedAsync(page)).ShouldBe([shown]);
        (await IsThereAsync(inVersion)).ShouldBeTrue();
        (await IsThereAsync(unused)).ShouldBeFalse();
    }

    [Fact]
    public async Task What_the_sidecar_cannot_read_keeps_the_files_it_names()
    {
        var page = await PageAsync();
        var (inSnapshot, inUpdate) = (await FileAsync(page), await FileAsync(page));
        byte[] Broken(Guid file) => [0xFF, 0xFF, .. System.Text.Encoding.UTF8.GetBytes(file.ToString()), 0xFF];
        await UseDbAsync(async db =>
        {
            db.PageSnapshots.Add(new PageSnapshot { PageId = page, State = Broken(inSnapshot), StateVector = [0], UpdatedAt = Clock.GetUtcNow() });
            await db.SaveChangesAsync();
            return 0;
        });
        await Service<PageUpdateStore>().AppendAsync(page, UserId, Broken(inUpdate), default);

        (await LookAsync()).ShouldBe(0);
        (await LookAsync(400)).ShouldBe(0);

        (await IsThereAsync(inSnapshot)).ShouldBeTrue();
        (await IsThereAsync(inUpdate)).ShouldBeTrue();
    }

    [Fact]
    public async Task Nothing_goes_while_a_page_or_a_version_could_not_be_looked_at()
    {
        var (_, file) = await TakenOutAsync();
        var page = await PageAsync();
        await ShowCompactedAsync(page, file);
        await CaptureAsync(page);
        await ShowCompactedAsync(page);
        await UseDbAsync(db => db.Attachments.ExecuteUpdateAsync(set => set.SetProperty(a => a.UnusedSince, Clock.GetUtcNow())));
        await UseDbAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE page_version_files ADD CONSTRAINT nothing CHECK (false)"));

        await Should.ThrowAsync<DbUpdateException>(() => LookAsync(30));
        (await IsThereAsync(file)).ShouldBeTrue();

        // What was half done is not taken for done.
        await UseDbAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE page_version_files DROP CONSTRAINT nothing"));
        (await LookAsync()).ShouldBe(0);
        (await IsThereAsync(file)).ShouldBeTrue();
    }

    // ---- at the same moment -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task What_is_put_back_while_the_look_waits_for_the_workspace_stays()
    {
        var (page, file) = await TakenOutAsync();
        var (compacted, inUpdate, inVersion) = (await FileAsync(page), await FileAsync(page), await FileAsync(page));
        (await LookAsync()).ShouldBe(0);
        var (one, two, three) = (await PageAsync(), await PageAsync(), await PageAsync());
        var (onlyInIndex, pasted) = (await FileAsync(page), await FileAsync(page));
        await LookAsync();

        var removed = await WhileLockedAsync(() => LookAsync(30), async () =>
        {
            await AdoptAsync(page, pasted);
            await UseDbAsync(async db =>
            {
                db.PageFiles.Add(new PageFile { PageId = one, AttachmentId = onlyInIndex });
                return await db.SaveChangesAsync();
            });
            await ShowCompactedAsync(two, compacted);
            await ShowAsync(two, inUpdate);
            await ShowAsync(three, inVersion);
            await CaptureAsync(three);
            // Only the version still has it, and the mark is as old as it was.
            await UseDbAsync(db => db.PageUpdates.Where(u => u.PageId == three).ExecuteDeleteAsync());
        });

        removed.ShouldBe(1);
        (await IsThereAsync(file)).ShouldBeFalse();
        (await IsThereAsync(compacted)).ShouldBeTrue();
        (await IsThereAsync(inUpdate)).ShouldBeTrue();
        (await IsThereAsync(inVersion)).ShouldBeTrue();
        (await IsThereAsync(onlyInIndex)).ShouldBeTrue();
        (await IsThereAsync(pasted)).ShouldBeTrue();
    }

    /// <summary>As a compaction does: whoever has the page can still get to its snapshot.</summary>
    [Fact]
    public async Task Reading_a_snapshot_takes_the_page_first()
    {
        var page = await PageAsync();
        await ShowCompactedAsync(page, await FileAsync(page));
        await ForgetIndexAsync();
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM pages WHERE id = {page} FOR UPDATE");

        var looking = Task.Run(() => LookAsync());
        await UntilSomethingWaitsAsync(looking);
        await db.PageSnapshots.Where(s => s.PageId == page).ExecuteDeleteAsync();
        await transaction.CommitAsync();

        (await looking.WaitAsync(Patience)).ShouldBe(0);
    }

    /// <summary>The retention removes versions under the history's lock, many at once: reading them at that moment waits for it.</summary>
    [Fact]
    public async Task Reading_versions_waits_for_the_history()
    {
        var page = await PageAsync();
        await ShowCompactedAsync(page, await FileAsync(page));
        await CaptureAsync(page);
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await WorkspaceHistoryLock.TakeAsync(db, WorkspaceId, default);

        var looking = Task.Run(() => LookAsync());
        await UntilSomethingWaitsAsync(looking);
        await db.PageVersions.ExecuteDeleteAsync();
        await transaction.CommitAsync();

        (await looking.WaitAsync(Patience)).ShouldBe(0);
        (await UseDbAsync(database => database.PageVersionFiles.CountAsync())).ShouldBe(0);
    }

    /// <summary>The log is read once without a lock, and then only what was written since.</summary>
    [Fact]
    public async Task What_two_workspaces_put_back_while_the_look_is_at_the_first_stays()
    {
        var elsewhere = await OtherWorkspaceAsync();
        var (page, other) = (await PageAsync(), await PageAsync(workspaceId: elsewhere));
        var files = new[] { await FileAsync(page), await FileAsync(other), await FileAsync(page), await FileAsync(other) };
        await LookAsync();

        var removed = await WhileLockedAsync(() => LookAsync(30), () => ShowAsync(page, files[0], files[1]));

        // The other workspace can have had its turn before this one was locked.
        removed.ShouldBeInRange(2, 3);
        (await IsThereAsync(files[0])).ShouldBeTrue();
        (await IsThereAsync(files[2])).ShouldBeFalse();
        (await IsThereAsync(files[3])).ShouldBeFalse();
    }

    [Fact]
    public async Task A_file_that_is_pasted_into_its_own_page_gets_the_full_time_again()
    {
        var (page, file) = await TakenOutAsync();
        var copy = await FileAsync(page, adoptedFrom: Guid.NewGuid());
        await LookAsync();
        var source = (await RowAsync(copy))!.AdoptedFromId!.Value;
        await UseDbAsync(async db =>
        {
            // The page it came from, which is still there.
            db.Attachments.Add(new Attachment { Id = source, PageId = await PageAsync(), FileName = "p", ContentType = "image/png", Sha256 = new string('a', 64), Size = 3, CreatedAt = Clock.GetUtcNow() });
            return await db.SaveChangesAsync();
        });
        Clock.Advance(TimeSpan.FromDays(30));

        var answer = await AdoptAsync(page, file, source);

        answer.ShouldBe(new Dictionary<Guid, Guid> { [file] = file, [source] = copy }, ignoreOrder: true);
        (await LookAsync()).ShouldBe(0);
        (await IsThereAsync(file)).ShouldBeTrue();
        (await IsThereAsync(copy)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_paste_of_a_file_that_goes_at_that_moment_does_not_get_it()
    {
        var (page, file) = await TakenOutAsync();
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Attachments.Where(a => a.Id == file).ExecuteDeleteAsync();

        var pasting = Task.Run(() => AdoptAsync(page, file));
        await UntilSomethingWaitsAsync(pasting);
        await transaction.CommitAsync();

        (await pasting.WaitAsync(Patience)).ShouldBeEmpty();
    }

    private async Task<IReadOnlyDictionary<Guid, Guid>> AdoptAsync(Guid page, params Guid[] files)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<AttachmentService>().AdoptAsync(page, UserId, files)).Ids;
    }

    [Fact]
    public async Task A_workspace_that_fails_does_not_keep_another_from_its_look()
    {
        var (_, file) = await TakenOutAsync();
        var other = await FileAsync(await PageAsync(workspaceId: await OtherWorkspaceAsync()));
        await LookAsync();
        await UseDbAsync(db => db.Attachments.Where(a => a.Id == file).ExecuteUpdateAsync(set => set.SetProperty(a => a.FileName, "refused")));
        await UseDbAsync(db => db.Database.ExecuteSqlRawAsync(
            """
            CREATE FUNCTION refuse() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'no'; END $$;
            CREATE TRIGGER refuse BEFORE DELETE ON attachments FOR EACH ROW WHEN (OLD.file_name = 'refused') EXECUTE FUNCTION refuse()
            """));

        (await LookAsync(30)).ShouldBe(1);

        (await IsThereAsync(file)).ShouldBeTrue();
        (await IsThereAsync(other)).ShouldBeFalse();
    }

    // ---- everything together ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Pages that show, lose and copy each other's pictures, get versions, lose them, are compacted or not and are deleted for good,
    /// with the days going by. Whatever a page or a version of the workspace names has its row, at every step; and once nothing
    /// happens any more, only that is left.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Nothing_that_is_named_ever_goes_and_nothing_else_stays(int seed)
    {
        var random = new Random(seed);
        var pages = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            pages.Add(await PageAsync());
        }

        async Task<HashSet<Guid>> NamedAsync()
        {
            var named = new HashSet<Guid>();
            foreach (var page in pages)
            {
                named.UnionWith(await ShownAsync(page));
            }

            foreach (var state in await UseDbAsync(db => db.PageVersions.Select(v => v.State).ToListAsync()))
            {
                named.UnionWith(FilesInUse.IdsIn(state));
            }

            return named;
        }

        Task<HashSet<Guid>> ThereAsync() => UseDbAsync(db => db.Attachments.Select(a => a.Id).ToHashSetAsync());
        var (gone, moved) = (0, 0);
        for (var step = 0; step < 120; step++)
        {
            var page = pages[random.Next(pages.Count)];
            var there = await ThereAsync();
            switch (random.Next(12))
            {
                case 0 or 1:
                    await FileAsync(page);
                    break;
                case 2 or 3 or 4:
                    // As a person does it: what the page showed, or a paste from anywhere.
                    await ShowAsync(page, [.. there.Where(_ => random.Next(4) == 0)]);
                    break;
                case 5 or 6:
                    await Service<Api.Compaction.Compactor>().CompactAsync(page, default);
                    break;
                case 7:
                    await Service<Api.History.HistoryCapture>().CaptureAsync(page, default);
                    break;
                case 8:
                    await UseDbAsync(db => db.PageVersions.Where(v => v.CreatedAt < Clock.GetUtcNow().AddDays(-40)).ExecuteDeleteAsync());
                    break;
                case 9:
                    var owned = await UseDbAsync(db => db.Attachments.Where(a => a.PageId == page).Select(a => a.Id).ToListAsync());
                    pages.Remove(page);
                    await DeleteForGoodAsync(page);
                    moved += owned.Intersect(await ThereAsync()).Count();
                    pages.Add(await PageAsync());
                    break;
                default:
                    gone += await LookAsync(random.Next(1, 20));
                    break;
            }

            (await NamedAsync()).Except(await ThereAsync()).ShouldBeEmpty($"step {step}");
        }

        gone.ShouldBeGreaterThan(0);
        moved.ShouldBeGreaterThan(0);
        foreach (var page in pages)
        {
            await Service<Api.Compaction.Compactor>().CompactAsync(page, default);
        }

        await LookAsync();
        await LookAsync(30);
        (await ThereAsync()).Order().ShouldBe((await NamedAsync()).Order());
    }
}
