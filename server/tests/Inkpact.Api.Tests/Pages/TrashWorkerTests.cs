using Inkpact.Api.Pages;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Inkpact.Api.Tests.Pages;

/// <summary>The daily look at the trash (run 2.9b): what its days are over goes, and nothing else.</summary>
public class TrashWorkerTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    private readonly MutableTimeProvider _clock = new(Start);
    private readonly CapturingLogger<TrashWorker> _log = new();
    private string _connectionString = "";
    private InkpactFactory _factory = null!;
    private Guid _owner;
    private Guid _workspace;
    private int _pages;

    public async Task InitializeAsync()
    {
        _connectionString = await postgres.CreateMigratedDatabaseAsync();
        _factory = new InkpactFactory(_connectionString, time: _clock);
        _ = _factory.Services;
        await using var db = Db();
        var user = new User { Email = "a@example.com", DisplayName = "A", CreatedAt = Start };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        _owner = user.Id;
        _workspace = await WorkspaceAsync();
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private Inkpact.Data.InkpactDbContext Db() => new TestDbContextFactory(_connectionString).CreateDbContext();

    private TrashWorker Worker(TrashOptions? options = null) => new(
        new TestDbContextFactory(_connectionString), _factory.Services.GetRequiredService<PageDeletion>(), options ?? new TrashOptions(), _clock, _log);

    private async Task<Guid> WorkspaceAsync()
    {
        await using var db = Db();
        var workspace = new Workspace { Name = "W", OwnerId = _owner, CreatedAt = Start };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();
        return workspace.Id;
    }

    private async Task<Guid> PageAsync(Guid? parentId = null, double? trashedDaysAgo = null, double? countsFromDaysAgo = null, Guid? workspaceId = null)
    {
        await using var db = Db();
        DateTimeOffset? Ago(double? days) => days is { } d ? Start.AddDays(-d) : null;
        var page = new Page
        {
            WorkspaceId = workspaceId ?? _workspace,
            ParentId = parentId,
            Title = "Page",
            SortKey = $"a{_pages++:D4}",
            CreatedAt = Start,
            UpdatedAt = Start,
            DeletedAt = Ago(trashedDaysAgo),
            TrashCountsFrom = Ago(countsFromDaysAgo),
        };
        db.Pages.Add(page);
        await db.SaveChangesAsync();
        return page.Id;
    }

    private async Task<List<Guid>> LeftAsync()
    {
        await using var db = Db();
        return await db.Pages.OrderBy(p => p.SortKey).Select(p => p.Id).ToListAsync();
    }

    [Fact]
    public async Task What_is_in_the_trash_for_thirty_days_goes_and_a_moment_less_stays()
    {
        var live = await PageAsync();
        var justUnder = await PageAsync(trashedDaysAgo: 29.999);
        await PageAsync(trashedDaysAgo: 30);
        await PageAsync(trashedDaysAgo: 400);

        (await Worker().RunRoundAsync(default)).ShouldBe(new TrashRound(2, 0));

        (await LeftAsync()).ShouldBe([live, justUnder]);
        (await Worker().RunRoundAsync(default)).ShouldBe(new TrashRound(0, 0));
        await using var db = Db();
        // Nobody did it, so the security log, which is about people, has nothing.
        (await db.AuditEvents.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task What_was_trashed_before_the_update_counts_from_the_update()
    {
        var old = await PageAsync(trashedDaysAgo: 400, countsFromDaysAgo: 10);
        // Restored after the update and trashed again: its own day is the later one.
        var again = await PageAsync(trashedDaysAgo: 5, countsFromDaysAgo: 40);

        (await Worker().RunRoundAsync(default)).Deleted.ShouldBe(0);

        _clock.Advance(TimeSpan.FromDays(20));
        (await Worker().RunRoundAsync(default)).Deleted.ShouldBe(1);
        (await LeftAsync()).ShouldBe([again]);
        _clock.Advance(TimeSpan.FromDays(5));
        (await Worker().RunRoundAsync(default)).Deleted.ShouldBe(1);
        (await LeftAsync()).ShouldNotContain(old);
    }

    [Fact]
    public async Task A_page_goes_with_all_below_it_and_a_page_trashed_earlier_on_its_own_day()
    {
        // The parent went to the trash yesterday, the child a month ago; and the other way round.
        var notebook = await PageAsync(trashedDaysAgo: 1);
        await PageAsync(notebook, trashedDaysAgo: 31);
        var other = await PageAsync(trashedDaysAgo: 31);
        await PageAsync(other, trashedDaysAgo: 1);
        await PageAsync(other);

        (await Worker().RunRoundAsync(default)).ShouldBe(new TrashRound(4, 0));

        (await LeftAsync()).ShouldBe([notebook]);
    }

    [Fact]
    public async Task With_zero_days_nothing_ever_goes_and_the_trash_names_no_day()
    {
        var page = await PageAsync(trashedDaysAgo: 4000);
        var options = new TrashOptions { RetentionDays = 0 };

        (await Worker(options).RunRoundAsync(default)).ShouldBe(new TrashRound(0, 0));

        (await LeftAsync()).ShouldBe([page]);
        options.DeletesAt(Start, null).ShouldBeNull();
    }

    [Fact]
    public async Task A_workspace_where_it_fails_does_not_keep_the_others()
    {
        var workspaces = new[] { _workspace, await WorkspaceAsync(), await WorkspaceAsync() };
        var pages = new List<Guid>();
        foreach (var workspace in workspaces)
        {
            pages.Add(await PageAsync(trashedDaysAgo: 31, workspaceId: workspace));
        }

        await using (var db = Db())
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE FUNCTION refuse() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'broken'; END $$;
                CREATE TRIGGER refuse BEFORE DELETE ON pages FOR EACH ROW WHEN (OLD.sort_key = 'a0001') EXECUTE FUNCTION refuse();
                """);
        }

        (await Worker().RunRoundAsync(default)).ShouldBe(new TrashRound(2, 1));

        (await LeftAsync()).ShouldBe([pages[1]]);
        _log.Entries.Count(e => e.Level == LogLevel.Error).ShouldBe(1);
    }

    [Fact]
    public async Task The_job_looks_soon_after_the_start_and_then_again()
    {
        await PageAsync(trashedDaysAgo: 31);
        await using var app = new InkpactFactory(_connectionString, settings: new Dictionary<string, string>
        {
            ["Trash:JobEnabled"] = "true",
            ["Trash:FirstLookAfter"] = "00:00:00",
            ["Trash:LookEvery"] = "00:00:00.200",
            // The app's clock is the real one here, whatever day the test runs.
            ["Trash:RetentionDays"] = "1",
        });
        _ = app.Services;
        await UntilEmptyAsync();

        await PageAsync(trashedDaysAgo: 31);
        await UntilEmptyAsync();

        async Task UntilEmptyAsync()
        {
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while ((await LeftAsync()).Count > 0)
            {
                DateTime.UtcNow.ShouldBeLessThan(deadline, "the job did not look");
                await Task.Delay(50);
            }
        }
    }

    // ---- the settings ---------------------------------------------------------------------------------------------------------

    private static TrashOptions Configured(params (string Key, string Value)[] settings)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(s => $"Trash:{s.Key}", s => (string?)s.Value)).Build();
        return (TrashOptions)new ServiceCollection().AddTrash(config).Single(s => s.ServiceType == typeof(TrashOptions)).ImplementationInstance!;
    }

    [Fact]
    public void Thirty_days_a_look_a_day_and_a_first_one_after_ten_minutes_unless_configured()
    {
        var options = Configured();

        (options.RetentionDays, options.JobEnabled, options.LookEvery, options.FirstLookAfter)
            .ShouldBe((30, true, TimeSpan.FromDays(1), TimeSpan.FromMinutes(10)));
        Configured(("RetentionDays", "0")).RetentionDays.ShouldBe(0);
        Configured(("RetentionDays", "36500")).DeletesAt(Start, null).ShouldBe(Start.AddDays(36500));
    }

    [Theory]
    [InlineData("RetentionDays", "-1")]
    [InlineData("RetentionDays", "36501")]
    [InlineData("LookEvery", "00:00:00")]
    [InlineData("LookEvery", "50.00:00:00")]
    [InlineData("FirstLookAfter", "-00:00:01")]
    [InlineData("FirstLookAfter", "50.00:00:00")]
    public void A_setting_that_cannot_be_right_stops_the_start(string key, string value) =>
        Should.Throw<InvalidOperationException>(() => Configured((key, value)));

    [Fact]
    public void The_later_of_the_two_days_counts()
    {
        var options = new TrashOptions();

        options.DeletesAt(Start, null).ShouldBe(Start.AddDays(30));
        options.DeletesAt(Start, Start.AddDays(-3)).ShouldBe(Start.AddDays(30));
        options.DeletesAt(Start, Start.AddDays(3)).ShouldBe(Start.AddDays(33));
    }
}
