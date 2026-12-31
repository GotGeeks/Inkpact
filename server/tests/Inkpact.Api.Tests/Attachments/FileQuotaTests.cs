using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Account;
using Inkpact.Api.Admin;
using Inkpact.Api.Attachments;
using Inkpact.Api.Pages;
using Inkpact.Api.Tests.Admin;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Attachments;

/// <summary>
/// The limit on what someone's files take (run 2.9c), of 1,000 bytes for everyone here: an upload and a paste, by whoever may, up to
/// the last byte. The import has tests of its own (<c>ImportRoomTests</c>).
/// </summary>
public class FileQuotaTests(PostgresFixture postgres) : AdminTestBase(postgres)
{
    private const int Limit = 1000;

    protected override IReadOnlyDictionary<string, string>? Settings => new Dictionary<string, string> { ["Storage:QuotaPerPerson"] = $"{Limit}" };

    private static byte[] Bytes(int size, int seed)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static string PathOf(Guid pageId) => $"/api/pages/{pageId}/attachments";

    private static async Task<Guid> AddedAsync(HttpClient by, string path, byte[] bytes)
    {
        var response = await UploadAsync(by, path, bytes);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<AttachmentDto>())!.Id;
    }

    private static Task RefusedAsync(HttpClient by, string path, byte[] bytes) =>
        ExpectAsync(UploadAsync(by, path, bytes), HttpStatusCode.Conflict, "quota_reached");

    private Task SetQuotaAsync(Guid person, long? bytes) => UseDbAsync(db =>
        db.Users.Where(u => u.Id == person).ExecuteUpdateAsync(set => set.SetProperty(u => u.QuotaBytes, bytes)));

    private Task<long> UsedAsync(Guid person) => UseDbAsync(db => FileQuota.UsedAsync(db, person, default));

    private int FilesOnDisk() => new DirectoryInfo(Factory.AttachmentsDirectory).EnumerateFiles("*", SearchOption.AllDirectories).Count();

    // ---- an upload -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_file_fits_up_to_the_last_byte_and_one_over_is_refused_and_not_kept()
    {
        var second = await PageAsync(Notebook, "Chores");
        await AddedAsync(Jos.Http, PathOf(Grandchild), Bytes(600, 1));

        await RefusedAsync(Jos.Http, PathOf(second), Bytes(401, 2));
        FilesOnDisk().ShouldBe(1);
        await AddedAsync(Jos.Http, PathOf(second), Bytes(400, 3));
        await RefusedAsync(Jos.Http, PathOf(second), Bytes(1, 4));

        (await UsedAsync(Jos.UserId)).ShouldBe(Limit);
        FilesOnDisk().ShouldBe(2);
    }

    [Fact]
    public async Task A_file_that_counts_already_is_welcome_on_any_page_of_the_owner_and_another_of_its_size_is_not()
    {
        var file = Bytes(Limit, 1);
        await AddedAsync(Jos.Http, PathOf(Grandchild), file);
        var second = await PageInAsync(Jos, await WorkspaceAsync(Jos, "Second"), "Page");

        await AddedAsync(Jos.Http, PathOf(Sibling), file);
        await AddedAsync(Jos.Http, PathOf(second), file);
        // As large as one that counts, so it is only known when it is there; and then it is not kept.
        await RefusedAsync(Jos.Http, PathOf(Sibling), Bytes(Limit, 2));

        (await UsedAsync(Jos.UserId)).ShouldBe(Limit);
        FilesOnDisk().ShouldBe(1);
    }

    [Fact]
    public async Task What_an_editor_or_a_guest_adds_counts_for_the_owner_and_not_for_them()
    {
        var second = await PageAsync(Notebook, "Chores");
        await AddRobinAsync();
        var editor = await PersonAsync("Sam", WorkspaceRole.Editor);
        var link = await MakeLinkAsync(Notebook, "editor");
        var guest = await GuestAsync(link);
        var asGuest = $"/api/links/{link.Id}/pages/{Grandchild}/attachments";
        await AddedAsync(Jos.Http, PathOf(Grandchild), Bytes(500, 1));
        await AddedAsync(editor.User.Http, PathOf(second), Bytes(300, 2));
        (await UploadAsync(guest, asGuest, Bytes(200, 3))).StatusCode.ShouldBe(HttpStatusCode.Created);

        await RefusedAsync(editor.User.Http, PathOf(second), Bytes(1, 4));
        await RefusedAsync(guest, asGuest, Bytes(1, 5));
        await RefusedAsync(Jos.Http, PathOf(Grandchild), Bytes(1, 6));

        // Someone else has room of their own, for the same content too.
        await AddedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(500, 1));
        (await UsedAsync(editor.Id)).ShouldBe(0);
        (await UsedAsync(Robin.Id)).ShouldBe(500);
    }

    [Fact]
    public async Task Whether_a_file_fits_can_be_asked_before_it_is_sent_by_whoever_may_add_it()
    {
        var second = await PageAsync(Notebook, "Chores");
        await AddRobinAsync();
        var viewer = await PersonAsync("Vera", WorkspaceRole.Viewer);
        var link = await MakeLinkAsync(Notebook, "editor");
        var guest = await GuestAsync(link);
        var view = await MakeLinkAsync(Notebook, "viewer");
        var reader = await GuestAsync(view);
        await AddedAsync(Jos.Http, PathOf(Grandchild), Bytes(600, 1));

        foreach (var (by, path) in new[] { (Jos.Http, PathOf(second)), (guest, $"/api/links/{link.Id}/pages/{second}/attachments") })
        {
            (await by.GetAsync($"{path}/room?size=400")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            await ExpectAsync(by.GetAsync($"{path}/room?size=401"), HttpStatusCode.Conflict, "quota_reached");
            // It can be the one that counts already.
            (await by.GetAsync($"{path}/room?size=600")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await viewer.User.Http.GetAsync($"{PathOf(second)}/room?size=1")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await reader.GetAsync($"/api/links/{view.Id}/pages/{second}/attachments/room?size=1")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Robin.User.Http.GetAsync($"{PathOf(second)}/room?size=1")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Of_ten_at_once_only_those_that_fit_go_in()
    {
        var answers = await Task.WhenAll(Enumerable.Range(1, 10).Select(i => UploadAsync(Jos.Http, PathOf(Grandchild), Bytes(300, i))));

        answers.Count(a => a.StatusCode == HttpStatusCode.Created).ShouldBe(3);
        answers.Count(a => a.StatusCode == HttpStatusCode.Conflict).ShouldBe(7);
        (await UsedAsync(Jos.UserId)).ShouldBe(900);
    }

    /// <summary>Each of them alone fits when it is looked at first, and the last look is under the lock.</summary>
    [Fact]
    public async Task A_file_that_fitted_a_moment_ago_waits_for_another_one_and_is_refused()
    {
        var second = await PageAsync(Notebook, "Chores");
        await using var db = new TestDbContextFactory(Factory.ConnectionString).CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await WorkspaceDeletion.LockOwnerAsync(db, Jos.UserId, default);
        var uploading = UploadAsync(Jos.Http, PathOf(Grandchild), Bytes(600, 1));
        await LockWaits.UntilSomethingWaitsAsync(Factory.ConnectionString, uploading);
        db.Attachments.Add(new Attachment { PageId = second, FileName = "x", ContentType = "application/octet-stream", Size = 600, Sha256 = new string('a', 64), CreatedAt = Time.GetUtcNow() });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        await ExpectAsync(uploading, HttpStatusCode.Conflict, "quota_reached");
    }

    [Fact]
    public async Task A_file_that_is_on_its_way_while_the_workspace_changes_hands_counts_for_the_new_owner()
    {
        await AddRobinAsync();
        await AddedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(900, 1));
        await using var db = new TestDbContextFactory(Factory.ConnectionString).CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await WorkspaceDeletion.LockOwnerAsync(db, Jos.UserId, default);
        var uploading = UploadAsync(Jos.Http, PathOf(Grandchild), Bytes(200, 2));
        await LockWaits.UntilSomethingWaitsAsync(Factory.ConnectionString, uploading);
        await db.Workspaces.Where(w => w.Id == WorkspaceId).ExecuteUpdateAsync(set => set.SetProperty(w => w.OwnerId, Robin.Id));
        await transaction.CommitAsync();

        await ExpectAsync(uploading, HttpStatusCode.Conflict, "quota_reached");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_that_says_it_is_too_large_is_refused_before_it_is_read(bool announced)
    {
        var second = await PageAsync(Notebook, "Chores");
        await AddedAsync(Jos.Http, PathOf(Grandchild), Bytes(600, 1));
        await using var scope = Factory.Services.CreateAsyncScope();
        var attachments = scope.ServiceProvider.GetRequiredService<AttachmentService>();
        var content = new MemoryStream(Bytes(500, 2));

        await Should.ThrowAsync<QuotaReachedException>(() => attachments.AddAsync(second, Jos.UserId, "x", content, announced ? 500 : null));

        // Without a size it is found out on the way, and not kept either.
        content.Position.ShouldBe(announced ? 0 : 500);
        FilesOnDisk().ShouldBe(1);
    }

    [Fact]
    public async Task Over_the_limit_everything_but_a_new_file_goes_on_and_making_room_helps_at_once()
    {
        var file = await AddedAsync(Jos.Http, PathOf(Sibling), Bytes(900, 1));
        await SetQuotaAsync(Jos.UserId, 100);

        await RefusedAsync(Jos.Http, PathOf(Grandchild), Bytes(1, 2));
        await PageAsync(Notebook, "Still possible");
        (await Jos.Http.GetAsync($"/api/attachments/{file}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // In the trash it still counts; deleted for good it does not, also while the stored file waits.
        await TrashAsync(Jos, Sibling);
        await RefusedAsync(Jos.Http, PathOf(Grandchild), Bytes(1, 2));
        await UseDbAsync(db => db.Pages.Where(p => p.Id == Sibling).ExecuteDeleteAsync());
        await AddedAsync(Jos.Http, PathOf(Grandchild), Bytes(100, 3));
    }

    // ---- a paste -------------------------------------------------------------------------------------------------------------

    private static async Task<AdoptedAttachments> AdoptAsync(SyncUser by, Guid pageId, params Guid[] ids)
    {
        var response = await by.Http.PostJsonAsync($"/api/pages/{pageId}/attachments/adopt", new { ids });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<AdoptedAttachments>())!;
    }

    [Fact]
    public async Task A_paste_leaves_out_what_does_not_fit_and_says_which()
    {
        var second = await PageAsync(Notebook, "Chores");
        await AddRobinAsync();
        await SetQuotaAsync(Robin.Id, 0);
        await MakeJosAMemberAsync();
        var large = await AddedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(700, 1));
        var tooMuch = await AddedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(400, 2));
        var small = await AddedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(300, 3));
        var largeAgain = await AddedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(700, 1));

        var pasted = await AdoptAsync(Jos, Grandchild, large, tooMuch, small, largeAgain);

        pasted.NoRoom.ShouldBe([tooMuch]);
        pasted.Ids.Keys.ShouldBe([large, small, largeAgain], ignoreOrder: true);
        (await UsedAsync(Jos.UserId)).ShouldBe(Limit);
        (await UseDbAsync(db => db.Attachments.CountAsync(a => a.PageId == Grandchild))).ShouldBe(3);

        // Full now, and what counts already goes on.
        var again = await AdoptAsync(Jos, second, small, tooMuch);
        again.Ids.Keys.ShouldBe([small]);
        again.NoRoom.ShouldBe([tooMuch]);
    }

    [Fact]
    public async Task Of_a_paste_the_first_that_was_asked_for_goes_in()
    {
        await AddRobinAsync();
        await SetQuotaAsync(Robin.Id, 0);
        await MakeJosAMemberAsync();
        var one = await AddedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(600, 1));
        var other = await AddedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(600, 2));

        (await AdoptAsync(Jos, Grandchild, other, one)).NoRoom.ShouldBe([one]);
        await UseDbAsync(db => db.Attachments.Where(a => a.PageId == Grandchild).ExecuteDeleteAsync());
        (await AdoptAsync(Jos, Grandchild, one, other)).NoRoom.ShouldBe([other]);
    }

    [Fact]
    public async Task A_file_that_may_not_be_read_is_left_out_of_a_paste_without_a_word()
    {
        await AddRobinAsync();
        await SetQuotaAsync(Robin.Id, 0);
        var secret = await AddedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(5000, 1));

        var pasted = await AdoptAsync(Jos, Grandchild, secret);

        pasted.Ids.ShouldBeEmpty();
        pasted.NoRoom.ShouldBeEmpty();
    }

    // ---- the limit itself ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_administrator_gives_one_person_another_limit_or_none()
    {
        await AddRobinAsync();
        async Task PutAsync(long? bytes) =>
            (await Jos.Http.PutJsonAsync($"/api/admin/people/{Robin.Id}/quota", new { bytes })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        async Task<(long? Own, long Everyone, long? Limit, AccountStorage Theirs)> SeenAsync()
        {
            var list = (await Jos.Http.GetFromJsonAsync<AccountList>("/api/admin/people"))!;
            var use = (await Jos.Http.GetFromJsonAsync<StorageUse>("/api/admin/storage"))!;
            return (list.People.Single(p => p.Id == Robin.Id).QuotaBytes, list.QuotaPerPerson, use.People.Single(p => p.Person.Id == Robin.Id).Limit,
                (await Robin.User.Http.GetFromJsonAsync<AccountStorage>("/api/account/storage"))!);
        }

        (await SeenAsync()).ShouldBe((null, Limit, Limit, new AccountStorage(0, Limit)));

        await PutAsync(2000);
        await AddedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(2000, 1));
        await RefusedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(1, 2));
        (await SeenAsync()).ShouldBe((2000, Limit, 2000, new AccountStorage(2000, 2000)));

        await PutAsync(0);
        await AddedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(1, 2));
        (await SeenAsync()).ShouldBe((0, Limit, null, new AccountStorage(2001, null)));

        await PutAsync(null);
        await RefusedAsync(Robin.User.Http, PathOf(RobinsPageId), Bytes(1, 3));
        (await SeenAsync()).ShouldBe((null, Limit, Limit, new AccountStorage(2001, Limit)));
    }

    [Fact]
    public async Task A_limit_below_zero_or_for_nobody_is_refused()
    {
        await ExpectAsync(Jos.Http.PutJsonAsync($"/api/admin/people/{Jos.UserId}/quota", new { bytes = -1 }), HttpStatusCode.BadRequest, "quota_invalid");
        await ExpectAsync(Jos.Http.PutJsonAsync($"/api/admin/people/{Guid.NewGuid()}/quota", new { bytes = 1 }), HttpStatusCode.NotFound, "account_not_found");
        await ExpectAsync(Jos.Http.PutJsonAsync("/api/admin/people/no-id/quota", new { bytes = 1 }), HttpStatusCode.NotFound, "account_not_found");
    }

    [Theory]
    [InlineData("Storage:QuotaPerPerson", "-1")]
    [InlineData("Export:MaxAtOnce", "0")]
    public async Task A_setting_that_cannot_be_is_refused_at_the_start(string name, string value)
    {
        await using var app = new InkpactFactory(await CreateDatabaseAsync(), settings: new Dictionary<string, string> { [name] = value });

        Should.Throw<InvalidOperationException>(() => app.CreateClient()).Message.ShouldContain(name);
    }

    // ---- what counts ---------------------------------------------------------------------------------------------------------

    /// <summary>The administrator's page works it out for everyone in one go, and the limit for one person: they must not differ.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task What_counts_is_what_the_storage_page_shows(int seed)
    {
        var second = await PageAsync(Notebook, "Chores");
        var random = new Random(seed);
        await AddRobinAsync();
        var sam = await PersonAsync("Sam");
        var pages = new List<Guid> { Grandchild, second, Sibling, RobinsPageId };
        foreach (var owner in new[] { Jos, Robin.User, sam.User })
        {
            var workspace = await WorkspaceAsync(owner, "More");
            pages.Add(await PageInAsync(owner, workspace, "One"));
            pages.Add(await PageInAsync(owner, workspace, "Two"));
        }

        await TrashAsync(Jos, Sibling);
        await UseDbAsync(db =>
        {
            for (var i = 0; i < 60; i++)
            {
                var content = random.Next(1, 16);
                db.Attachments.Add(new Attachment
                {
                    PageId = pages[random.Next(pages.Count)],
                    FileName = "x",
                    ContentType = "application/octet-stream",
                    // Two contents of each size.
                    Size = 100 + content / 2,
                    Sha256 = content.ToString("x64"),
                    CreatedAt = Time.GetUtcNow(),
                });
            }

            return db.SaveChangesAsync();
        });

        var shown = (await Jos.Http.GetFromJsonAsync<StorageUse>("/api/admin/storage"))!.People;

        shown.Sum(p => p.Files).ShouldBeGreaterThan(0);
        foreach (var person in shown)
        {
            (await UsedAsync(person.Person.Id)).ShouldBe(person.Files);
        }
    }

    // ---- room that is kept for an import ---------------------------------------------------------------------------------------

    [Fact]
    public async Task What_an_import_is_going_to_add_counts_until_it_ends()
    {
        var second = await PageAsync(Notebook, "Chores");
        await AddedAsync(Jos.Http, PathOf(Grandchild), Bytes(100, 1));
        var quota = Factory.Services.GetRequiredService<FileQuota>();
        var (import, other) = (Guid.NewGuid(), Guid.NewGuid());
        var coming = Bytes(500, 2);
        var files = new Dictionary<string, long> { [Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(coming))] = 500, [new string('b', 64)] = 200 };
        Task<long> ReserveAsync(Guid id, IReadOnlyDictionary<string, long> wanted) => UseDbAsync(db => quota.ReserveAsync(db, id, WorkspaceId, wanted, default));

        (await ReserveAsync(import, files)).ShouldBe(0);

        // 800 of 1,000 now. What is reserved is welcome from someone else too, and is not counted twice when it is there.
        await RefusedAsync(Jos.Http, PathOf(second), Bytes(201, 3));
        await AddedAsync(Jos.Http, PathOf(second), coming);
        await RefusedAsync(Jos.Http, PathOf(second), Bytes(201, 3));
        (await ReserveAsync(other, new Dictionary<string, long> { [new string('b', 64)] = 200, [new string('c', 64)] = 250 })).ShouldBe(50);
        await AddedAsync(Jos.Http, PathOf(second), Bytes(200, 4));

        quota.Release(import);
        await AddedAsync(Jos.Http, PathOf(second), Bytes(200, 5));
        await RefusedAsync(Jos.Http, PathOf(second), Bytes(1, 6));
    }
}
