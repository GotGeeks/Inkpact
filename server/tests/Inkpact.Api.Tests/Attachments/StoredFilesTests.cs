using System.Security.Cryptography;
using System.Text;
using Inkpact.Api.Attachments;
using Inkpact.Api.Backup;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Inkpact.Data.Upgrade;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NSubstitute;

namespace Inkpact.Api.Tests.Attachments;

/// <summary>
/// Which stored files go, and when (run 2.9b): only what no page has had for the time that is set, never what someone is adding at
/// that moment, and never what a dump could need.
/// </summary>
public sealed class StoredFilesTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private static readonly StoredFilesRound Nothing = new(0, 0, 0);

    // The real day, as the files on the disk have it too.
    private readonly MutableTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly CapturingLogger<StoredFiles> _log = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"inkpact-files-{Guid.NewGuid():N}");
    private readonly string _dumps = Path.Combine(Path.GetTempPath(), $"inkpact-dumps-{Guid.NewGuid():N}");
    private string _connectionString = "";
    private LocalAttachmentStore _store = null!;
    private WatchedStore _watched = null!;
    private Guid _page;
    private Guid _otherPage;

    public async Task InitializeAsync()
    {
        _connectionString = await postgres.CreateMigratedDatabaseAsync(pooled: true);
        _store = new LocalAttachmentStore(new AttachmentOptions { Directory = _root });
        _watched = new WatchedStore(_store);
        Directory.CreateDirectory(_dumps);
        _page = await PageAsync("a@example.com");
        _otherPage = await PageAsync("b@example.com");
    }

    public Task DisposeAsync()
    {
        Directory.Delete(_root, recursive: true);
        Directory.Delete(_dumps, recursive: true);
        return Task.CompletedTask;
    }

    private InkpactDbContext Db() => new TestDbContextFactory(_connectionString).CreateDbContext();

    private StoredFiles Files(int keep = 30) => new(
        new TestDbContextFactory(_connectionString),
        _watched,
        new AttachmentOptions { Directory = _root, KeepUnusedDays = keep },
        new DumpFolder(Options.Create(new DatabaseOptions { BackupDirectory = _dumps }), _clock),
        _clock,
        _log);

    /// <summary>A page of someone of their own.</summary>
    private async Task<Guid> PageAsync(string email)
    {
        await using var db = Db();
        var user = new User { Email = email, DisplayName = email, CreatedAt = _clock.GetUtcNow() };
        var workspace = new Workspace { Name = "W", OwnerId = user.Id, CreatedAt = _clock.GetUtcNow() };
        var page = new Page { WorkspaceId = workspace.Id, Title = "P", SortKey = "a0", CreatedAt = _clock.GetUtcNow(), UpdatedAt = _clock.GetUtcNow() };
        db.AddRange(user, workspace, page);
        await db.SaveChangesAsync();
        return page.Id;
    }

    private static MemoryStream Content(string text) => new(Encoding.UTF8.GetBytes(text));

    private static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private async Task GiveAsync(Guid pageId, string text)
    {
        await using var db = Db();
        db.Attachments.Add(new Attachment
        {
            PageId = pageId,
            FileName = "f",
            ContentType = "text/plain",
            Size = text.Length,
            Sha256 = HashOf(text),
            CreatedAt = _clock.GetUtcNow(),
        });
        await db.SaveChangesAsync();
    }

    private async Task UploadAsync(string text, params Guid[] pages)
    {
        await Files().AddAsync(Content(text), 1000);
        foreach (var page in pages)
        {
            await GiveAsync(page, text);
        }
    }

    private async Task TakeAwayAsync(Guid pageId)
    {
        await using var db = Db();
        await db.Attachments.Where(a => a.PageId == pageId).ExecuteDeleteAsync();
    }

    private bool IsStored(string text) => File.Exists(_store.PathFor(HashOf(text)));

    private async Task<StoredFileRecord?> RecordAsync(string text)
    {
        await using var db = Db();
        var hash = HashOf(text);
        return await db.StoredFiles.AsNoTracking().SingleOrDefaultAsync(f => f.Sha256 == hash);
    }

    private async Task<StoredFilesRound> LookAsync(double daysLater, int keep = 30)
    {
        // In whole seconds: 10, 19.9 and 0.1 days are together a fraction less than 30.
        _clock.Advance(TimeSpan.FromSeconds(Math.Round(daysLater * 86_400)));
        return await Files(keep).RunRoundAsync(default);
    }

    /// <summary>A file no page has any more, which the look of just now has marked.</summary>
    private async Task UnusedAsync(params string[] texts)
    {
        foreach (var text in texts)
        {
            await UploadAsync(text);
        }

        (await LookAsync(1)).ShouldBe(Nothing);
        foreach (var text in texts)
        {
            (await RecordAsync(text))!.UnusedSince.ShouldNotBeNull();
        }
    }

    private void Dump(string label, DateTimeOffset at) =>
        File.WriteAllBytes(Path.Combine(_dumps, $"inkpact-{at.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}-{label}.dump"), [1]);

    // ---- when a file goes -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_file_goes_thirty_days_after_the_look_that_found_that_no_page_has_it()
    {
        await UploadAsync("picture", _page);
        await UploadAsync("other", _otherPage);
        (await LookAsync(400)).ShouldBe(Nothing);
        (await RecordAsync("picture"))!.UnusedSince.ShouldBeNull();

        await TakeAwayAsync(_page);
        (await LookAsync(1)).ShouldBe(Nothing);
        (await LookAsync(29.99)).ShouldBe(Nothing);
        IsStored("picture").ShouldBeTrue();

        (await LookAsync(0.01)).ShouldBe(new StoredFilesRound(1, "picture".Length, 0));
        IsStored("picture").ShouldBeFalse();
        (await RecordAsync("picture")).ShouldBeNull();
        IsStored("other").ShouldBeTrue();
        (await LookAsync(1)).ShouldBe(Nothing);
    }

    [Fact]
    public async Task A_file_of_two_owners_stays_until_neither_has_it()
    {
        await UploadAsync("same", _page, _otherPage);

        await TakeAwayAsync(_page);
        await LookAsync(1);
        (await LookAsync(100)).ShouldBe(Nothing);
        IsStored("same").ShouldBeTrue();

        await TakeAwayAsync(_otherPage);
        (await LookAsync(1)).ShouldBe(Nothing);
        (await LookAsync(30)).Removed.ShouldBe(1);
    }

    [Fact]
    public async Task Adding_an_unused_file_again_starts_its_days_again()
    {
        await UnusedAsync("again");
        _clock.Advance(TimeSpan.FromDays(29));
        await UploadAsync("again");

        (await RecordAsync("again"))!.ShouldSatisfyAllConditions(r => r.UnusedSince.ShouldBeNull(), r => r.AddedAt.ShouldBe(_clock.GetUtcNow(), TimeSpan.FromSeconds(1)));
        (await LookAsync(1)).ShouldBe(Nothing);
        (await LookAsync(29)).ShouldBe(Nothing);
        IsStored("again").ShouldBeTrue();
        (await LookAsync(1)).Removed.ShouldBe(1);
    }

    [Fact]
    public async Task A_file_that_was_just_added_is_not_marked_as_its_page_may_still_come()
    {
        await UploadAsync("import");

        await LookAsync(0.99);
        (await RecordAsync("import"))!.UnusedSince.ShouldBeNull();

        await LookAsync(0.01);
        (await RecordAsync("import"))!.UnusedSince.ShouldNotBeNull();
        // It came after all: the mark goes, and with it the days.
        await GiveAsync(_page, "import");
        (await LookAsync(30)).ShouldBe(Nothing);
        (await RecordAsync("import"))!.UnusedSince.ShouldBeNull();
        IsStored("import").ShouldBeTrue();
    }

    [Fact]
    public async Task With_zero_days_every_file_stays_and_is_still_known_to_be_unused()
    {
        await UnusedAsync("kept");

        (await LookAsync(4000, keep: 0)).ShouldBe(Nothing);

        IsStored("kept").ShouldBeTrue();
        (await RecordAsync("kept"))!.UnusedSince.ShouldNotBeNull();
    }

    [Fact]
    public async Task An_empty_file_and_one_that_is_too_large_leave_nothing()
    {
        (await Files().AddAsync(Content(""), 10)).Size.ShouldBe(0);
        await Should.ThrowAsync<FileTooLargeException>(() => Files().AddAsync(Content("12345678901"), 10));

        await using var db = Db();
        (await db.StoredFiles.CountAsync()).ShouldBe(0);
        Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    // ---- the folder -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task What_is_in_the_folder_and_not_in_the_list_is_found_and_what_is_not_ours_stays()
    {
        // From before the list, one that a page has and one that an upload left; more than one batch of them.
        await _store.PutAsync(Content("used"), 1000);
        await GiveAsync(_page, "used");
        for (var i = 0; i < 1050; i++)
        {
            await _store.PutAsync(Content($"left {i}"), 1000);
        }

        var hash = HashOf("left 1");
        string[] notOurs =
        [
            Path.Combine(_root, "notes.txt"),
            Path.Combine(_root, hash),
            Path.Combine(_root, hash[..2], hash),
            Path.Combine(_root, hash[..2], hash[2..4], "photo.jpg"),
            Path.Combine(_root, hash[..2], hash[2..4], hash + ".bak"),
            Path.Combine(_root, hash[..2], hash[2..4], HashOf("elsewhere")),
            Path.Combine(_root, "tmp", "upload"),
        ];
        foreach (var path in notOurs)
        {
            await File.WriteAllTextAsync(path, "mine");
        }

        (await LookAsync(0)).ShouldBe(Nothing);
        (await LookAsync(1)).ShouldBe(Nothing);
        (await RecordAsync("left 7"))!.Size.ShouldBe("left 7".Length);
        (await LookAsync(30)).Removed.ShouldBe(1050);

        Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Order().ShouldBe(notOurs.Append(_store.PathFor(HashOf("used"))).Order());
    }

    /// <summary>
    /// The database was put back from a dump in which the file was unused; since then someone had added it again. The newest dump,
    /// which the next restore may take, has a page with it.
    /// </summary>
    [Fact]
    public async Task A_file_that_was_added_after_the_list_says_it_became_unused_starts_again()
    {
        await UnusedAsync("back", "stays unused");
        _clock.Advance(TimeSpan.FromDays(35));
        File.SetLastWriteTimeUtc(_store.PathFor(HashOf("back")), _clock.GetUtcNow().UtcDateTime.AddDays(-20));

        (await LookAsync(0)).Removed.ShouldBe(1);

        IsStored("back").ShouldBeTrue();
        (await RecordAsync("back"))!.UnusedSince.ShouldBeNull();
        (await LookAsync(1)).ShouldBe(Nothing);
        (await LookAsync(30)).Removed.ShouldBe(1);
    }

    [Fact]
    public async Task Adding_a_file_that_is_there_says_on_the_file_too_that_it_was_added()
    {
        await UploadAsync("twice");
        var path = _store.PathFor(HashOf("twice"));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-50));

        await UploadAsync("twice");

        File.GetLastWriteTimeUtc(path).ShouldBe(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    // ---- when something goes wrong --------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_crash_between_the_file_and_its_row_is_picked_up_by_the_next_look()
    {
        await UnusedAsync("crash");
        _watched.AfterRemove = _ => throw new IOException("the power went");

        (await LookAsync(30)).ShouldBe(new StoredFilesRound(0, 0, 1));
        IsStored("crash").ShouldBeFalse();
        (await RecordAsync("crash"))!.UnusedSince.ShouldNotBeNull();

        _watched.AfterRemove = null;
        (await LookAsync(1)).Removed.ShouldBe(1);
        (await RecordAsync("crash")).ShouldBeNull();
    }

    [Fact]
    public async Task A_file_that_cannot_be_removed_does_not_keep_the_others()
    {
        await UnusedAsync("one", "two", "three");
        _watched.BeforeRemove = hash => hash == HashOf("two") ? throw new UnauthorizedAccessException("no") : Task.CompletedTask;

        (await LookAsync(30)).ShouldBe(new StoredFilesRound(2, "one".Length + "three".Length, 1));

        IsStored("two").ShouldBeTrue();
        (await RecordAsync("two")).ShouldNotBeNull();
        _log.Entries.Count(e => e.Level == LogLevel.Error).ShouldBe(1);
    }

    [Fact]
    public async Task An_upload_that_ends_before_its_row_is_written_leaves_a_file_that_a_look_finds()
    {
        _watched.AfterKeep = _ => throw new IOException("the power went");
        await Should.ThrowAsync<IOException>(() => Files().AddAsync(Content("cut off"), 1000));
        _watched.AfterKeep = null;
        (await RecordAsync("cut off")).ShouldBeNull();
        IsStored("cut off").ShouldBeTrue();

        await LookAsync(0);
        await LookAsync(1);
        (await LookAsync(30)).Removed.ShouldBe(1);
    }

    // ---- adding and removing at the same time ---------------------------------------------------------------------------------

    /// <summary>Waits until something in this test's database waits for a lock: the second of the two has got as far as it can.</summary>
    private async Task UntilSomethingWaitsAsync(Task second)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var waiting = new NpgsqlCommand(
            "select exists (select 1 from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock')", connection);
        var deadline = DateTime.UtcNow + Patience;
        while (!(bool)(await waiting.ExecuteScalarAsync())!)
        {
            second.IsCompleted.ShouldBeFalse("it did not wait");
            DateTime.UtcNow.ShouldBeLessThan(deadline, "nothing waits for a lock");
            await Task.Delay(10);
        }
    }

    private static (Func<string, Task> Hold, Task Reached, Action Release) Gate()
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return (_ =>
        {
            reached.TrySetResult();
            return release.Task;
        }, reached.Task, () => release.TrySetResult());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_upload_while_the_file_is_being_removed_waits_and_stores_it_again(bool afterTheFileIsGone)
    {
        await UnusedAsync("same");
        _clock.Advance(TimeSpan.FromDays(30));
        var (hold, reached, release) = Gate();
        if (afterTheFileIsGone)
        {
            _watched.AfterRemove = hold;
        }
        else
        {
            _watched.BeforeRemove = hold;
        }

        var looking = Task.Run(() => Files().RunRoundAsync(default));
        await reached.WaitAsync(Patience);
        var uploading = Task.Run(() => UploadAsync("same", _page));
        await UntilSomethingWaitsAsync(uploading);
        release();

        (await looking.WaitAsync(Patience)).Removed.ShouldBe(1);
        await uploading.WaitAsync(Patience);
        IsStored("same").ShouldBeTrue();
        (await RecordAsync("same"))!.UnusedSince.ShouldBeNull();
        (await LookAsync(100)).ShouldBe(Nothing);
        IsStored("same").ShouldBeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_removal_while_the_file_is_being_added_waits_and_leaves_it(bool afterTheStoreHasIt)
    {
        await UnusedAsync("same");
        _clock.Advance(TimeSpan.FromDays(30));
        var (hold, reached, release) = Gate();
        if (afterTheStoreHasIt)
        {
            _watched.AfterKeep = hold;
        }
        else
        {
            _watched.BeforeKeep = hold;
        }

        // Before its page has a row for it: only the lock and the mark say that someone wants the file.
        var uploading = Task.Run(() => UploadAsync("same"));
        await reached.WaitAsync(Patience);
        var looking = Task.Run(() => Files().RunRoundAsync(default));
        await UntilSomethingWaitsAsync(looking);
        release();

        await uploading.WaitAsync(Patience);
        (await looking.WaitAsync(Patience)).ShouldBe(Nothing);
        IsStored("same").ShouldBeTrue();
        (await RecordAsync("same"))!.UnusedSince.ShouldBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // added, and its page has no row for it yet
    public async Task A_file_that_someone_added_after_the_marks_were_set_is_not_removed(bool pageHasIt)
    {
        await UnusedAsync("a", "b");
        var (first, second) = string.CompareOrdinal(HashOf("a"), HashOf("b")) < 0 ? ("a", "b") : ("b", "a");
        _watched.BeforeRemove = hash => hash != HashOf(first) ? Task.CompletedTask : pageHasIt ? GiveAsync(_page, second) : UploadAsync(second);

        (await LookAsync(30)).ShouldBe(new StoredFilesRound(1, 1, 0));

        (IsStored(first), IsStored(second)).ShouldBe((false, true));
    }

    [Fact]
    public async Task Many_uploads_of_one_file_at_once_all_succeed()
    {
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => UploadAsync("popular", _page)))).WaitAsync(Patience);

        IsStored("popular").ShouldBeTrue();
        Directory.EnumerateFiles(Path.Combine(_root, "tmp")).ShouldBeEmpty();
    }

    // ---- the dumps ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("daily", -1, false)]
    [InlineData("manual", -1, false)]
    [InlineData("manual", -1000, false)]
    [InlineData("daily", 0.02, false)] // half an hour later: the look that set the mark may not have been done
    [InlineData("daily", 1, true)]
    [InlineData("manual", 1, true)]
    [InlineData("before-AddSomething", -1, true)]
    [InlineData("daily", 1000, false)] // from the future: made while the clock was wrong, so nobody knows when
    public async Task A_dump_from_before_the_file_became_unused_keeps_it(string label, double daysAfterTheMark, bool goes)
    {
        await UnusedAsync("named");
        Dump(label, _clock.GetUtcNow().AddDays(daysAfterTheMark));

        (await LookAsync(31)).Removed.ShouldBe(goes ? 1 : 0);
        IsStored("named").ShouldBe(!goes);

        foreach (var dump in Directory.EnumerateFiles(_dumps))
        {
            File.Delete(dump);
        }

        (await LookAsync(1)).Removed.ShouldBe(goes ? 0 : 1);
    }

    [Fact]
    public async Task The_oldest_dump_decides_file_by_file()
    {
        await UnusedAsync("early");
        Dump("daily", _clock.GetUtcNow().AddDays(1));
        Dump("daily", _clock.GetUtcNow().AddDays(9));
        _clock.Advance(TimeSpan.FromDays(4));
        await UnusedAsync("late");

        (await LookAsync(40)).Removed.ShouldBe(1);

        (IsStored("early"), IsStored("late")).ShouldBe((false, true));
    }

    [Fact]
    public async Task A_recent_dump_does_not_make_a_file_go_earlier()
    {
        await UnusedAsync("waiting");
        Dump("daily", _clock.GetUtcNow().AddDays(9));

        (await LookAsync(10)).ShouldBe(Nothing);
        (await LookAsync(19.9)).ShouldBe(Nothing);
        (await LookAsync(0.1)).Removed.ShouldBe(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_a_look_at_the_dumps_nothing_goes(bool diskIsAway)
    {
        await UnusedAsync("unsure");
        _clock.Advance(TimeSpan.FromDays(31));
        // What the folder is on is not there: it does not exist, and it cannot be made.
        var disk = Path.Combine(_dumps, "disk");
        await File.WriteAllTextAsync(disk, "");
        var broken = Substitute.For<IOptions<DatabaseOptions>>();
        broken.Value.Returns(_ => diskIsAway ? new DatabaseOptions { BackupDirectory = Path.Combine(disk, "backups") } : throw new IOException("cannot be read"));
        var files = new StoredFiles(
            new TestDbContextFactory(_connectionString), _watched, new AttachmentOptions(), new DumpFolder(broken, _clock), _clock, _log);

        (await files.RunRoundAsync(default)).ShouldBe(Nothing);

        IsStored("unsure").ShouldBeTrue();
        _log.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    // ---- the job and its settings ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_job_looks_soon_after_the_start_and_then_again()
    {
        await using var app = new InkpactFactory(_connectionString, settings: new Dictionary<string, string>
        {
            ["Attachments:JobEnabled"] = "true",
            ["Attachments:FirstLookAfter"] = "00:00:00",
            ["Attachments:LookEvery"] = "00:00:00.200",
            ["Attachments:KeepUnusedDays"] = "1",
        });
        var store = app.Services.GetRequiredService<IAttachmentStore>();
        foreach (var text in new[] { "first", "second" })
        {
            await store.PutAsync(Content(text), 1000);
            var hash = HashOf(text);
            await UntilAsync(db => db.StoredFiles.AnyAsync(f => f.Sha256 == hash));
            await using (var db = Db())
            {
                await db.StoredFiles.ExecuteUpdateAsync(set => set.SetProperty(f => f.AddedAt, f => f.AddedAt.AddDays(-2)));
            }

            // Its days pass, in the list and on the disk.
            await UntilAsync(db => db.StoredFiles.AnyAsync(f => f.UnusedSince != null));
            File.SetLastWriteTimeUtc(Path.Combine(app.AttachmentsDirectory, hash[..2], hash[2..4], hash), DateTime.UtcNow.AddDays(-9));
            await using (var db = Db())
            {
                await db.StoredFiles.ExecuteUpdateAsync(set => set.SetProperty(f => f.UnusedSince, f => f.UnusedSince!.Value.AddDays(-2)));
            }

            await UntilAsync(async db => !await db.StoredFiles.AnyAsync());
            Directory.EnumerateFiles(app.AttachmentsDirectory, "*", SearchOption.AllDirectories).ShouldBeEmpty();
        }

        async Task UntilAsync(Func<InkpactDbContext, Task<bool>> there)
        {
            var deadline = DateTime.UtcNow + Patience;
            await using var db = Db();
            while (!await there(db))
            {
                DateTime.UtcNow.ShouldBeLessThan(deadline, "the job did not look");
                await Task.Delay(50);
            }
        }
    }

    private static AttachmentOptions Configured(params (string Key, string Value)[] settings)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(s => $"Attachments:{s.Key}", s => (string?)s.Value)).Build();
        return (AttachmentOptions)new ServiceCollection().AddAttachments(config).Single(s => s.ServiceType == typeof(AttachmentOptions)).ImplementationInstance!;
    }

    [Fact]
    public void Thirty_days_a_look_a_day_and_a_first_one_after_the_trash_unless_configured()
    {
        var options = Configured();

        (options.KeepUnusedDays, options.JobEnabled, options.LookEvery, options.FirstLookAfter)
            .ShouldBe((30, true, TimeSpan.FromDays(1), TimeSpan.FromMinutes(20)));
        options.FirstLookAfter.ShouldBeGreaterThan(new Inkpact.Api.Pages.TrashOptions().FirstLookAfter);
        Configured(("KeepUnusedDays", "0")).KeepUnusedDays.ShouldBe(0);
        Configured(("KeepUnusedDays", "36500")).KeepUnusedDays.ShouldBe(36500);
    }

    [Theory]
    [InlineData("KeepUnusedDays", "-1")]
    [InlineData("KeepUnusedDays", "36501")]
    [InlineData("LookEvery", "00:00:00")]
    [InlineData("LookEvery", "50.00:00:00")]
    [InlineData("FirstLookAfter", "-00:00:01")]
    [InlineData("FirstLookAfter", "50.00:00:00")]
    public void A_setting_that_cannot_be_right_stops_the_start(string key, string value) =>
        Should.Throw<InvalidOperationException>(() => Configured((key, value)));
}
