using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inkpact.Api.Tests.History;

public class HistorySchemaTests(PostgresFixture postgres) : DatabaseTestBase(postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_new_workspace_has_the_default_policy_and_can_be_created_with_history_disabled()
    {
        await using (var db = CreateContext())
        {
            var user = new User { Email = "owner@example.com", DisplayName = "Owner", CreatedAt = Now };
            db.AddRange(
                user,
                new Workspace { Name = "Default", OwnerId = user.Id, CreatedAt = Now },
                new Workspace { Name = "Disabled", OwnerId = user.Id, CreatedAt = Now, HistoryEnabled = false });
            await db.SaveChangesAsync();
        }

        await using var read = CreateContext();
        var standard = await read.Workspaces.SingleAsync(w => w.Name == "Default");
        standard.HistoryEnabled.ShouldBeTrue();
        standard.HistoryGranularHours.ShouldBe(24);
        standard.HistoryDailyDays.ShouldBe(30);
        standard.HistoryExpiryDays.ShouldBe(365);
        standard.HistoryCapBytes.ShouldBeNull();
        (await read.Workspaces.SingleAsync(w => w.Name == "Disabled")).HistoryEnabled.ShouldBeFalse();
    }

    [Fact]
    public async Task Versions_keep_their_payload_when_the_author_goes_and_are_deleted_with_the_page()
    {
        var owner = new User { Email = "owner@example.com", DisplayName = "Owner", CreatedAt = Now };
        var author = new User { Email = "author@example.com", DisplayName = "Author", CreatedAt = Now };
        var workspace = new Workspace { Name = "Workspace", OwnerId = owner.Id, CreatedAt = Now };
        var page = new Page { WorkspaceId = workspace.Id, Title = "Current", SortKey = "a0", CreatedAt = Now, UpdatedAt = Now };
        byte[] source = [0, 0];
        var version = new PageVersion(
            page.Id, source, "Earlier", "\u00e9\U00010437", Now, author.Id, PageVersionKind.BeforeRestore, Now.AddHours(24));
        source[0] = 9;

        await using (var db = CreateContext())
        {
            db.AddRange(owner, author, workspace, page, version);
            await db.SaveChangesAsync();
            db.Users.Remove(author);
            await db.SaveChangesAsync();
        }

        await using var read = CreateContext();
        var saved = await read.PageVersions.SingleAsync();
        saved.State.ShouldBe([(byte)0, 0]);
        saved.Title.ShouldBe("Earlier");
        saved.FileText.ShouldBe("\u00e9\U00010437");
        saved.CreatedAt.ShouldBe(Now);
        saved.CreatedBy.ShouldBeNull();
        saved.Kind.ShouldBe(PageVersionKind.BeforeRestore);
        saved.ProtectedUntil.ShouldBe(Now.AddHours(24));
        saved.PayloadBytes.ShouldBe(8);
        var callerCopy = saved.State;
        callerCopy[0] = 9;
        saved.State.ShouldBe([(byte)0, 0]);
        await read.SaveChangesAsync();

        await using (var verify = CreateContext())
        {
            (await verify.PageVersions.AsNoTracking().SingleAsync()).State.ShouldBe([(byte)0, 0]);
        }

        read.Pages.Remove(await read.Pages.SingleAsync(p => p.Id == page.Id));
        await read.SaveChangesAsync();
        (await read.PageVersions.CountAsync()).ShouldBe(0);
    }
}

