using System.Text.Json;
using Inkpact.Api.Account;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.History;
using Inkpact.Api.Pages;
using Inkpact.Api.Tests.Compaction;
using Inkpact.Api.Tests.Crdt;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Inkpact.Api.Tests.History;

/// <summary>
/// Who a version names (run 2.7), against real Postgres and the real Yjs sidecar: worked out from the stored updates by a
/// capture, handed on when a version is removed, and never claimed to be everyone when that cannot be known.
/// </summary>
public class HistoryAuthorsTests(PostgresFixture postgres, YjsSidecarFixture yjs)
    : CompactionTestBase(postgres, yjs), IClassFixture<YjsSidecarFixture>
{
    private readonly HistoryOptions _options = new();
    private Guid _maria;
    private Guid _ahmed;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await using var db = CreateContext();
        var maria = new User { Email = "maria@example.com", DisplayName = "Maria", CreatedAt = Start };
        var ahmed = new User { Email = "ahmed@example.com", DisplayName = "Ahmed", CreatedAt = Start };
        db.AddRange(maria, ahmed);
        await db.SaveChangesAsync();
        (_maria, _ahmed) = (maria.Id, ahmed.Id);
    }

    private HistoryCapture Capture(IHistorySnapshotHooks? hooks = null) =>
        new(Factory, new HistorySnapshotBuilder(Factory, Codec, Clock, hooks ?? new NoHistorySnapshotHooks()), _options, Clock,
            NullLogger<HistoryCapture>.Instance);

    private HistoryRetentionJob Retention() => new(Factory, Clock, NullLogger<HistoryRetentionJob>.Instance);

    /// <summary>A page's stream of edits, each one by whom the test says.</summary>
    private sealed class Edits(int seed)
    {
        private int _next;

        public byte[] Next() => EditStreams.Get(40, seed)[_next++];

        /// <summary>The one after the next, which waits for it.</summary>
        public byte[] AfterNext() => EditStreams.Get(40, seed)[_next + 1];
    }

    private async Task WriteAsync(Guid pageId, Edits edits, params Guid?[] authors)
    {
        foreach (var author in authors)
        {
            await Store.AppendAsync(pageId, author, edits.Next(), default);
        }
    }

    /// <summary>Replaces what the page shows with a paragraph, which needs nothing that waits.</summary>
    private async Task WriteSeparateAsync(Guid pageId, Guid? userId, string text)
    {
        var start = await Codec.BuildAsync("{\"type\":\"doc\"}"u8.ToArray(), default);
        var content = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "doc",
            content = new[] { new { type = "paragraph", content = new[] { new { type = "text", text } } } },
        });
        var written = await Codec.ReplaceAsync([start, .. (await Store.LoadAsync(pageId, default)).Inputs], content, default);
        await Store.AppendAsync(pageId, userId, written.Update, default);
    }

    /// <summary>What a client that may edit sends when it opens a page: the page's deletions, all of them, again.</summary>
    private async Task OpenAsync(Guid pageId, Guid? userId)
    {
        var inputs = (await Store.LoadAsync(pageId, default)).Inputs;
        var stateVector = (await Codec.CompactAsync(inputs, default)).StateVector;
        var update = (await Codec.DiffAsync(stateVector, inputs, default)).Update;
        update.Length.ShouldBeGreaterThan(2, "the page has no deletions to send");
        await Store.AppendAsync(pageId, userId, update, default);
    }

    private async Task CaptureAsync(Guid pageId, HistoryCaptureOutcome expected = HistoryCaptureOutcome.Captured)
    {
        (await Capture().CaptureAsync(pageId, default)).ShouldBe(expected);
        Clock.Advance(TimeSpan.FromMinutes(5));
    }

    private async Task RenameAsync(Guid pageId, string title)
    {
        await using var db = CreateContext();
        var tree = new TreeService(db, Clock, NullLogger<TreeService>.Instance);
        (await tree.RenameAsync(pageId, title, null, default, changedBy: _ahmed)).Error.ShouldBeNull();
    }

    private sealed record Named(string Title, string Authors, bool Complete);

    /// <summary>The page's versions, oldest first, with the names of their authors in order.</summary>
    private async Task<List<Named>> NamedAsync(Guid pageId)
    {
        await using var db = CreateContext();
        var names = await db.Users.ToDictionaryAsync(u => u.Id, u => u.DisplayName);
        var authors = (await db.PageVersionAuthors.AsNoTracking().ToListAsync()).ToLookup(a => a.VersionId);
        return (await db.PageVersions.AsNoTracking().Where(v => v.PageId == pageId).OrderBy(v => v.CreatedAt).ThenBy(v => v.Id).ToListAsync())
            .Select(v => new Named(
                v.Title,
                string.Join(", ", authors[v.Id].Select(a => a.IsGuest ? "(guest)" : a.UserId is { } id ? names[id] : "(deleted)").Order(StringComparer.Ordinal)),
                v.AuthorsComplete))
            .ToList();
    }

    // ---- captured from the updates ----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_version_names_whoever_wrote_since_the_one_before_it_each_once()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(1);
        await WriteAsync(pageId, edits, _maria, _maria, _maria);
        await CaptureAsync(pageId);
        await WriteAsync(pageId, edits, _ahmed, _maria, _ahmed);
        await CaptureAsync(pageId);
        await WriteAsync(pageId, edits, _ahmed);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "Maria", true), new("Page", "Ahmed, Maria", true), new("Page", "Ahmed", true)]);
    }

    [Fact]
    public async Task Guests_are_one_author_without_a_name()
    {
        var pageId = await AddPageAsync();
        await WriteAsync(pageId, new Edits(1), null, _maria, null);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "(guest), Maria", true)]);
    }

    [Fact]
    public async Task Updates_that_were_compacted_meanwhile_count_with_those_still_live()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(2);
        await WriteAsync(pageId, edits, _ahmed);
        await CaptureAsync(pageId);
        await WriteAsync(pageId, edits, _maria, _maria);
        (await CreateCompactor().CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);
        await WriteAsync(pageId, edits, [null]);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId))[^1].ShouldBe(new("Page", "(guest), Maria", true));
    }

    [Fact]
    public async Task Who_sent_an_update_that_was_refused_wrote_nothing()
    {
        var pageId = await AddPageAsync();
        await WriteAsync(pageId, new Edits(1), _maria);
        await Store.AppendAsync(pageId, _ahmed, [0xFF, 0xFF, 0xFF, 0xFF], default);
        (await CreateCompactor().CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "Maria", true)]);
    }

    [Fact]
    public async Task Titles_that_waited_give_the_first_version_the_authors_and_the_others_none()
    {
        var pageId = await AddPageAsync();
        await WriteAsync(pageId, new Edits(1), _maria);
        await RenameAsync(pageId, "Second");
        await RenameAsync(pageId, "Third");
        await CaptureAsync(pageId);
        // A rename alone changes no content.
        await RenameAsync(pageId, "Fourth");
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Second", "Maria", true), new("Third", "", true), new("Fourth", "", true)]);
    }

    [Fact]
    public async Task An_edit_stored_during_a_capture_is_its_author_s_in_the_next_version()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(4);
        await WriteAsync(pageId, edits, _maria);
        await Capture(new During(() => WriteAsync(pageId, edits, _ahmed))).CaptureAsync(pageId, default);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "Maria", true), new("Page", "Ahmed", true)]);
    }

    [Fact]
    public async Task What_another_capture_took_after_this_one_looked_is_not_named_again()
    {
        var pageId = await AddPageAsync();
        // Observed with both edits in no version yet; then a capture that had seen the first one only commits.
        var snapshot = new HistorySnapshot(
            pageId, WorkspaceId, "Page", "", 0, Start, [0, 0], [], ContentSeq: 7, Fingerprint: [1], StoredUpdates: 2,
            Uncaptured: new([new(5, _maria, YjsEffect.Added), new(7, _ahmed, YjsEffect.Added)], Known: true, Waited: false));
        var cursor = new PageHistoryState { PageId = pageId, CapturedSeq = 5, CapturedUpdates = 1 };
        await using (var db = CreateContext())
        {
            var version = Version(pageId, "Page", Start);
            db.PageVersions.Add(version);
            await HistoryAuthors.AssignAsync(db, [version], snapshot, cursor, default);
            await db.SaveChangesAsync();
        }

        (await NamedAsync(pageId)).ShouldBe([new("Page", "Ahmed", true)]);
    }

    [Theory]
    [InlineData(YjsEffect.OnlyDeleted, 3, "Ahmed, Maria", true)]
    [InlineData(YjsEffect.OnlyDeleted, 4, "Maria", false)]
    [InlineData(YjsEffect.AddedLater, 3, "Ahmed, Maria", true)]
    [InlineData(YjsEffect.AddedLater, 4, "Maria", false)]
    public async Task What_a_client_can_pass_on_for_another_names_its_sender_only_when_every_update_is_accounted_for(
        YjsEffect effect, long stored, string named, bool complete)
    {
        var pageId = await AddPageAsync();
        var snapshot = new HistorySnapshot(
            pageId, WorkspaceId, "Page", "", 0, Start, [0, 0], [], ContentSeq: 7, Fingerprint: [1], StoredUpdates: stored,
            Uncaptured: new(
                [new(5, _maria, YjsEffect.Added), new(6, _ahmed, effect), new(7, null, YjsEffect.Nothing)],
                Known: true, Waited: false));
        await using (var db = CreateContext())
        {
            var version = Version(pageId, "Page", Start);
            db.PageVersions.Add(version);
            await HistoryAuthors.AssignAsync(db, [version], snapshot, new PageHistoryState { PageId = pageId }, default);
            await db.SaveChangesAsync();
        }

        (await NamedAsync(pageId)).ShouldBe([new("Page", named, complete)]);
    }

    // ---- not sure, and it says so -------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_update_that_committed_late_makes_its_version_incomplete_and_is_not_guessed()
    {
        var pageId = await AddPageAsync();
        await using var slow = CreateContext();
        await using var transaction = await slow.Database.BeginTransactionAsync();
        slow.PageUpdates.Add(new PageUpdate { PageId = pageId, UserId = _ahmed, Data = EditStreams.Get(40, 1)[1], CreatedAt = Start });
        await slow.SaveChangesAsync();
        await Store.AppendAsync(pageId, _maria, EditStreams.Get(40, 1)[0], default);
        await CaptureAsync(pageId);
        await transaction.CommitAsync();
        await CaptureAsync(pageId);

        // Maria's was all there was at the time. The second holds Ahmed's, whose number says it was captured already.
        (await NamedAsync(pageId)).ShouldBe([new("Page", "Maria", true), new("Page", "", false)]);
    }

    [Fact]
    public async Task An_archive_purged_while_history_was_off_leaves_a_version_that_names_nobody_and_says_so()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(5);
        await SetHistoryAsync(false);
        await WriteAsync(pageId, edits, _maria);
        (await CreateCompactor().CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);
        Clock.Advance(Options.ArchiveRetention + TimeSpan.FromDays(1));
        (await CreatePurge().PurgeAsync(default)).ShouldBe(1);
        await WriteAsync(pageId, edits, _ahmed);
        await SetHistoryAsync(true);
        await CaptureAsync(pageId);
        await WriteAsync(pageId, edits, _maria);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "", false), new("Page", "Maria", true)]);
    }

    [Fact]
    public async Task An_edit_that_was_sent_twice_names_nobody_and_leaves_the_next_version_complete()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(1);
        var first = edits.Next();
        await Store.AppendAsync(pageId, _maria, first, default);
        await CaptureAsync(pageId);
        await Store.AppendAsync(pageId, _ahmed, first, default);
        await CaptureAsync(pageId, HistoryCaptureOutcome.Unchanged);
        await WriteAsync(pageId, edits, _maria);
        await CaptureAsync(pageId);
        await WriteAsync(pageId, edits, _maria);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "Maria", true), new("Page", "Maria", true), new("Page", "Maria", true)]);
    }

    [Fact]
    public async Task Who_only_opened_the_page_wrote_nothing_although_their_client_sent_its_deletions_again()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(1);
        await WriteAsync(pageId, edits, [.. Enumerable.Repeat<Guid?>(_maria, 20)]);
        await CaptureAsync(pageId);
        // Alone, and then in the same version as an edit.
        await OpenAsync(pageId, _ahmed);
        await CaptureAsync(pageId, HistoryCaptureOutcome.Unchanged);
        await OpenAsync(pageId, _ahmed);
        await WriteAsync(pageId, edits, _maria, _maria, _maria);
        await OpenAsync(pageId, null);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "Maria", true), new("Page", "Maria", true)]);
    }

    /// <summary>Compacted, the page as it was at the last capture is gone too: nothing is left to compare the updates with.</summary>
    [Theory]
    [InlineData(false, "Maria")]
    [InlineData(true, "")]
    public async Task Who_opened_the_page_is_not_named_for_deletions_whose_sender_is_not_known(bool compacted, string named)
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(1);
        await WriteAsync(pageId, edits, _maria);
        await RenameAsync(pageId, "Kept");
        await CaptureAsync(pageId);
        await WriteAsync(pageId, edits, [.. Enumerable.Repeat<Guid?>(_maria, 20)]);
        await CaptureAsync(pageId);
        // The newest version goes: the deletions it held are new to the one that is left.
        await using (var db = CreateContext())
        {
            await HistoryAuthors.RemoveVersionsAsync(db, db.PageVersions.Where(v => v.Title == "Kept").OrderByDescending(v => v.CreatedAt).Take(1), default);
        }

        await OpenAsync(pageId, _ahmed);
        await WriteAsync(pageId, edits, _maria);
        if (compacted)
        {
            (await CreateCompactor().CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);
            // Not compared with the version that is left either, which is older than the last capture.
            await using var db = CreateContext();
            var content = await Store.LoadAsync(pageId, default);
            (await HistoryAuthors.ReadAsync(db, pageId, content, default)).Before.ShouldBeNull();
        }

        await CaptureAsync(pageId);

        (await NamedAsync(pageId))[^1].ShouldBe(new("Kept", named, false));
    }

    [Fact]
    public async Task An_edit_that_waits_for_another_is_nobody_s_until_it_shows_and_then_makes_the_version_incomplete()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(1);
        var missing = edits.Next();
        await WriteAsync(pageId, edits, _ahmed);
        await WriteSeparateAsync(pageId, _maria, "Separate");
        await CaptureAsync(pageId);
        await Store.AppendAsync(pageId, _maria, missing, default);
        await CaptureAsync(pageId);
        await WriteAsync(pageId, edits, _maria);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "Maria", false), new("Page", "Maria", false), new("Page", "Maria", true)]);
    }

    [Fact]
    public async Task A_page_where_something_waits_for_good_still_names_who_writes_also_when_it_was_compacted_first()
    {
        var pageId = await AddPageAsync();
        await Store.AppendAsync(pageId, _ahmed, new Edits(1).AfterNext(), default);
        await WriteSeparateAsync(pageId, _ahmed, "One");
        await CaptureAsync(pageId);
        await WriteSeparateAsync(pageId, _maria, "Two");
        (await CreateCompactor().CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "Ahmed", false), new("Page", "Maria", false)]);
    }

    [Fact]
    public async Task What_waited_in_a_version_of_before_the_upgrade_makes_the_one_that_shows_it_incomplete()
    {
        var pageId = await AddPageAsync();
        await Store.AppendAsync(pageId, _ahmed, new Edits(1).AfterNext(), default);
        await WriteSeparateAsync(pageId, _maria, "One");
        await CaptureAsync(pageId);
        // As the migration leaves it.
        await using (var db = CreateContext())
        {
            await db.PageHistoryStates.ExecuteUpdateAsync(set => set.SetProperty(s => s.AuthorsMissing, false));
        }

        await Store.AppendAsync(pageId, _maria, new Edits(1).Next(), default);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId))[^1].ShouldBe(new("Page", "Maria", false));
    }

    [Fact]
    public async Task A_version_after_one_that_cannot_be_read_is_made_and_names_nobody_when_that_was_all_there_is()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(1);
        await WriteAsync(pageId, edits, _maria);
        await CaptureAsync(pageId);
        await using (var db = CreateContext())
        {
            await db.PageVersions.ExecuteUpdateAsync(set => set.SetProperty(v => v.State, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }));
        }

        await WriteAsync(pageId, edits, _ahmed);
        // Compacted, so the page as it was at the last version is no longer there to compare with.
        await CreateCompactor().CompactAsync(pageId, default);
        await CaptureAsync(pageId);
        await WriteAsync(pageId, edits, _ahmed);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "Maria", true), new("Page", "", false), new("Page", "Ahmed", true)]);
    }

    [Fact]
    public async Task More_updates_than_can_be_looked_into_name_nobody() =>
        (await HistoryAuthors.WorkOutAsync(Codec, new StoredUncaptured(null, []), [0, 0], [0, 0], default)).Known.ShouldBeFalse();

    // ---- handed on ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Thinning_hands_the_authors_of_a_day_and_then_of_a_week_to_the_version_that_stays()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(6);
        // Monday to Wednesday, two versions a day, each by someone else.
        Clock.GetUtcNow().DayOfWeek.ShouldBe(DayOfWeek.Monday);
        foreach (var (morning, afternoon) in new (Guid?, Guid?)[] { (_maria, _ahmed), (null, _maria), (_ahmed, _ahmed) })
        {
            await WriteAsync(pageId, edits, morning);
            await CaptureAsync(pageId);
            await WriteAsync(pageId, edits, afternoon);
            await CaptureAsync(pageId);
            Clock.Advance(TimeSpan.FromHours(23));
        }

        Clock.Advance(TimeSpan.FromDays(2));
        (await Retention().PruneAsync(WorkspaceId, default)).Deleted.ShouldBe(3);
        (await NamedAsync(pageId)).ShouldBe([new("Page", "Ahmed, Maria", true), new("Page", "(guest), Maria", true), new("Page", "Ahmed", true)]);

        Clock.Advance(TimeSpan.FromDays(40));
        (await Retention().PruneAsync(WorkspaceId, default)).Deleted.ShouldBe(2);
        (await NamedAsync(pageId)).ShouldBe([new("Page", "(guest), Ahmed, Maria", true)]);
    }

    [Fact]
    public async Task Authors_are_handed_on_over_a_batch_border()
    {
        var pageId = await AddPageAsync();
        var count = HistoryRetentionJob.DeleteBatchSize * 2 + 10;
        var day = Start.AddDays(-3);
        await using (var db = CreateContext())
        {
            for (var i = 0; i < count; i++)
            {
                var version = Version(pageId, $"{i}", day.AddSeconds(i));
                db.PageVersions.Add(version);
                // The oldest is Maria's: two batches away from the one that stays.
                version.AuthorsComplete = true;
                db.PageVersionAuthors.Add(new PageVersionAuthor { VersionId = version.Id, UserId = i == 0 ? _maria : _ahmed });
            }

            await db.SaveChangesAsync();
        }

        (await Retention().PruneAsync(WorkspaceId, default)).Deleted.ShouldBe(count - 1);

        (await NamedAsync(pageId)).ShouldBe([new($"{count - 1}", "Ahmed, Maria", true)]);
    }

    [Fact]
    public async Task Authors_pass_a_protected_version_that_is_older_and_stop_at_one_that_is_newer()
    {
        var pageId = await AddPageAsync();
        var day = Start.AddDays(-3);
        await AddAsync(
            (Version(pageId, "Older, protected", day, Start.AddDays(1)), _ahmed, true),
            (Version(pageId, "Goes", day.AddMinutes(1)), _maria, false),
            (Version(pageId, "Newer, protected", day.AddMinutes(2), Start.AddDays(1)), _ahmed, true),
            (Version(pageId, "Stays", day.AddMinutes(3)), null, true));

        (await Retention().PruneAsync(WorkspaceId, default)).Deleted.ShouldBe(1);

        (await NamedAsync(pageId)).ShouldBe(
        [
            new("Older, protected", "Ahmed", true), new("Newer, protected", "Ahmed, Maria", false), new("Stays", "(guest)", true),
        ]);
    }

    [Fact]
    public async Task A_capture_that_makes_room_under_the_cap_hands_the_authors_to_the_page_s_new_version()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(1);
        await WriteAsync(pageId, edits, _maria);
        await CaptureAsync(pageId);
        await WriteAsync(pageId, edits, _ahmed);
        await using (var db = CreateContext())
        {
            // Room for one version of this page and not for two.
            var size = await db.PageVersions.Select(v => v.PayloadBytes).SingleAsync();
            await db.Workspaces.ExecuteUpdateAsync(w => w.SetProperty(x => x.HistoryCapBytes, size + size / 2));
        }

        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "Ahmed, Maria", true)]);
    }

    [Fact]
    public async Task A_page_whose_newest_version_went_does_not_claim_to_name_everyone_in_the_next()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(1);
        await WriteAsync(pageId, edits, _maria);
        await CaptureAsync(pageId);
        Clock.Advance(TimeSpan.FromDays(400));
        (await Retention().PruneAsync(WorkspaceId, default)).Deleted.ShouldBe(1);
        await WriteAsync(pageId, edits, _ahmed);
        await CaptureAsync(pageId);
        await WriteAsync(pageId, edits, _ahmed);
        await CaptureAsync(pageId);

        // The first holds Maria's text too, and nothing says so any more but the page's own note.
        (await NamedAsync(pageId)).ShouldBe([new("Page", "Ahmed", false), new("Page", "Ahmed", true)]);
    }

    [Fact]
    public async Task A_version_from_before_this_run_makes_the_one_that_takes_its_place_incomplete()
    {
        var pageId = await AddPageAsync();
        var day = Start.AddDays(-3);
        await AddAsync((Version(pageId, "Before", day), null, null), (Version(pageId, "After", day.AddMinutes(1)), _maria, true));

        (await Retention().PruneAsync(WorkspaceId, default)).Deleted.ShouldBe(1);

        (await NamedAsync(pageId)).ShouldBe([new("After", "Maria", false)]);
    }

    [Fact]
    public async Task A_deleted_account_leaves_an_author_without_a_name_that_is_handed_on_once()
    {
        var pageId = await AddPageAsync();
        var day = Start.AddDays(-3);
        await AddAsync((Version(pageId, "First", day), _maria, true), (Version(pageId, "Second", day.AddMinutes(1)), _ahmed, true));
        await using (var db = CreateContext())
        {
            await db.Users.Where(u => u.Id == _maria || u.Id == _ahmed).ExecuteDeleteAsync();
        }

        (await NamedAsync(pageId)).ShouldBe([new("First", "(deleted)", true), new("Second", "(deleted)", true)]);
        (await Retention().PruneAsync(WorkspaceId, default)).Deleted.ShouldBe(1);
        (await NamedAsync(pageId)).ShouldBe([new("Second", "(deleted)", true)]);
    }

    /// <summary>What deleting the account does here (run 2.9c), under the history's lock as there.</summary>
    private async Task DeleteAccountAsync(Guid userId)
    {
        await using var db = CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await WorkspaceHistoryLock.TakeAsync(db, WorkspaceId, default);
        await AccountDeletion.MarkNamelessAsync(db, userId, default);
        await db.Users.Where(u => u.Id == userId).ExecuteDeleteAsync();
        await transaction.CommitAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Edits_of_a_deleted_account_that_were_in_no_version_are_not_called_a_guest_s(bool compacted)
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(1);
        await WriteAsync(pageId, edits, _maria);
        await CaptureAsync(pageId);
        await WriteAsync(pageId, edits, _maria, _ahmed);
        if (compacted)
        {
            (await CreateCompactor().CompactAsync(pageId, default)).ShouldBe(Inkpact.Api.Compaction.CompactionResult.Compacted);
        }

        await DeleteAccountAsync(_maria);
        await CaptureAsync(pageId);
        // A guest who writes after that is one.
        await WriteAsync(pageId, edits, (Guid?)null);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "(deleted)", true), new("Page", "Ahmed", false), new("Page", "(guest)", true)]);
    }

    [Fact]
    public async Task A_deleted_account_whose_edits_are_all_in_a_version_leaves_the_next_one_as_it_would_be()
    {
        var pageId = await AddPageAsync();
        var edits = new Edits(1);
        await WriteAsync(pageId, edits, _maria);
        await CaptureAsync(pageId);
        await DeleteAccountAsync(_maria);
        await WriteAsync(pageId, edits, null, _ahmed);
        await CaptureAsync(pageId);

        (await NamedAsync(pageId)).ShouldBe([new("Page", "(deleted)", true), new("Page", "(guest), Ahmed", true)]);
    }

    [Fact]
    public async Task An_account_that_is_deleted_during_a_capture_is_named_as_one()
    {
        var pageId = await AddPageAsync();
        await WriteAsync(pageId, new Edits(1), _maria, null, _ahmed);
        await using (var db = CreateContext())
        {
            db.PageTitleChanges.Add(new PageTitleChange { PageId = pageId, Title = "Page", PageVersion = 1, ChangedAt = Start, ChangedBy = _maria });
            await db.SaveChangesAsync();
        }

        // The updates have been read, with who sent them, and the version is not written yet.
        var snapshot = (await new HistorySnapshotBuilder(Factory, Codec, Clock, new NoHistorySnapshotHooks()).BuildAsync(pageId, default))!;
        await DeleteAccountAsync(_maria);
        await using (var db = CreateContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await WorkspaceHistoryLock.TakeAsync(db, WorkspaceId, default);
            var version = new PageVersion(pageId, snapshot.State, "Page", "", Start, null, PageVersionKind.Automatic);
            db.Add(version);
            await HistoryAuthors.AssignAsync(db, [version], snapshot, await db.PageHistoryStates.SingleAsync(s => s.PageId == pageId), default);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        (await NamedAsync(pageId)).Single().Authors.ShouldBe("(deleted), (guest), Ahmed");
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------

    private static PageVersion Version(Guid pageId, string title, DateTimeOffset at, DateTimeOffset? protectedUntil = null) =>
        new(pageId, [0, 0], title, "", at, null, PageVersionKind.Automatic, protectedUntil);

    /// <summary>Versions with one author each (null: a guest). Complete null: as a version from before run 2.7, with nobody.</summary>
    private async Task AddAsync(params (PageVersion Version, Guid? Author, bool? Complete)[] versions)
    {
        await using var db = CreateContext();
        foreach (var (version, author, complete) in versions)
        {
            version.AuthorsComplete = complete == true;
            db.PageVersions.Add(version);
            if (complete is not null)
            {
                db.PageVersionAuthors.Add(new PageVersionAuthor { VersionId = version.Id, UserId = author, IsGuest = author is null });
            }
        }

        await db.SaveChangesAsync();
    }

    private async Task SetHistoryAsync(bool enabled)
    {
        await using var db = CreateContext();
        await db.Workspaces.ExecuteUpdateAsync(w => w.SetProperty(x => x.HistoryEnabled, enabled));
    }

    private sealed class During(Func<Task> action) : IHistorySnapshotHooks
    {
        private bool _done;

        public async Task AfterMetadataReadAsync(Guid pageId, CancellationToken cancellationToken)
        {
            if (!_done)
            {
                _done = true;
                await action();
            }
        }
    }
}
