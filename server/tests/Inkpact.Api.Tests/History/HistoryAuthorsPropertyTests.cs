using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.History;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Inkpact.Api.Tests.History;

/// <summary>
/// Generated schedules of edits by several people and guests, with captures, compactions, purges of the archive, renames,
/// restores, updates that commit late, thinning and room made under a cap in between (run 2.7), against real Postgres and
/// the real sidecar. After every step, for every version that is left:
/// <list type="bullet">
/// <item>it never names someone who did not write since the version before it;</item>
/// <item>when it says that it names everyone, it does.</item>
/// </list>
/// </summary>
public class HistoryAuthorsPropertyTests(PostgresFixture postgres, ITestOutputHelper output) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const int PerStep = 3;
    private const int MaxRounds = 3;

    private static int Runs =>
        int.TryParse(Environment.GetEnvironmentVariable("INKPACT_PROPERTY_RUNS"), out var runs) && runs > 0 ? runs : 40;

    private readonly MutableTimeProvider _clock = new(MutableTimeProvider.Today(9));
    private readonly Dictionary<string, int> _outcomes = [];
    private readonly HashSet<Guid> _counted = [];
    private InkpactFactory _factory = null!;
    private SyncUser _owner = null!;
    private Guid _workspaceId;
    private Guid?[] _people = [];
    private readonly Dictionary<IReadOnlyList<byte[]>, HashSet<int>> _waits = [];
    private DateTimeOffset _signedIn;

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), time: _clock, sidecar: true);
        _owner = await SyncUser.SetUpAdministratorAsync(_factory);
        _signedIn = _clock.GetUtcNow();
        await Service<YjsSidecar>().WaitUntilReadyAsync(new CancellationTokenSource(YjsSidecars.StartTimeout).Token);
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        _people = await UseDbAsync(async db =>
        {
            var now = _clock.GetUtcNow();
            var maria = new User { Email = "maria@example.com", DisplayName = "Maria", CreatedAt = now };
            var ahmed = new User { Email = "ahmed@example.com", DisplayName = "Ahmed", CreatedAt = now };
            db.AddRange(
                maria, ahmed,
                new WorkspaceMember { WorkspaceId = _workspaceId, UserId = maria.Id, Role = WorkspaceRole.Editor, CreatedAt = now },
                new WorkspaceMember { WorkspaceId = _workspaceId, UserId = ahmed.Id, Role = WorkspaceRole.Editor, CreatedAt = now });
            await db.SaveChangesAsync();
            return new Guid?[] { _owner.UserId, maria.Id, ahmed.Id, null };
        });
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public void A_version_names_exactly_who_wrote_since_the_one_before_it_or_says_that_there_may_be_others()
    {
        var config = Config.QuickThrowOnFailure.WithMaxTest(Runs).WithEndSize(120).WithQuietOnSuccess(true);

        // The schedules are random, so about once in 160 runs there are too few restores by bad luck alone. Then there is another
        // round, up to three in all. The floors go up with the rounds: what has really become rare still fails.
        var rounds = 0;
        do
        {
            rounds++;
            Check.One(config, Prop.ForAll(Schedules(), numbers => RunScheduleAsync(numbers).GetAwaiter().GetResult()));
        }
        while (rounds < MaxRounds && TooFew(rounds).Count > 0);

        output.WriteLine($"rounds {rounds}");
        output.WriteLine(string.Join(Environment.NewLine, _outcomes.OrderBy(o => o.Key).Select(o => $"{o.Key,-28} {o.Value}")));
        TooFew(rounds).ShouldBeEmpty();
    }

    /// <summary>What did not happen often enough: each of these must really have happened, or the property proves nothing about it.</summary>
    private List<string> TooFew(int rounds)
    {
        (string Outcome, int Floor)[] floors =
        [
            ("restore", Runs / 4),
            ("late", Runs / 8),
            ("thinned", Runs / 4),
            ("evicted", Runs / 4),
            ("handed on, complete", Runs / 20),
            ("handed on, incomplete", 0),
            ("opened, with deletions", Runs / 4),
            ("purged", 0),
            ("complete, several authors", Runs / 2),
            ("incomplete", Runs / 8),
        ];
        var tooFew = floors.Where(f => _outcomes.GetValueOrDefault(f.Outcome) <= f.Floor * rounds)
            .Select(f => $"{f.Outcome}: {_outcomes.GetValueOrDefault(f.Outcome)}, not more than {f.Floor * rounds}").ToList();

        // Saying "there may be others" all the time would hold too. There are usually two to three times as many complete ones.
        if (_outcomes.GetValueOrDefault("complete") <= _outcomes.GetValueOrDefault("incomplete"))
        {
            tooFew.Add("complete: not more than incomplete");
        }

        return tooFew;
    }

    /// <summary>Schedules as numbers, three to a step: the kind, and two arguments. Shrinks by dropping whole steps.</summary>
    private static Arbitrary<int[]> Schedules()
    {
        var step = Gen.ArrayOf(Gen.Choose(0, 9999), PerStep);
        var schedule = Gen.Sized(size => Gen.Choose(10, Math.Clamp(size / 2, 20, 50))
            .SelectMany(count => Gen.ListOf(step, count))
            .Select(steps => steps.SelectMany(s => s).ToArray()));

        IEnumerable<int[]> Shrink(int[] numbers)
        {
            var steps = numbers.Length / PerStep;
            for (var chunk = 0; chunk < steps; chunk++)
            {
                yield return numbers.Take(chunk * PerStep).Concat(numbers.Skip(chunk * PerStep + PerStep)).ToArray();
            }
        }

        return Arb.From(schedule, Shrink);
    }

    /// <summary>What the test itself keeps: who sent each stored update, and which of them were there when a version was made.</summary>
    private sealed class Model
    {
        public Dictionary<long, Guid?> Senders { get; } = [];

        public Dictionary<Guid, HashSet<long>> Held { get; } = [];

        /// <summary>How many authors each version had after the last step.</summary>
        public Dictionary<Guid, int> Named { get; } = [];
    }

    private async Task<bool> RunScheduleAsync(int[] numbers)
    {
        var stream = EditStreams.Get(120, numbers.Length % 7);
        var waits = await WaitsAsync(stream);
        var pageId = await CreatePageAsync();
        var model = new Model();
        var next = 0;

        for (var i = 0; i < numbers.Length / PerStep; i++)
        {
            var (kind, a, b) = (numbers[i * PerStep] % 24, numbers[i * PerStep + 1], numbers[i * PerStep + 2]);
            _clock.Advance(TimeSpan.FromSeconds(1 + a % 120));
            switch (kind)
            {
                case <= 6:
                    for (var count = 1 + a % 4; count > 0 && next < stream.Count; count--)
                    {
                        await WriteAsync(pageId, model, _people[(a + b * count) % _people.Length], stream[next], waits.Contains(next));
                        next++;
                    }

                    break;
                case <= 12:
                    await CaptureAsync(pageId, model);
                    break;
                case 13:
                    await Service<Compactor>().CompactAsync(pageId, default);
                    break;
                case 14:
                    (await (await OwnerAsync()).PatchJsonAsync($"/api/pages/{pageId}", new { title = $"Title {a % 5}" })).IsSuccessStatusCode.ShouldBeTrue();
                    break;
                case 15:
                    await RestoreAsync(pageId, model, a, _people[b % 3]!.Value);
                    break;
                case 16 when next + 1 < stream.Count:
                    await LateAsync(pageId, model, stream[next], stream[next + 1], waits.Contains(next), a, b);
                    next += 2;
                    break;
                case 17 or 18:
                    // Hours to months: thinning by day, by week, and expiry.
                    _clock.Advance(TimeSpan.FromHours(new[] { 7, 30, 24 * 6, 24 * 25, 24 * 200 }[b % 5]));
                    Count("thinned", (int)(await Service<HistoryRetentionJob>().PruneAsync(_workspaceId, default)).Deleted);
                    break;
                case 19 or 20:
                    await EvictAsync(pageId, a);
                    break;
                case 22 or 23:
                    await OpenAsync(pageId, _people[a % _people.Length]);
                    break;
                case 21:
                    _clock.Advance(TimeSpan.FromDays(b % 2 == 0 ? 1 : 31));
                    Count("purged", await Service<ArchivePurge>().PurgeAsync(default));
                    break;
            }

            await CheckAsync(pageId, model, $"step {i} (kind {kind})");
        }

        return true;
    }

    /// <summary>
    /// An edit. It is its sender's only when the page changes by it, or will once an update it waits for is there: of two people
    /// who delete the same word at once, the second one changes nothing. Told by fingerprints of the page, not by what the
    /// history asks the sidecar.
    /// </summary>
    private async Task WriteAsync(Guid pageId, Model model, Guid? sender, byte[] update, bool waits)
    {
        var before = (await Service<PageUpdateStore>().LoadAsync(pageId, default)).Inputs;
        var seq = await Service<PageUpdateStore>().AppendAsync(pageId, sender, update, default);
        if (waits || !await SameAsync(before, [.. before, update]))
        {
            model.Senders[seq] = sender;
        }
        else
        {
            Count("without effect");
        }
    }

    private async Task<bool> SameAsync(IReadOnlyList<byte[]> one, IReadOnlyList<byte[]> other)
    {
        var codec = Service<IYjsCodec>();
        var fingerprints = (One: await codec.FingerprintAsync(one, default), Other: await codec.FingerprintAsync(other, default));
        return fingerprints.One.AsSpan().SequenceEqual(fingerprints.Other);
    }

    /// <summary>
    /// The stream's updates that come before one they need: they change nothing when they arrive, and the whole stream is another
    /// document without them.
    /// </summary>
    private async Task<HashSet<int>> WaitsAsync(IReadOnlyList<byte[]> stream)
    {
        if (!_waits.TryGetValue(stream, out var waits))
        {
            waits = [];
            for (var i = 1; i < stream.Count; i++)
            {
                if (await SameAsync([.. stream.Take(i)], [.. stream.Take(i + 1)])
                    && !await SameAsync(stream, [.. stream.Take(i), .. stream.Skip(i + 1)]))
                {
                    waits.Add(i);
                }
            }

            _waits[stream] = waits;
        }

        return waits;
    }

    private async Task CaptureAsync(Guid pageId, Model model)
    {
        Count($"capture {await Service<HistoryCapture>().CaptureAsync(pageId, default)}");
        await HoldAsync(pageId, model);
    }

    /// <summary>An update with a lower number than one that is captured first: two transactions, the later number commits first.</summary>
    private async Task LateAsync(Guid pageId, Model model, byte[] first, byte[] second, bool waits, int a, int b)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var late = new PageUpdate { PageId = pageId, UserId = _people[a % _people.Length], Data = second, CreatedAt = _clock.GetUtcNow() };
        db.PageUpdates.Add(late);
        await db.SaveChangesAsync();
        await WriteAsync(pageId, model, _people[b % _people.Length], first, waits);
        await CaptureAsync(pageId, model);
        await transaction.CommitAsync();
        model.Senders[late.Seq] = late.UserId;
        Count("late");
    }

    /// <summary>
    /// Someone opens the page and writes nothing: their client sends all of its deletions again. Not in the model, so a version
    /// that names them for it names someone who did not write.
    /// </summary>
    private async Task OpenAsync(Guid pageId, Guid? userId)
    {
        var codec = Service<IYjsCodec>();
        var inputs = (await Service<PageUpdateStore>().LoadAsync(pageId, default)).Inputs;
        if (inputs.Count > 0)
        {
            var update = (await codec.DiffAsync((await codec.CompactAsync(inputs, default)).StateVector, inputs, default)).Update;
            await Service<PageUpdateStore>().AppendAsync(pageId, userId, update, default);
            Count(update.Length > 2 ? "opened, with deletions" : "opened");
        }
    }

    private async Task RestoreAsync(Guid pageId, Model model, int pick, Guid userId)
    {
        var versions = await VersionsAsync(pageId);
        if (versions.Count == 0)
        {
            return;
        }

        var list = await (await OwnerAsync()).GetFromJsonAsync<VersionList>($"/api/pages/{pageId}/versions");
        var metadata = await UseDbAsync(db => db.Pages.Where(p => p.Id == pageId).Select(p => p.Version).SingleAsync());
        await using var scope = _factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<HistoryRestore>().RestoreAsync(
            pageId, versions[pick % versions.Count].Id, userId, new RestoreRequest(Guid.NewGuid(), list!.PageContent, metadata), default);
        var answer = result.Answer.ShouldNotBeNull(result.Code);

        // Everything but the restored version was made of the page as it was.
        await HoldAsync(pageId, model, except: answer.RestoreVersionId);
        var seq = await UseDbAsync(db => db.PageUpdates.Where(u => u.PageId == pageId).MaxAsync(u => u.Seq));
        model.Senders[seq] = userId;
        await HoldAsync(pageId, model);
        Count("restore");
    }

    /// <summary>Makes room as a capture of another page would: the oldest version goes, protected ones stay.</summary>
    private async Task EvictAsync(Guid pageId, int count)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        var now = _clock.GetUtcNow();
        // This schedule's page only: the ones before it are done.
        await db.Pages.Where(p => p.Id != pageId && p.WorkspaceId == _workspaceId).ExecuteDeleteAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await WorkspaceHistoryLock.TakeAsync(db, _workspaceId, default);
        var sizes = await HistoryCap.VersionsOf(db, _workspaceId)
            .Where(v => v.ProtectedUntil == null || v.ProtectedUntil <= now)
            .OrderBy(v => v.CreatedAt).ThenBy(v => v.Id).Select(v => v.PayloadBytes).ToListAsync();
        if (sizes.Count == 0)
        {
            return;
        }

        // One or two: a version that stays is there to take over their authors.
        var going = Math.Min(1 + count % 2, sizes.Count);
        await HistoryCap.EvictAsync(db, _workspaceId, sizes.Take(going).Sum(), [], now, default);
        await transaction.CommitAsync();
        Count("evicted", going);
    }

    /// <summary>Notes for each version that is new which updates were stored when it was made.</summary>
    private async Task HoldAsync(Guid pageId, Model model, Guid? except = null)
    {
        foreach (var version in await VersionsAsync(pageId))
        {
            if (version.Id != except)
            {
                model.Held.TryAdd(version.Id, [.. model.Senders.Keys]);
            }
        }
    }

    private async Task CheckAsync(Guid pageId, Model model, string at)
    {
        var versions = await VersionsAsync(pageId);
        var authors = (await UseDbAsync(db => db.PageVersionAuthors.AsNoTracking().ToListAsync())).ToLookup(a => a.VersionId);
        HashSet<long> before = [];
        foreach (var version in versions)
        {
            var held = model.Held[version.Id];
            var wrote = held.Except(before).Select(seq => model.Senders[seq]).ToHashSet();
            var named = authors[version.Id].Select(a => a.UserId).ToList();
            named.ShouldBeUnique();
            authors[version.Id].ShouldAllBe(a => a.IsGuest == (a.UserId == null));
            named.ShouldBeSubsetOf(wrote, $"{at}: a {version.Kind} version names someone who did not write since the one before it");
            if (version.AuthorsComplete)
            {
                named.Count.ShouldBe(wrote.Count, $"{at}: a {version.Kind} version says that it names everyone, and does not");
            }

            if (model.Named.TryGetValue(version.Id, out var count) && named.Count > count)
            {
                Count(version.AuthorsComplete ? "handed on, complete" : "handed on, incomplete");
            }

            model.Named[version.Id] = named.Count;
            if (_counted.Add(version.Id))
            {
                Count(version.AuthorsComplete ? "complete" : "incomplete");
                if (version.AuthorsComplete && named.Count > 1)
                {
                    Count("complete, several authors");
                }
            }

            before = held;
        }
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------------

    private void Count(string outcome, int by = 1) => _outcomes[outcome] = _outcomes.GetValueOrDefault(outcome) + by;

    /// <summary>The owner's client, signed in again when the clock went past what a session lasts.</summary>
    private async Task<HttpClient> OwnerAsync()
    {
        if (_clock.GetUtcNow() - _signedIn > TimeSpan.FromDays(20))
        {
            (await _owner.Http.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            _signedIn = _clock.GetUtcNow();
        }

        return _owner.Http;
    }

    private T Service<T>()
        where T : notnull => _factory.Services.GetRequiredService<T>();

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private Task<List<PageVersion>> VersionsAsync(Guid pageId) => UseDbAsync(db =>
        db.PageVersions.AsNoTracking().Where(v => v.PageId == pageId).OrderBy(v => v.CreatedAt).ThenBy(v => v.Id).ToListAsync());

    private async Task<Guid> CreatePageAsync()
    {
        var created = await (await OwnerAsync()).PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = "Title 0" });
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("page").GetProperty("id").GetGuid();
    }
}