public class HistoryUpgradeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task An_existing_workspace_gains_default_history_settings_without_inventing_versions()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = new InkpactDbContext(new DbContextOptionsBuilder<InkpactDbContext>().UseNpgsql(connectionString).Options);
        var before = db.Database.GetMigrations().Single(m => m.EndsWith("_AddFavoritesAndVisits", StringComparison.Ordinal));
        await db.GetService<IMigrator>().MigrateAsync(before);

        var userId = Guid.NewGuid();
        var workspaceId = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO users (id, email, normalized_email, display_name, created_at, is_admin)
            VALUES ({userId}, 'old@example.com', 'old@example.com', 'Old', now(), true)
            """);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO workspaces (id, name, owner_id, created_at)
            VALUES ({workspaceId}, 'Old workspace', {userId}, now())
            """);

        await db.Database.MigrateAsync();

        var workspace = await db.Workspaces.AsNoTracking().SingleAsync();
        workspace.HistoryEnabled.ShouldBeTrue();
        workspace.HistoryGranularHours.ShouldBe(24);
        workspace.HistoryDailyDays.ShouldBe(30);
        workspace.HistoryExpiryDays.ShouldBe(365);
        workspace.HistoryCapBytes.ShouldBeNull();
        (await db.PageVersions.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Versions_from_before_their_authors_were_kept_stay_as_they_are_and_name_nobody()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = new InkpactDbContext(new DbContextOptionsBuilder<InkpactDbContext>().UseNpgsql(connectionString).Options);
        await db.GetService<IMigrator>().MigrateAsync("ReminderPerPersonAndRetries");
        var now = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        // In SQL, as the model has columns that come later.
        var userId = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO users (id, email, normalized_email, display_name, created_at, is_admin)
            VALUES ({userId}, 'old@example.com', 'old@example.com', 'Old', {now}, false)
            """);
        var workspace = new Workspace { Name = "Old", OwnerId = userId, CreatedAt = now };
        var page = new Page { WorkspaceId = workspace.Id, Title = "Old", SortKey = "a0", CreatedAt = now, UpdatedAt = now };
        await db.Database.ExecuteSqlAsync($"INSERT INTO workspaces (id, name, owner_id, created_at) VALUES ({workspace.Id}, {workspace.Name}, {userId}, {now})");
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO pages (id, workspace_id, title, sort_key, created_at, updated_at, is_todo, content_text, file_text, version)
            VALUES ({page.Id}, {workspace.Id}, 'Old', 'a0', {now}, {now}, false, '', '', 1)
            """);
        var versionId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO page_versions (id, page_id, state, title, file_text, created_at, created_by, kind, payload_bytes)
            VALUES ({versionId}, {page.Id}, {new byte[] { 0, 0 }}, 'Old', '', {now}, {userId}, 'rename', 2)
            """);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO page_history_state (page_id, captured_seq, captured_updates, failed_attempts, waiting_attempts)
            VALUES ({page.Id}, 4, 3, 0, 0)
            """);
        // A page whose versions are all gone, one whose newest went while a protected one stayed, and one that is protected and whole.
        var (gone, outlived, whole) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        foreach (var id in new[] { gone, outlived, whole })
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO pages (id, workspace_id, title, sort_key, created_at, updated_at, is_todo, content_text, file_text, version)
                VALUES ({id}, {workspace.Id}, 'Other', {id.ToString()}, {now}, {now}, false, '', '', 1)
                """);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO page_history_state (page_id, captured_seq, captured_updates, failed_attempts, waiting_attempts)
                VALUES ({id}, 9, 2, 0, 0)
                """);
        }

        foreach (var (id, seq) in new[] { (outlived, 8L), (whole, 9L) })
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO page_versions (id, page_id, state, title, file_text, created_at, kind, payload_bytes, protected_until, content_seq)
                VALUES ({Guid.CreateVersion7()}, {id}, {new byte[] { 0, 0 }}, 'Other', '', {now}, 'before_restore', 2, {now}, {seq})
                """);
        }

        await db.Database.MigrateAsync();

        var version = await db.PageVersions.AsNoTracking().SingleAsync(v => v.PageId == page.Id);
        (version.Id, version.Title, version.CreatedBy, version.AuthorsComplete).ShouldBe((versionId, "Old", userId, false));
        (await db.PageVersionAuthors.CountAsync()).ShouldBe(0);
        // Their next version holds what the removed ones held.
        (await db.PageHistoryStates.Where(s => s.AuthorsMissing).Select(s => s.PageId).ToListAsync()).ShouldBe([gone, outlived], ignoreOrder: true);
        var state = await db.PageHistoryStates.AsNoTracking().SingleAsync(s => s.PageId == page.Id);
        (state.CapturedSeq, state.CapturedUpdates, state.AuthorsMissing).ShouldBe((4, 3, false));

        // And back: nothing of the page or its history goes with the columns.
        await db.GetService<IMigrator>().MigrateAsync("ReminderPerPersonAndRetries");
        (await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM page_versions").SingleAsync()).ShouldBe(3);
    }
}
