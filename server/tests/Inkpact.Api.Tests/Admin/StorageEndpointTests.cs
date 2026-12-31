using System.Net;
using Inkpact.Api.Admin;
using Inkpact.Api.Attachments;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Admin;

/// <summary>What the administrator is told of what is stored, whose it is, and of the changes that were refused (run 2.9).</summary>
public class StorageEndpointTests(PostgresFixture postgres) : AdminTestBase(postgres)
{
    private static byte[] Bytes(int size, byte fill) => [.. Enumerable.Repeat(fill, size)];

    private static async Task<Guid> AttachAsync(SyncUser by, Guid pageId, byte[] bytes)
    {
        var response = await UploadAsync(by.Http, $"/api/pages/{pageId}/attachments", bytes);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<Inkpact.Api.Attachments.AttachmentDto>(response.Content))!.Id;
    }

    private static PersonUse Of(StorageUse use, Guid person) => use.People.Single(p => p.Person.Id == person);

    // ---- storage -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_file_counts_once_for_its_owner_and_the_total_is_what_is_on_the_disk()
    {
        await AddRobinAsync();
        var second = await WorkspaceAsync(Jos, "Work");
        var work = await PageInAsync(Jos, second, "Plan");
        var guest = await PersonAsync("Guest", WorkspaceRole.Editor);
        var chores = await PageAsync(Notebook, "Chores");

        var shared = Bytes(1000, 1);
        var original = await AttachAsync(Jos, Grandchild, shared);
        await AttachAsync(Jos, Grandchild, shared); // twice on one page
        await AttachAsync(Jos, Sibling, shared); // on another page
        await AttachAsync(Jos, work, shared); // in another workspace of the same owner
        await AttachAsync(Robin.User, RobinsPageId, shared); // and with another owner
        (await Jos.Http.PostJsonAsync($"/api/pages/{chores}/attachments/adopt", new { ids = new[] { original } })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await AttachAsync(guest.User, chores, Bytes(200, 2)); // added by someone else: it is the owner's
        await AttachAsync(Jos, work, Bytes(30, 3));
        await AttachAsync(Robin.User, RobinsPageId, Bytes(4, 4));
        await UseDbAsync(async db =>
        {
            // As an import leaves a file that two notes use.
            var row = await db.Attachments.AsNoTracking().FirstAsync(a => a.Size == 200);
            db.Attachments.AddRange(new[] { Grandchild, Sibling }.Select(page => new Attachment
            {
                PageId = page,
                FileName = "x",
                ContentType = "application/octet-stream",
                Size = row.Size,
                Sha256 = row.Sha256,
                CreatedAt = Time.GetUtcNow(),
                ExternalSourceType = "joplin",
                ExternalId = "resource",
            }));
            return await db.SaveChangesAsync();
        });
        await TrashAsync(Jos, Sibling);

        var use = await GetAsync<StorageUse>("storage");

        use.Files.ShouldBe(1234);
        new DirectoryInfo(Factory.AttachmentsDirectory).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length).ShouldBe(use.Files);
        var jos = Of(use, Jos.UserId);
        (jos.Pages, jos.Files).ShouldBe((6, 1230));
        jos.Workspaces.Select(w => (w.Workspace.Id, w.Pages, w.Files)).ShouldBe([(WorkspaceId, 5, 1200L), (second, 1, 1030L)]);
        var robin = Of(use, Robin.Id);
        (robin.Pages, robin.Files).ShouldBe((1, 1004));
        var none = Of(use, guest.Id);
        (none.Pages, none.Files, none.Versions, none.Workspaces.Count).ShouldBe((0, 0, 0, 0));
        use.People.Select(p => p.Person.Id).ShouldBe([Jos.UserId, Robin.Id, guest.Id]); // who has most first
    }

    [Fact]
    public async Task A_file_in_the_trash_still_counts()
    {
        await AttachAsync(Jos, Sibling, Bytes(70, 1));
        await TrashAsync(Jos, Sibling);

        var use = await GetAsync<StorageUse>("storage");

        (use.Files, Of(use, Jos.UserId).Files).ShouldBe((70, 70));
    }

    [Fact]
    public async Task Versions_count_for_the_owner_and_the_database_the_dumps_and_the_disk_are_there()
    {
        await AddRobinAsync();
        await UseDbAsync(db =>
        {
            db.PageVersions.AddRange(
                new PageVersion(Notebook, new byte[100], "A", "", Time.GetUtcNow(), Jos.UserId, PageVersionKind.Automatic),
                new PageVersion(Notebook, new byte[100], "A", "abc", Time.GetUtcNow(), Robin.Id, PageVersionKind.Automatic),
                new PageVersion(RobinsPageId, new byte[50], "A", "", Time.GetUtcNow(), Robin.Id, PageVersionKind.Automatic));
            return db.SaveChangesAsync();
        });
        (await GetAsync<StorageUse>("storage")).Dumps.ShouldBe(0); // no folder yet

        var backups = Factory.BackupsDirectory;
        Directory.CreateDirectory(backups);
        await File.WriteAllBytesAsync(Path.Combine(backups, "inkpact-20261223T100000Z-before-X.dump"), new byte[40]);
        await File.WriteAllBytesAsync(Path.Combine(backups, "inkpact-20261223T110000Z-before-Y.dump"), new byte[2]);
        await File.WriteAllBytesAsync(Path.Combine(backups, "holiday.jpg"), new byte[1000]);
        var use = await GetAsync<StorageUse>("storage");

        Of(use, Jos.UserId).Versions.ShouldBe(203);
        Of(use, Robin.Id).Versions.ShouldBe(50);
        use.Dumps.ShouldBe(42);
        use.Disk.ShouldBe(Room);
        var size = await UseDbAsync(db => db.Database.SqlQuery<long>($"""SELECT pg_database_size(current_database()) AS "Value" """).SingleAsync());
        use.Database.ShouldBeInRange(size / 2, size * 2);

        Room = null;
        (await GetAsync<StorageUse>("storage")).Disk.ShouldBeNull();
    }

    private Task<StoredFilesRound> LookAtFilesAsync() => Factory.Services.GetRequiredService<StoredFiles>().RunRoundAsync(default);

    /// <summary>From the upload to the room on the disk, as the owner and the administrator see it.</summary>
    [Fact]
    public async Task What_a_page_deleted_for_good_leaves_is_shown_until_it_is_gone_from_the_disk()
    {
        await AttachAsync(Jos, Sibling, Bytes(70, 1));
        await AttachAsync(Jos, Sibling, Bytes(5, 2));
        await AttachAsync(Jos, Grandchild, Bytes(5, 2));
        await TrashAsync(Jos, Sibling);
        (await GetAsync<StorageUse>("storage")).Unused.ShouldBe(new UnusedFiles(0, 0, null, null, null));

        (await Jos.Http.DeleteJsonAsync($"/api/pages/{Sibling}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // At once, before any look: the days count from the next one.
        var deleted = Time.GetUtcNow();
        var use = await GetAsync<StorageUse>("storage");
        use.Files.ShouldBe(5);
        (use.Unused.Count, use.Unused.Bytes, use.Unused.KeptForDump).ShouldBe((1, 70, null));
        use.Unused.From!.Value.ShouldBe(deleted.AddDays(30), TimeSpan.FromMilliseconds(1));
        use.Unused.Until.ShouldBe(use.Unused.From);

        Time.Advance(TimeSpan.FromDays(1));
        var marked = Time.GetUtcNow();
        (await LookAtFilesAsync()).Removed.ShouldBe(0);
        Time.Advance(TimeSpan.FromDays(3));
        (await GetAsync<StorageUse>("storage")).Unused.From!.Value.ShouldBe(marked.AddDays(30), TimeSpan.FromMilliseconds(1));

        Time.Advance(TimeSpan.FromDays(27));
        (await LookAtFilesAsync()).ShouldBe(new StoredFilesRound(1, 70, 0));
        (await UseDbAsync(db => db.StoredFiles.CountAsync())).ShouldBe(1);
        new DirectoryInfo(Factory.AttachmentsDirectory).EnumerateFiles("*", SearchOption.AllDirectories).ShouldHaveSingleItem().Length.ShouldBe(5);
    }

    [Fact]
    public async Task The_unused_files_go_between_two_days_and_a_dump_that_keeps_them_is_named()
    {
        var now = Time.GetUtcNow();
        async Task UnusedAsync(char name, int size, int? daysAgo) => await UseDbAsync(db =>
        {
            db.StoredFiles.Add(new StoredFileRecord { Sha256 = new string(name, 64), Size = size, AddedAt = now.AddDays(-90), UnusedSince = now.AddDays(-daysAgo ?? 0) });
            return db.SaveChangesAsync();
        });
        await UnusedAsync('a', 10, 20);
        await UnusedAsync('b', 20, 5);

        var unused = (await GetAsync<StorageUse>("storage")).Unused;
        (unused.Count, unused.Bytes, unused.KeptForDump).ShouldBe((2, 30, null));
        unused.From!.Value.ShouldBe(now.AddDays(10), TimeSpan.FromMilliseconds(1));
        unused.Until!.Value.ShouldBe(now.AddDays(25), TimeSpan.FromMilliseconds(1));

        // Older than both files are unused, but neither has waited long enough: the dump makes no difference yet.
        var dump = new DateTimeOffset(now.AddDays(-50).Date, TimeSpan.Zero);
        Directory.CreateDirectory(Factory.BackupsDirectory);
        await File.WriteAllBytesAsync(Path.Combine(Factory.BackupsDirectory, $"inkpact-{dump:yyyyMMdd}T000000Z-manual.dump"), new byte[1]);
        (await GetAsync<StorageUse>("storage")).Unused.KeptForDump.ShouldBeNull();

        await UnusedAsync('c', 40, 40);
        (await GetAsync<StorageUse>("storage")).Unused.KeptForDump.ShouldBe(dump);
        // One that became unused before the dump was made is not kept by it.
        await UseDbAsync(db => db.StoredFiles.Where(f => f.Size == 40).ExecuteUpdateAsync(set => set.SetProperty(f => f.UnusedSince, now.AddDays(-60))));
        (await GetAsync<StorageUse>("storage")).Unused.KeptForDump.ShouldBeNull();
    }

    [Fact]
    public async Task A_workspace_has_its_name_only_when_the_administrator_can_see_it_in_the_app()
    {
        await AddRobinAsync();
        async Task<string?> NameAsync() => Of(await GetAsync<StorageUse>("storage"), Robin.Id).Workspaces.Single().Workspace.Name;

        (await NameAsync()).ShouldBeNull();
        (await Jos.Http.GetStringAsync("/api/admin/storage")).ShouldNotContain("diary");
        Of(await GetAsync<StorageUse>("storage"), Jos.UserId).Workspaces.Single().Workspace.Name.ShouldNotBeNull();

        await ShareWithJosAsync(RobinsPageId);
        (await NameAsync()).ShouldBe(RobinsWorkspace);

        await UseDbAsync(db => db.PageShares.ExecuteDeleteAsync());
        (await NameAsync()).ShouldBeNull();
        await MakeJosAMemberAsync();
        (await NameAsync()).ShouldBe(RobinsWorkspace);
    }

    [Fact]
    public void The_real_disk_of_a_folder_that_is_not_there_yet_is_that_of_the_folder_above_it()
    {
        var room = new DiskSpace().Of(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "deeper"));

        room.ShouldNotBeNull();
        room.Total.ShouldBeGreaterThan(0);
        room.Free.ShouldBeInRange(0, room.Total);
    }

    // ---- refused changes -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Refused_changes_are_a_line_for_each_page_and_person_the_newest_first()
    {
        await AddRobinAsync();
        var start = Time.GetUtcNow().AddDays(-100); // kept until the page is gone, so listed however old
        await RefuseAsync(Notebook, Jos.UserId, start, 10, 20, 30);
        await RefuseAsync(Notebook, Robin.Id, start.AddDays(1), 5);
        await RefuseAsync(Notebook, null, start.AddDays(2), 6);
        await RefuseAsync(RobinsPageId, Robin.Id, start.AddDays(3), 7);
        await UseDbAsync(db =>
        {
            // One that was folded, as nearly all are.
            db.ArchivedPageUpdates.Add(new ArchivedPageUpdate { Seq = 1, PageId = Sibling, UserId = Jos.UserId, Data = [1], CreatedAt = start, ArchivedAt = start });
            return db.SaveChangesAsync();
        });

        var list = await GetAsync<RefusedList>("refused");

        list.More.ShouldBeFalse();
        list.Refused.Select(r => (r.Page.Id, r.Page.Title, r.Person?.DisplayName, r.Count, r.Bytes)).ShouldBe(
        [
            (RobinsPageId, null, "Robin", 1, 7L),
            (Notebook, "Household", null, 1, 6L),
            (Notebook, "Household", "Robin", 1, 5L),
            (Notebook, "Household", list.Refused[3].Person!.DisplayName, 3, 60L),
        ]);
        list.Refused[3].Person!.Id.ShouldBe(Jos.UserId);
        (list.Refused[3].LastAt - list.Refused[3].FirstAt).ShouldBe(TimeSpan.FromMinutes(2));
        (list.Refused[0].Workspace.Name, list.Refused[0].Workspace.Owner.DisplayName).ShouldBe((null, "Robin"));
    }

    [Fact]
    public async Task A_page_has_its_title_only_when_the_administrator_can_open_it()
    {
        await AddRobinAsync();
        var other = await PageInAsync(Robin.User, RobinsWorkspaceId, "Therapy");
        await RefuseAsync(RobinsPageId, Robin.Id, Time.GetUtcNow(), 1);
        await RefuseAsync(other, Robin.Id, Time.GetUtcNow(), 1);
        async Task<(string? Shared, string? Other)> TitlesAsync()
        {
            var lines = (await GetAsync<RefusedList>("refused")).Refused;
            return (lines.Single(l => l.Page.Id == RobinsPageId).Page.Title, lines.Single(l => l.Page.Id == other).Page.Title);
        }

        (await TitlesAsync()).ShouldBe((null, null));

        await ShareWithJosAsync(RobinsPageId);
        (await TitlesAsync()).ShouldBe((RobinsPage, null)); // the share reaches one page, not the workspace

        await TrashAsync(Robin.User, RobinsPageId);
        (await TitlesAsync()).ShouldBe((null, null)); // a share shows nothing of the trash

        await MakeJosAMemberAsync();
        (await TitlesAsync()).ShouldBe((RobinsPage, "Therapy"));
    }

    [Fact]
    public async Task Very_many_refused_lines_are_cut_off_and_the_answer_says_so()
    {
        await UseDbAsync(db =>
        {
            var at = Time.GetUtcNow();
            for (var i = 0; i <= StorageEndpoints.MaxRefusedLines; i++)
            {
                var page = new Page { WorkspaceId = WorkspaceId, Title = $"P{i}", SortKey = $"z{i:D4}", CreatedAt = at, UpdatedAt = at };
                db.Pages.Add(page);
                db.ArchivedPageUpdates.Add(new ArchivedPageUpdate { Seq = i + 1, PageId = page.Id, Data = [1], CreatedAt = at, ArchivedAt = at, RefusedAt = at.AddSeconds(i) });
            }

            return db.SaveChangesAsync();
        });

        var list = await GetAsync<RefusedList>("refused");

        (list.Refused.Count, list.More).ShouldBe((StorageEndpoints.MaxRefusedLines, true));
        list.Refused[0].Page.Title.ShouldBe($"P{StorageEndpoints.MaxRefusedLines}");
    }
}
