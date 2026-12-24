using Inkpact.Api.Pages;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Pages;

/// <summary>
/// What of the database goes with a page that is deleted for good (run 2.9b). The tables are read from the database, not from a list
/// here: a table that gets a foreign key to pages later fails these tests until it has a row in <see cref="FillAsync"/>.
/// </summary>
public class PageDeletionSchemaTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private sealed record Reference(string Table, string Column, string OnDelete, bool Indexed);

    private static InkpactDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<InkpactDbContext>().UseNpgsql(connectionString).Options);

    /// <summary>Every column that refers to a page, or to a workspace. Its first letter says what a deletion does: c deletes, n clears, r refuses.</summary>
    private static Task<List<Reference>> ReferencesAsync(InkpactDbContext db, string to = "pages") => db.Database.SqlQuery<Reference>($"""
        SELECT c.conrelid::regclass::text AS "Table", a.attname::text AS "Column", c.confdeltype::text AS "OnDelete",
               EXISTS (SELECT 1 FROM pg_index i WHERE i.indrelid = c.conrelid AND i.indkey[0] = c.conkey[1] AND i.indpred IS NULL) AS "Indexed"
        FROM pg_constraint c JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = c.conkey[1]
        WHERE c.contype = 'f' AND c.confrelid = {to}::regclass
        ORDER BY 1, 2
        """).ToListAsync();

    [Fact]
    public async Task Everything_that_belongs_to_a_page_goes_with_it_and_nothing_of_another_page()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        var owner = await SyncUser.SetUpAdministratorAsync(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        var workspaceId = await db.Workspaces.Select(w => w.Id).SingleAsync();
        var (doomed, below, kept, other) = await FillAsync(db, workspaceId, owner.UserId);
        Guid[] going = [doomed, below];
        var references = await ReferencesAsync(db);

        // The fixture has a row for every way a table refers to a page, or this test would prove nothing for it.
#pragma warning disable EF1002 // The names come from the database's own catalogue.
        async Task<int> CountAsync(Reference to, Guid[] pages) => await db.Database
            .SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {to.Table} WHERE {to.Column} = ANY({{0}})", pages).SingleAsync();
#pragma warning restore EF1002
        var keptBefore = new Dictionary<Reference, int>();
        foreach (var reference in references)
        {
            (await CountAsync(reference, going)).ShouldBeGreaterThan(0, $"give {reference.Table}.{reference.Column} a row in FillAsync");
            keptBefore[reference] = await CountAsync(reference, [kept, other]);
        }

        var deleted = await factory.Services.GetRequiredService<PageDeletion>()
            .DeletePageAsync(doomed, id => new AuditEvent { OccurredAt = Now, Type = AuditEventTypes.PagesDeleted, WorkspaceId = id }, default);

        (deleted.Error, deleted.Value).ShouldBe((null, 2));
        foreach (var reference in references)
        {
            (await CountAsync(reference, going)).ShouldBe(0, $"{reference.Table}.{reference.Column}");
        }

        // What another page has is all there.
        (await db.Pages.AsNoTracking().Select(p => p.Id).Order().ToListAsync()).ShouldBe(new[] { kept, other }.Order());
        foreach (var (reference, count) in keptBefore)
        {
            (await CountAsync(reference, [kept, other])).ShouldBe(count, $"{reference.Table}.{reference.Column}");
        }

        (await db.PageVersionAuthors.CountAsync()).ShouldBe(1);
        (await db.PageVersionFiles.CountAsync()).ShouldBe(1);
        (await db.LinkSessions.CountAsync()).ShouldBe(1);
        // A link in a page that stays is still in its text, so it stays in the index, to a page that is not there.
        (await db.PageLinks.Where(l => l.SourcePageId == kept && l.TargetPageId == doomed).CountAsync()).ShouldBe(1);
        // An attachment that was made from one of the deleted page.
        (await db.Attachments.CountAsync(a => a.PageId == kept)).ShouldBe(1);
        // The tag is the workspace's, and stays.
        (await db.Tags.CountAsync()).ShouldBe(1);
        // The record of the import stays: it is how the next import knows that the note was here.
        (await db.ImportItems.CountAsync(i => i.InkpactId == doomed)).ShouldBe(1);
    }

    /// <summary>The same for a whole workspace (run 2.9c): every table that knows workspaces or pages, and the workspace beside it with the same people.</summary>
    [Fact]
    public async Task Everything_that_belongs_to_a_workspace_goes_with_it_and_nothing_of_another_workspace()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        var owner = await SyncUser.SetUpAdministratorAsync(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        var kept = await db.Workspaces.Select(w => w.Id).SingleAsync();
        var member = new User { Email = "robin@example.com", DisplayName = "Robin", CreatedAt = Now };
        var doomed = new Workspace { Name = "Doomed", OwnerId = owner.UserId, CreatedAt = Now };
        db.AddRange(member, doomed, new WorkspaceMember { WorkspaceId = doomed.Id, UserId = owner.UserId, Role = WorkspaceRole.Owner, CreatedAt = Now });
        await db.SaveChangesAsync();
        foreach (var (workspaceId, hash) in new[] { (doomed.Id, 3), (kept, 1) })
        {
            // The same files in both, so that the store has each of them for two workspaces.
            await FillAsync(db, workspaceId, owner.UserId, hash);
            db.AddRange(
                new WorkspaceMember { WorkspaceId = workspaceId, UserId = member.Id, Role = WorkspaceRole.Viewer, CreatedAt = Now },
                new WorkspaceInvite
                {
                    WorkspaceId = workspaceId,
                    Email = "kim@example.com",
                    Role = WorkspaceRole.Editor,
                    TokenHash = [.. Enumerable.Repeat((byte)hash, 32)],
                    CreatedById = owner.UserId,
                    CreatedAt = Now,
                    ExpiresAt = Now.AddDays(7),
                });
            await db.SaveChangesAsync();
        }

        var references = (await ReferencesAsync(db)).Select(r => (To: "pages", Reference: r))
            .Concat((await ReferencesAsync(db, "workspaces")).Select(r => (To: "workspaces", Reference: r))).ToList();
        references.Count(r => r.To == "workspaces").ShouldBeGreaterThan(6);
#pragma warning disable EF1002 // The names come from the database's own catalogue.
        async Task<int> CountAsync((string To, Reference Reference) of, Guid workspaceId)
        {
            var ids = of.To == "workspaces" ? "{0}" : "ANY(SELECT id FROM pages WHERE workspace_id = {0})";
            return await db.Database
                .SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {of.Reference.Table} WHERE {of.Reference.Column} = {ids}", workspaceId).SingleAsync();
        }

        Task<int> AllRowsAsync(Reference of) => db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {of.Table}").SingleAsync();
#pragma warning restore EF1002
        var before = new Dictionary<(string, Reference), (int Kept, int Going, int All)>();
        foreach (var reference in references)
        {
            var counts = (await CountAsync(reference, kept), await CountAsync(reference, doomed.Id), await AllRowsAsync(reference.Reference));
            counts.Item2.ShouldBeGreaterThan(0, $"give {reference.Reference.Table}.{reference.Reference.Column} a row here or in FillAsync");
            before[reference] = counts;
        }

        var error = await factory.Services.GetRequiredService<WorkspaceDeletion>().DeleteAsync(
            doomed.Id, owner.UserId, "Doomed", () => new AuditEvent { OccurredAt = Now, Type = AuditEventTypes.WorkspaceDeleted, UserId = owner.UserId }, default);

        error.ShouldBeNull();
        foreach (var reference in references)
        {
            var (table, column) = (reference.Reference.Table, reference.Reference.Column);
            (await CountAsync(reference, kept)).ShouldBe(before[reference].Kept, $"{table}.{column}");
            // What only loses the workspace or the page keeps its row; everything else of it is gone, so nothing is left that points nowhere.
            var gone = before[reference].All - await AllRowsAsync(reference.Reference);
            gone.ShouldBe(table == "audit_events" ? -1 : before[reference].All / 2, $"{table}.{column}");
        }

        (await db.Workspaces.Select(w => w.Id).ToListAsync()).ShouldBe([kept]);
        (await db.PageVersionFiles.CountAsync()).ShouldBe(2);
        (await db.PageVersionAuthors.CountAsync()).ShouldBe(2);
        (await db.LinkSessions.CountAsync()).ShouldBe(2);
        (await db.Users.CountAsync()).ShouldBe(2);
    }

    /// <summary>
    /// An account that goes (run 2.9c): every table that knows accounts, with a row of theirs in a workspace that goes with them and in
    /// one that stays. Nothing names them afterwards, and no page of the other workspace is lost.
    /// </summary>
    [Fact]
    public async Task Nothing_refers_to_a_deleted_account_and_what_others_have_stays()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        var owner = await SyncUser.SetUpAdministratorAsync(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        var stays = await db.Workspaces.Select(w => w.Id).SingleAsync();
        var robin = new User { Email = "robin@example.com", DisplayName = "Robin", CreatedAt = Now };
        var goes = new Workspace { Name = "Robin's", OwnerId = robin.Id, CreatedAt = Now };
        var session = new Session { Id = "session", UserId = robin.Id, Ticket = [1], CreatedAt = Now, LastSeenAt = Now, ExpiresAt = Now.AddYears(1) };
        db.AddRange(
            robin,
            goes,
            session,
            new WorkspaceMember { WorkspaceId = goes.Id, UserId = robin.Id, Role = WorkspaceRole.Owner, CreatedAt = Now },
            new WorkspaceMember { WorkspaceId = stays, UserId = robin.Id, Role = WorkspaceRole.Editor, CreatedAt = Now },
            new EmailChange { TokenHash = new byte[32], UserId = robin.Id, NewEmail = "new@example.com", CreatedAt = Now, ExpiresAt = Now.AddHours(1) },
            new PasswordReset { TokenHash = new byte[32], UserId = robin.Id, CreatedAt = Now, ExpiresAt = Now.AddHours(1) },
            new PushSubscription { UserId = robin.Id, SessionId = session.Id, Endpoint = "https://push.example.com/1", P256dh = new byte[65], Auth = new byte[16], CreatedAt = Now });
        await db.SaveChangesAsync();
        await FillAsync(db, goes.Id, robin.Id, 3);
        var (doomed, below, kept, other) = await FillAsync(db, stays, robin.Id);
        WorkspaceInvite Invite(int hash, Guid by, Guid? accepted) => new()
        {
            WorkspaceId = stays,
            Email = $"{hash}@example.com",
            Role = WorkspaceRole.Viewer,
            TokenHash = [.. Enumerable.Repeat((byte)hash, 32)],
            CreatedById = by,
            AcceptedById = accepted,
            AcceptedAt = accepted is null ? null : Now,
            CreatedAt = Now,
            ExpiresAt = Now.AddDays(7),
        };
        db.AddRange(Invite(1, robin.Id, null), Invite(2, owner.UserId, robin.Id));
        await db.Attachments.ExecuteUpdateAsync(set => set.SetProperty(a => a.CreatedBy, robin.Id));
        await db.SaveChangesAsync();

        var references = await ReferencesAsync(db, "users");
        references.Count.ShouldBeGreaterThan(18);
#pragma warning disable EF1002 // The names come from the database's own catalogue.
        Task<int> CountAsync(Reference of, bool all = false) => db.Database
            .SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {of.Table} WHERE {{1}} OR {of.Column} = {{0}}", robin.Id, all).SingleAsync();
#pragma warning restore EF1002
        var before = new Dictionary<Reference, int>();
        foreach (var reference in references)
        {
            (await CountAsync(reference)).ShouldBeGreaterThan(0, $"give {reference.Table}.{reference.Column} a row here or in FillAsync");
            before[reference] = await CountAsync(reference, all: true);
        }

        var error = await factory.Services.GetRequiredService<Inkpact.Api.Account.AccountDeletion>().DeleteAsync(
            robin.Id, null, (type, person, email, workspaceId) => new AuditEvent { OccurredAt = Now, Type = type, UserId = person, Email = email, WorkspaceId = workspaceId }, default);

        error.ShouldBeNull();
        foreach (var reference in references)
        {
            (await CountAsync(reference)).ShouldBe(0, $"{reference.Table}.{reference.Column}");
            if (reference.OnDelete == "n" && reference.Table != "audit_events")
            {
                // What only loses the name is there still, for the workspace that stays.
                var left = await CountAsync(reference, all: true);
                left.ShouldBe(reference.Table == "workspace_invites" ? 1 : before[reference] / 2, $"{reference.Table}.{reference.Column}");
            }
        }

        (await db.Pages.Select(p => p.Id).ToListAsync()).ShouldBe([doomed, below, kept, other], ignoreOrder: true);
        (await db.Workspaces.Select(w => w.Id).ToListAsync()).ShouldBe([stays]);
        (await db.Users.Select(u => u.Id).ToListAsync()).ShouldBe([owner.UserId]);
    }

    [Fact]
    public async Task Every_reference_to_an_account_is_deleted_or_cleared_with_it_and_can_be_found_without_reading_the_table()
    {
        await using var db = CreateContext(await postgres.CreateMigratedDatabaseAsync());

        var references = await ReferencesAsync(db, "users");

        // Whose workspaces are given away or deleted first.
        references.Where(r => r.OnDelete is not ("c" or "n")).Select(r => $"{r.Table}.{r.Column}").ShouldBe(["workspaces.owner_id"]);
        references.Where(r => !r.Indexed).Select(r => $"{r.Table}.{r.Column}").ShouldBeEmpty();
    }

    [Fact]
    public async Task Every_reference_to_a_workspace_goes_with_it_except_its_pages_which_are_deleted_first()
    {
        await using var db = CreateContext(await postgres.CreateMigratedDatabaseAsync());

        var references = await ReferencesAsync(db, "workspaces");

        references.Where(r => r.OnDelete is not ("c" or "n")).Select(r => $"{r.Table}.{r.Column}").ShouldBe(["pages.workspace_id"]);
        // A write for a workspace that is gone is known by the name of the key it fails on.
        references.ShouldAllBe(r => r.Column == "workspace_id");
    }

    [Fact]
    public async Task Every_reference_to_a_page_goes_with_it_and_can_be_found_without_reading_the_table()
    {
        await using var db = CreateContext(await postgres.CreateMigratedDatabaseAsync());

        var references = await ReferencesAsync(db);

        references.Count.ShouldBeGreaterThan(15);
        // Only the tree refuses: a page never goes without what is below it.
        references.Where(r => r.OnDelete is not ("c" or "n")).Select(r => $"{r.Table}.{r.Column}").ShouldBe(["pages.parent_id"]);
        // A write for a page that is gone is answered with not found, and is known by the name of the key it fails on.
        references.Where(r => r.Table != "pages" && !r.Column.EndsWith("_page_id", StringComparison.Ordinal) && r.Column != "page_id").ShouldBeEmpty();
        // Deleting a page looks each of these up once for every page: without an index that reads the whole table.
        references.Where(r => !r.Indexed).Select(r => $"{r.Table}.{r.Column}").ShouldBeEmpty();
    }

    [Fact]
    public async Task What_is_in_the_trash_at_the_update_gets_its_days_from_then()
    {
        await using var db = CreateContext(await postgres.CreateDatabaseAsync());
        await db.GetService<IMigrator>().MigrateAsync("AddRefusedIndex");
        var (userId, workspaceId, trashed, live) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO users (id, email, normalized_email, display_name, created_at, is_admin) VALUES ({userId}, 'a@example.com', 'a@example.com', 'A', {Now}, false)
            """);
        await db.Database.ExecuteSqlAsync($"INSERT INTO workspaces (id, name, owner_id, created_at) VALUES ({workspaceId}, 'W', {userId}, {Now})");
        var longAgo = Now.AddYears(-1);
        foreach (var (id, key, deletedAt) in new[] { (trashed, "a0", (DateTimeOffset?)longAgo), (live, "a1", null) })
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO pages (id, workspace_id, title, sort_key, created_at, updated_at, deleted_at, is_todo, content_text, file_text, version)
                VALUES ({id}, {workspaceId}, 'Page', {key}, {longAgo}, {longAgo}, {deletedAt}::timestamptz, false, '', '', 1)
                """);
        }

        var before = DateTimeOffset.UtcNow.AddMinutes(-5);
        await db.Database.MigrateAsync();

        var pages = await db.Pages.AsNoTracking().ToDictionaryAsync(p => p.Id);
        pages[live].TrashCountsFrom.ShouldBeNull();
        (pages[trashed].DeletedAt, pages[trashed].TrashCountsFrom > before).ShouldBe((longAgo, true));
        // The job takes it neither today nor after 29 days, although it is a year in the trash.
        (await PageDeletion.TrashedBefore(db, DateTimeOffset.UtcNow.AddDays(-1)).CountAsync()).ShouldBe(0);
        (await PageDeletion.TrashedBefore(db, DateTimeOffset.UtcNow.AddMinutes(5)).Select(p => p.Id).ToListAsync()).ShouldBe([trashed]);
    }

    /// <summary>A trashed page with a page below it, two pages beside them, and for each something in every table that knows pages.</summary>
    private static async Task<(Guid Doomed, Guid Below, Guid Kept, Guid Other)> FillAsync(InkpactDbContext db, Guid workspaceId, Guid userId, int firstHash = 1)
    {
        Page NewPage(string key, Guid? parentId = null) =>
            new() { WorkspaceId = workspaceId, ParentId = parentId, Title = key, SortKey = key, CreatedAt = Now, UpdatedAt = Now };
        var doomed = NewPage("a0");
        doomed.DeletedAt = Now;
        var below = NewPage("a1", doomed.Id);
        var kept = NewPage("a2");
        var other = NewPage("a3", kept.Id);
        db.AddRange(doomed, kept);
        await db.SaveChangesAsync();
        db.AddRange(below, other);
        var tag = new Tag { WorkspaceId = workspaceId, Name = "Tag", NormalizedName = "tag", CreatedAt = Now };
        db.Add(tag);
        await db.SaveChangesAsync();

        var import = new ImportRun { WorkspaceId = workspaceId, UserId = userId, SourceType = "joplin", FileName = "a.jex", State = ImportStates.Completed, CreatedAt = Now };
        db.Add(import);
        Attachment? first = null;
        foreach (var (page, neighbour, hash) in new[] { (doomed, below, firstHash), (kept, other, firstHash + 1) })
        {
            var version = new PageVersion(page.Id, [0, 0], "Title", "", Now, userId, PageVersionKind.BeforeRestore);
            var after = new PageVersion(page.Id, [0, 0], "Title", "", Now, userId, PageVersionKind.Restore);
            var link = new LinkShare { PageId = page.Id, Role = WorkspaceRole.Viewer, TokenHash = [.. Enumerable.Repeat((byte)hash, 32)], CreatedById = userId, CreatedAt = Now };
            var attachment = new Attachment
            {
                PageId = page.Id,
                FileName = "a.txt",
                ContentType = "text/plain",
                Size = 1,
                Sha256 = new string((char)('0' + (hash % 2)), 64),
                CreatedAt = Now,
                AdoptedFromId = first?.Id,
            };
            first ??= attachment;
            db.AddRange(version, after, link, attachment);
            await db.SaveChangesAsync();
            db.AddRange(
                new PageUpdate { PageId = page.Id, UserId = userId, Data = [0, 0], CreatedAt = Now },
                new ArchivedPageUpdate { Seq = 1000 + hash, PageId = page.Id, UserId = userId, Data = [0, 0], CreatedAt = Now, ArchivedAt = Now },
                new PageSnapshot { PageId = page.Id, State = [0, 0], StateVector = [0], Watermark = 1, Version = 1, UpdateCount = 1, UpdatedAt = Now, FilesRead = true },
                new PageFile { PageId = page.Id, AttachmentId = attachment.Id },
                new PageVersionFile { VersionId = version.Id, AttachmentId = attachment.Id },
                new PageVersionAuthor { VersionId = version.Id, UserId = userId },
                new PageHistoryState { PageId = page.Id, CapturedSeq = 1, CapturedUpdates = 1 },
                new PageTitleChange { PageId = page.Id, Title = "Before", PageVersion = 1, ChangedAt = Now, ChangedBy = userId },
                new PageRestore
                {
                    OperationId = Guid.CreateVersion7(),
                    PageId = page.Id,
                    VersionId = version.Id,
                    UserId = userId,
                    BeforeVersionId = version.Id,
                    RestoreVersionId = after.Id,
                    Title = "Title",
                    PageVersion = 2,
                    CreatedAt = Now,
                },
                new PageActivity { PageId = page.Id, UserId = userId, At = Now, Kind = PageActivityKinds.Moved, FromParentId = doomed.Id, ToParentId = below.Id },
                new PageLink { SourcePageId = page.Id, TargetPageId = neighbour.Id },
                new PageTag { PageId = page.Id, TagId = tag.Id },
                new Favorite { UserId = userId, PageId = page.Id, CreatedAt = Now },
                new PageVisit { UserId = userId, PageId = page.Id, OpenedAt = Now },
                new Reminder { PageId = page.Id, UserId = userId, RemindAt = Now, CreatedAt = Now },
                new PageShare { PageId = page.Id, UserId = userId, Role = WorkspaceRole.Viewer, CreatedById = userId, CreatedAt = Now, UpdatedAt = Now },
                new LinkSession { KeyHash = [.. Enumerable.Repeat((byte)hash, 32)], LinkId = link.Id, CreatedAt = Now, ExpiresAt = Now.AddDays(1), LastSeenAt = Now },
                new ImportItem { WorkspaceId = workspaceId, SourceType = "joplin", ExternalId = $"{hash}", Kind = "note", InkpactId = page.Id, ContentHash = "", ImportId = import.Id, ImportedAt = Now },
                new AuditEvent { OccurredAt = Now, Type = AuditEventTypes.LinkCreated, UserId = userId, WorkspaceId = workspaceId, PageId = page.Id });
            await db.SaveChangesAsync();
        }

        // A link from a page that stays to one that goes, and the other way round.
        db.Add(new PageLink { SourcePageId = kept.Id, TargetPageId = doomed.Id });
        db.Add(new PageLink { SourcePageId = below.Id, TargetPageId = other.Id });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (doomed.Id, below.Id, kept.Id, other.Id);
    }
}
