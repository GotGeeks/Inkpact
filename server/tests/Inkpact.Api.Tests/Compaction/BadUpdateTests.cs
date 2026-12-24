using FsCheck;
using FsCheck.Fluent;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.Tests.Crdt;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Inkpact.Api.Tests.Compaction;

/// <summary>
/// Bytes that are not a Yjs update (run 2.2b). Compaction sets such a row aside in the archive, marked as refused, and folds the
/// rest; it never lets one row break a page for good. The snapshot is the server's own output, so a snapshot that does not apply
/// is still a failure.
/// </summary>
public class BadUpdateTests(PostgresFixture postgres, YjsSidecarFixture yjs) : CompactionTestBase(postgres, yjs), IClassFixture<YjsSidecarFixture>
{
    private static readonly byte[] Bad = [0xFF, 0xFF, 0xFF, 0xFF];

    private static IReadOnlyList<byte[]> Stream(int edits = 30) => EditStreams.Get(edits, 1);

    /// <summary>A page whose log is the good updates in order, with a bad one put in before each position in <paramref name="badBefore"/>.</summary>
    private async Task<Guid> PageWithBadAsync(IReadOnlyList<byte[]> good, params int[] badBefore)
    {
        var pageId = await AddPageAsync();
        for (var i = 0; i <= good.Count; i++)
        {
            foreach (var _ in badBefore.Where(position => position == i))
            {
                await Store.AppendAsync(pageId, UserId, Bad, default);
            }

            if (i < good.Count)
            {
                await Store.AppendAsync(pageId, UserId, good[i], default);
            }
        }

        return pageId;
    }

    private async Task<List<ArchivedPageUpdate>> RefusedAsync(Guid pageId)
    {
        await using var db = CreateContext();
        return await db.ArchivedPageUpdates.AsNoTracking().Where(a => a.PageId == pageId && a.RefusedAt != null).OrderBy(a => a.Seq).ToListAsync();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(30)]
    public async Task A_bad_update_is_set_aside_and_the_rest_is_folded(int position)
    {
        var good = Stream();
        var pageId = await PageWithBadAsync(good, position);

        var result = await CreateCompactor().CompactAsync(pageId, default);

        result.ShouldBe(CompactionResult.Compacted);
        var stored = await ReadStoredAsync(pageId);
        stored.LiveSeqs.ShouldBeEmpty();
        stored.Snapshot.ShouldNotBeNull();
        stored.Snapshot.UpdateCount.ShouldBe(good.Count);
        stored.Snapshot.HistoryComplete.ShouldBeTrue();
        stored.ArchivedSeqs.Length.ShouldBe(good.Count + 1);
        (await StoredFingerprintAsync(pageId)).ShouldBe(await Codec.FingerprintAsync(good, default));
        stored.Text.ShouldBe((await Codec.CompactAsync(good, default)).Text.Replace("\0", ""));

        var refused = (await RefusedAsync(pageId)).ShouldHaveSingleItem();
        refused.Data.ShouldBe(Bad);
        refused.UserId.ShouldBe(UserId);
        refused.RefusedAt.ShouldBe(Start);
    }

    [Fact]
    public async Task Setting_it_aside_writes_an_audit_row_and_a_warning_with_ids_and_counts_only()
    {
        var pageId = await PageWithBadAsync(Stream(5), 2);

        await CreateCompactor().CompactAsync(pageId, default);

        await using var db = CreateContext();
        var audit = await db.AuditEvents.AsNoTracking().Where(e => e.Type == AuditEventTypes.UpdateRefused).ToListAsync();
        var row = audit.ShouldHaveSingleItem();
        (row.UserId, row.PageId, row.WorkspaceId).ShouldBe((UserId, pageId, WorkspaceId));
        row.OccurredAt.ShouldBe(Start);
        row.Email.ShouldBeNull();

        var warning = CompactorLog.Entries.Where(e => e.Level == LogLevel.Warning).ShouldHaveSingleItem();
        warning.Message.ShouldContain(pageId.ToString());
        warning.Message.ShouldContain("4 bytes");
    }

    [Fact]
    public async Task Several_bad_updates_are_each_set_aside()
    {
        var good = Stream();
        var pageId = await PageWithBadAsync(good, 0, 7, 7, 30);

        (await CreateCompactor().CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);

        (await RefusedAsync(pageId)).Count.ShouldBe(4);
        (await ReadStoredAsync(pageId)).LiveSeqs.ShouldBeEmpty();
        (await StoredFingerprintAsync(pageId)).ShouldBe(await Codec.FingerprintAsync(good, default));
        await using var db = CreateContext();
        (await db.AuditEvents.CountAsync(e => e.Type == AuditEventTypes.UpdateRefused)).ShouldBe(4);
    }

