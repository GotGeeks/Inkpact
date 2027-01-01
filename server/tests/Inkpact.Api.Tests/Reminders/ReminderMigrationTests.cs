using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inkpact.Api.Tests.Reminders;

/// <summary>
/// The migration of run 2.6 brings the reminders the import made before to the rules of the run: one per person per page, at
/// its to-do's due date, and only for a to-do with one.
/// </summary>
public class ReminderMigrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Old_reminders_become_one_per_person_at_the_due_date_of_a_to_do_that_has_one()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = new InkpactDbContext(new DbContextOptionsBuilder<InkpactDbContext>().UseNpgsql(connectionString).Options);
        var before = db.Database.GetMigrations().Single(m => m.EndsWith("_AddPushSubscriptions", StringComparison.Ordinal));
        await db.GetService<IMigrator>().MigrateAsync(before);

        var now = DateTimeOffset.UtcNow;
        var future = new DateTimeOffset(now.Year + 1, 3, 1, 9, 30, 0, TimeSpan.Zero);
        var past = new DateTimeOffset(now.Year - 1, 3, 1, 9, 30, 0, TimeSpan.Zero);
        // In SQL, as the model has columns that come later.
        var userId = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO users (id, email, normalized_email, display_name, created_at, is_admin)
            VALUES ({userId}, 'old@example.com', 'old@example.com', 'Old', {past}, false)
            """);
        var workspace = new Workspace { Name = "Old", OwnerId = userId, CreatedAt = past };
        await db.Database.ExecuteSqlAsync($"INSERT INTO workspaces (id, name, owner_id, created_at) VALUES ({workspace.Id}, {workspace.Name}, {userId}, {past})");
        Page Todo(string key, bool isTodo, DateTimeOffset? due) =>
            new() { WorkspaceId = workspace.Id, Title = key, SortKey = key, IsTodo = isTodo, DueAt = due, CreatedAt = past, UpdatedAt = past };
        var (twice, overdue, normal, undated, matching) =
            (Todo("a0", true, future), Todo("a1", true, past), Todo("a2", false, null), Todo("a3", true, null), Todo("a4", true, future));
        foreach (var page in new[] { twice, overdue, normal, undated, matching })
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO pages (id, workspace_id, title, sort_key, is_todo, due_at, created_at, updated_at)
                VALUES ({page.Id}, {page.WorkspaceId}, {page.Title}, {page.SortKey}, {page.IsTodo}, {page.DueAt}, {past}, {past})
                """);
        }

        async Task OldReminderAsync(Page page, DateTimeOffset remindAt, DateTimeOffset createdAt) =>
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO reminders (id, page_id, user_id, remind_at, delivered_at, created_at)
                VALUES ({Guid.NewGuid()}, {page.Id}, {userId}, {remindAt}, NULL, {createdAt})
                """);
        await OldReminderAsync(twice, future.AddDays(-2), past);
        await OldReminderAsync(twice, future.AddHours(-1), past.AddDays(1));
        await OldReminderAsync(overdue, past.AddHours(-2), past);
        await OldReminderAsync(normal, future, past);
        await OldReminderAsync(undated, future, past);
        await OldReminderAsync(matching, future, past);

        await db.Database.MigrateAsync();

        var reminders = await db.Reminders.AsNoTracking().ToListAsync();
        reminders.Select(r => r.PageId).Order().ShouldBe(new[] { twice.Id, overdue.Id, matching.Id }.Order(), "a normal page or one without a due date keeps none");
        reminders.Single(r => r.PageId == twice.Id).ShouldSatisfyAllConditions(
            r => r.CreatedAt.ShouldBe(past.AddDays(1), "of two, the newest stays"),
            r => r.RemindAt.ShouldBe(future, "at the due date"),
            r => r.DeliveredAt.ShouldBeNull());
        reminders.Single(r => r.PageId == overdue.Id).ShouldSatisfyAllConditions(
            r => r.RemindAt.ShouldBe(past),
            r => r.DeliveredAt.ShouldNotBeNull("a due date gone by never goes off late"),
            r => r.MailDeliveredAt.ShouldBe(r.DeliveredAt, "nor by mail (run 2.10)"));
        reminders.Single(r => r.PageId == matching.Id).ShouldSatisfyAllConditions(
            r => r.RemindAt.ShouldBe(future),
            r => r.DeliveredAt.ShouldBeNull(),
            r => r.Attempts.ShouldBe(0));
    }
}