    [Fact]
    public async Task A_page_of_nothing_but_bad_updates_ends_up_with_an_empty_log_and_no_snapshot()
    {
        var pageId = await PageWithBadAsync([], 0, 0, 0);
        var compactor = CreateCompactor();

        (await compactor.CompactAsync(pageId, default)).ShouldBe(CompactionResult.Refused);

        var stored = await ReadStoredAsync(pageId);
        stored.LiveSeqs.ShouldBeEmpty();
        stored.Snapshot.ShouldBeNull();
        (await RefusedAsync(pageId)).Count.ShouldBe(3);

        // Nothing is left to do, and it stays that way.
        var before = stored.Summary;
        (await compactor.CompactAsync(pageId, default)).ShouldBe(CompactionResult.NothingToDo);
        (await ReadStoredAsync(pageId)).Summary.ShouldBe(before);
    }

    /// <summary>The update is read with who sent it, and set aside a while later (run 2.9c).</summary>
    [Fact]
    public async Task A_bad_update_of_an_account_that_was_just_deleted_is_nobody_s()
    {
        var pageId = await AddPageAsync();
        await using var db = CreateContext();
        var robin = new User { Email = "robin@example.com", DisplayName = "Robin", CreatedAt = Start };
        db.Add(robin);
        await db.SaveChangesAsync();
        await Store.AppendAsync(pageId, robin.Id, [7, 7, 7], default);
        Hooks.OnStage = stage => stage == CompactionStage.Read ? db.Users.Where(u => u.Id == robin.Id).ExecuteDeleteAsync() : Task.CompletedTask;

        (await CreateCompactor().CompactAsync(pageId, default)).ShouldBe(CompactionResult.Refused);

        (await db.ArchivedPageUpdates.SingleAsync(u => u.PageId == pageId)).UserId.ShouldBeNull();
        (await db.AuditEvents.SingleAsync(e => e.Type == AuditEventTypes.UpdateRefused)).UserId.ShouldBeNull();
    }

    [Fact]
    public async Task Compacting_again_after_a_refusal_changes_nothing()
    {
        var pageId = await PageWithBadAsync(Stream(), 5);
        var compactor = CreateCompactor();
        (await compactor.CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);
        var before = (await ReadStoredAsync(pageId)).Summary;

        (await compactor.CompactAsync(pageId, default)).ShouldBe(CompactionResult.NothingToDo);

        (await ReadStoredAsync(pageId)).Summary.ShouldBe(before);
        (await RefusedAsync(pageId)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_snapshot_that_does_not_apply_is_a_failure_and_the_page_stays_as_it_was()
    {
        // The snapshot is the server's own output: a bad one is a bug, and no update is blamed for it.
        var pageId = await PageWithBadAsync(Stream(5), 2);
        await using (var db = CreateContext())
        {
            db.PageSnapshots.Add(new PageSnapshot { PageId = pageId, State = Bad, StateVector = [], Watermark = 0, Version = 1, UpdatedAt = Start });
            await db.SaveChangesAsync();
        }

        var before = (await ReadStoredAsync(pageId)).Summary;

        (await CreateCompactor().CompactAsync(pageId, default)).ShouldBe(CompactionResult.Failed);

        (await ReadStoredAsync(pageId)).Summary.ShouldBe(before);
        (await RefusedAsync(pageId)).ShouldBeEmpty();
        CompactorLog.Entries.ShouldContain(e => e.Level == LogLevel.Error && e.Message.Contains(pageId.ToString()));
    }

    [Fact]
    public async Task The_check_against_the_whole_history_leaves_a_refused_update_out()
    {
        Options.FullHistoryEvery = 1;
        var good = Stream(30);
        var pageId = await PageWithBadAsync(good.Take(15).ToList());
        var compactor = CreateCompactor();
        (await compactor.CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);
        await Store.AppendAsync(pageId, UserId, Bad, default);
        await AppendAsync(pageId, good.Skip(15));

        // The page's archive now holds the first fifteen; the check replays them and the new batch, and has no bad row to meet.
        (await compactor.CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);

        (await StoredFingerprintAsync(pageId)).ShouldBe(await Codec.FingerprintAsync(good, default));
        (await ReadStoredAsync(pageId)).Snapshot!.Version.ShouldBe(2);
    }

    [Fact]
    public async Task Many_bad_updates_are_named_by_one_replay_and_set_aside_in_one_transaction()
    {
        var good = Stream(5);
        var pageId = await PageWithBadAsync(good, 0, 1, 2, 3, 4, 5);
        var codec = new RecordingCodec(Codec);

        (await CreateCompactor(codec).CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);

        (await RefusedAsync(pageId)).Count.ShouldBe(6);
        (await StoredFingerprintAsync(pageId)).ShouldBe(await Codec.FingerprintAsync(good, default));
        // One replay that finds all six, one that folds the rest.
        codec.Compactions.ShouldBe(2);
    }

    [Fact]
    public async Task A_compaction_that_goes_wrong_after_a_refusal_keeps_the_refusal()
    {
        // The refusal is a transaction of its own: a crash in the compaction that follows rolls back that one, not the row set aside.
        var good = Stream(5);
        var pageId = await PageWithBadAsync(good, 2);
        var calls = 0;
        Hooks.OnStage = stage => stage == CompactionStage.Merged && ++calls == 1 ? throw new SimulatedCrash(stage) : Task.CompletedTask;

        await Should.ThrowAsync<SimulatedCrash>(() => CreateCompactor().CompactAsync(pageId, default));

        (await RefusedAsync(pageId)).Count.ShouldBe(1);
        var stored = await ReadStoredAsync(pageId);
        stored.Snapshot.ShouldBeNull();
        stored.LiveSeqs.Length.ShouldBe(good.Count);

        Hooks.OnStage = null;
        (await CreateCompactor().CompactAsync(pageId, default)).ShouldBe(CompactionResult.Compacted);
        (await RefusedAsync(pageId)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_purge_keeps_a_refused_update_and_leaves_the_history_flag_alone()
    {
        var good = Stream(5);
        var pageId = await PageWithBadAsync(good, 2);
        await CreateCompactor().CompactAsync(pageId, default);
        Clock.Advance(Options.ArchiveRetention + TimeSpan.FromDays(1));

        var purged = await CreatePurge().PurgeAsync(default);

        // The good updates go, the refused one stays.
        purged.ShouldBe(good.Count);
        (await RefusedAsync(pageId)).Count.ShouldBe(1);
        (await ReadStoredAsync(pageId)).Snapshot!.HistoryComplete.ShouldBeFalse();
    }

    [Fact]
    public async Task The_purge_of_a_page_with_only_a_refused_update_changes_nothing()
    {
        var pageId = await PageWithBadAsync([], 0);
        await CreateCompactor().CompactAsync(pageId, default);
        Clock.Advance(Options.ArchiveRetention + TimeSpan.FromDays(1));

        (await CreatePurge().PurgeAsync(default)).ShouldBe(0);

        (await RefusedAsync(pageId)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_page_deleted_for_good_takes_its_refused_updates_with_it()
    {
        var pageId = await PageWithBadAsync(Stream(5), 2);
        await CreateCompactor().CompactAsync(pageId, default);

        await using (var db = CreateContext())
        {
            await db.Pages.Where(p => p.Id == pageId).ExecuteDeleteAsync();
        }

        (await RefusedAsync(pageId)).ShouldBeEmpty();
        await using var after = CreateContext();
        (await after.AuditEvents.SingleAsync(e => e.Type == AuditEventTypes.UpdateRefused)).PageId.ShouldBeNull();
    }

    [Fact]
    public async Task The_worker_counts_a_refusal_as_progress_and_does_not_back_off()
    {
        Options.UpdateThreshold = 1;
        var pageId = await PageWithBadAsync([], 0);
        var worker = CreateWorker();

        var round = await worker.RunRoundAsync(default);

        round.Refused.ShouldBe(1);
        round.Failed.ShouldBe(0);

        // Another bad update comes at once, and is not left waiting for an hour.
        await Store.AppendAsync(pageId, UserId, Bad, default);
        (await worker.RunRoundAsync(default)).Refused.ShouldBe(1);
    }

    [Fact]
    public async Task A_page_that_was_asked_for_is_compacted_in_the_next_round_though_it_is_not_due()
    {
        // Few updates, none of them old: not due. Another page is, because its updates are an hour old.
        Options.UpdateThreshold = 1_000;
        var good = Stream(3);
        var page = await PageWithBadAsync(good, 1);
        var other = await AddPageAsync();
        await AppendBulkAsync(other, good, Start.AddHours(-1));
        var worker = CreateWorker();

        (await worker.RunRoundAsync(default)).Compacted.ShouldBe(1);
        (await ReadStoredAsync(page)).LiveSeqs.Length.ShouldBe(good.Count + 1);

        Requests.Request(page);

        (await worker.RunRoundAsync(default)).Compacted.ShouldBe(1);
        (await RefusedAsync(page)).Count.ShouldBe(1);
        (await ReadStoredAsync(page)).LiveSeqs.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_page_that_was_asked_for_leaves_its_backoff()
    {
        Options.UpdateThreshold = 1;
        var page = await AddPageAsync();
        var broken = true;
        await AppendBulkAsync(page, Stream(3));
        var codec = Substitute.For<IYjsCodec>();
        codec.CompactAsync(default!, default).ReturnsForAnyArgs(call =>
            broken ? Task.FromException<YjsCompaction>(new YjsRejectedException("bad")) : Codec.CompactAsync(call.ArgAt<IReadOnlyList<byte[]>>(0), call.ArgAt<CancellationToken>(1)));
        var worker = CreateWorker(codec);
        (await worker.RunRoundAsync(default)).Failed.ShouldBe(1);
        broken = false;

        (await worker.RunRoundAsync(default)).Compacted.ShouldBe(0);
        Requests.Request(page);

        (await worker.RunRoundAsync(default)).Compacted.ShouldBe(1);
    }

    [Fact]
    public async Task A_page_that_was_asked_for_while_the_sidecar_was_away_is_asked_for_again()
    {
        Options.UpdateThreshold = 1_000;
        var page = await PageWithBadAsync(Stream(3), 1);
        var away = true;
        var codec = Substitute.For<IYjsCodec>();
        codec.CompactAsync(default!, default).ReturnsForAnyArgs(call =>
            away ? Task.FromException<YjsCompaction>(new YjsUnavailableException("restarting")) : Codec.CompactAsync(call.ArgAt<IReadOnlyList<byte[]>>(0), call.ArgAt<CancellationToken>(1)));
        var worker = CreateWorker(codec);
        Requests.Request(page);

        (await worker.RunRoundAsync(default)).SidecarUnavailable.ShouldBeTrue();
        away = false;

        // Not due by the thresholds, and still taken: the request was kept.
        (await worker.RunRoundAsync(default)).Compacted.ShouldBe(1);
        (await RefusedAsync(page)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_page_that_was_asked_for_and_failed_keeps_its_backoff_when_it_is_not_asked_for_again()
    {
        Options.UpdateThreshold = 1;
        var page = await AddPageAsync();
        await AppendBulkAsync(page, Stream(3));
        await using (var db = CreateContext())
        {
            db.PageSnapshots.Add(new PageSnapshot { PageId = page, State = Bad, StateVector = [], Version = 1, UpdatedAt = Start });
            await db.SaveChangesAsync();
        }

        var worker = CreateWorker();
        (await worker.RunRoundAsync(default)).Failed.ShouldBe(1);

        // Nothing asks for it again, so the backoff holds.
        (await worker.RunRoundAsync(default)).Failed.ShouldBe(0);
    }

    [Fact]
    public void The_page_is_always_what_a_replay_of_its_good_updates_gives()
    {
        // Random logs: a stream of real updates with bad rows put in, compacted at random points. After every step the page as stored
        // (snapshot plus live updates) is the page the good updates give, and a bad row is either still live or archived as refused.
        var config = Config.QuickThrowOnFailure.WithMaxTest(30).WithEndSize(40).WithQuietOnSuccess(true);

        Check.One(config, Prop.ForAll(Schedules(), numbers => RunScheduleAsync(numbers).GetAwaiter().GetResult()));
    }

    /// <summary>Schedules as numbers, two to a step: the kind of step, and its argument. Shrinks by dropping steps.</summary>
    private static Arbitrary<int[]> Schedules()
    {
        var step = Gen.ArrayOf(Gen.Choose(0, 9999), 2);
        var schedule = Gen.Sized(size => Gen.Choose(1, Math.Clamp(size / 4 + 2, 2, 12))
            .SelectMany(count => Gen.ListOf(step, count))
            .Select(steps => steps.SelectMany(x => x).ToArray()));

        IEnumerable<int[]> Shrink(int[] numbers)
        {
            for (var i = 0; i + 1 < numbers.Length; i += 2)
            {
                yield return numbers.Take(i).Concat(numbers.Skip(i + 2)).ToArray();
            }
        }

        return Arb.From(schedule, Shrink);
    }

    private static bool IsBad(byte[] update) => update.AsSpan().SequenceEqual(Bad);

    private async Task<bool> RunScheduleAsync(int[] numbers)
    {
        var stream = Stream(60);
        var pageId = await AddPageAsync();
        var good = new List<byte[]>();
        var bad = 0;
        var compactor = CreateCompactor();
        Options.FullHistoryEvery = 2;

        for (var i = 0; i + 1 < numbers.Length; i += 2)
        {
            var (kind, amount) = (numbers[i] % 4, numbers[i + 1]);
            switch (kind)
            {
                case 0 or 1:
                    foreach (var update in stream.Skip(good.Count).Take(1 + amount % 8))
                    {
                        await Store.AppendAsync(pageId, UserId, update, default);
                        good.Add(update);
                    }

                    break;
                case 2:
                    for (var n = 0; n <= amount % 3; n++)
                    {
                        await Store.AppendAsync(pageId, UserId, Bad, default);
                        bad++;
                    }

                    break;
                default:
                    Options.MaxUpdatesPerCompaction = amount % 2 == 0 ? 3 + amount % 10 : 5_000;
                    await compactor.CompactAsync(pageId, default);
                    break;
            }

            // Whatever has been compacted, the page is its snapshot and its live updates without the bad ones, and every bad one is
            // in one place: live, or archived as refused.
            var content = await Store.LoadAsync(pageId, default);
            var stored = await Codec.CompactAsync([.. content.Inputs.Where(input => !IsBad(input))], default);
            var oracle = await Codec.CompactAsync(good, default);
            stored.ReplayFingerprint.ShouldBe(oracle.ReplayFingerprint);
            stored.Text.ShouldBe(oracle.Text);
            ((await RefusedAsync(pageId)).Count + content.Inputs.Count(IsBad)).ShouldBe(bad);
        }

        // However it went, folding what is left gives the page its good updates and nothing else.
        Options.MaxUpdatesPerCompaction = 5_000;
        await compactor.CompactAsync(pageId, default);
        (await ReadStoredAsync(pageId)).LiveSeqs.ShouldBeEmpty();
        (await RefusedAsync(pageId)).Count.ShouldBe(bad);
        (await StoredFingerprintAsync(pageId)).ShouldBe(await Codec.FingerprintAsync(good, default));
        return true;
    }

    /// <summary>The real codec, counting the compactions it is asked for.</summary>
    public class RecordingCodec(IYjsCodec inner) : IYjsCodec
    {
        public int Compactions { get; private set; }

        public Task<YjsDiff> DiffAsync(ReadOnlyMemory<byte> stateVector, IReadOnlyList<byte[]> updates, CancellationToken cancellationToken) =>
            inner.DiffAsync(stateVector, updates, cancellationToken);

        public Task<YjsCompaction> CompactAsync(IReadOnlyList<byte[]> inputs, CancellationToken cancellationToken)
        {
            Compactions++;
            return inner.CompactAsync(inputs, cancellationToken);
        }

        public Task<byte[]> FingerprintAsync(IReadOnlyList<byte[]> updates, CancellationToken cancellationToken) => inner.FingerprintAsync(updates, cancellationToken);

        public Task<byte[]> BuildAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken) => inner.BuildAsync(content, cancellationToken);

        public Task<YjsReplacement> ReplaceAsync(IReadOnlyList<byte[]> inputs, ReadOnlyMemory<byte> content, CancellationToken cancellationToken) =>
            inner.ReplaceAsync(inputs, content, cancellationToken);

        public Task<YjsRead> ReadAsync(IReadOnlyList<byte[]> inputs, CancellationToken cancellationToken) => inner.ReadAsync(inputs, cancellationToken);

        public Task<YjsEffects> EffectsAsync(IReadOnlyList<byte[]> before, IReadOnlyList<byte[]> updates, CancellationToken cancellationToken) =>
            inner.EffectsAsync(before, updates, cancellationToken);

        public Task<IReadOnlyList<Guid>> LinksAsync(IReadOnlyList<byte[]> inputs, CancellationToken cancellationToken) => inner.LinksAsync(inputs, cancellationToken);
    }
}
