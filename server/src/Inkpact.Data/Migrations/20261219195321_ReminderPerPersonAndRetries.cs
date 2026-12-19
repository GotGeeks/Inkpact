using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class ReminderPerPersonAndRetries : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_reminders_page_id",
            table: "reminders");

        migrationBuilder.AddColumn<int>(
            name: "attempts",
            table: "reminders",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "next_attempt_at",
            table: "reminders",
            type: "timestamp with time zone",
            nullable: true);

        // One reminder per person per page from now on (run 2.6): of any two, the newest stays. Only the import made reminders
        // before; its re-import could add a second when the first had drifted from the due date.
        migrationBuilder.Sql("""
            DELETE FROM reminders r
            USING reminders newer
            WHERE newer.page_id = r.page_id AND newer.user_id = r.user_id
              AND (newer.created_at, newer.id) > (r.created_at, r.id);
            """);

        migrationBuilder.CreateIndex(
            name: "ix_reminders_page_id_user_id",
            table: "reminders",
            columns: new[] { "page_id", "user_id" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_reminders_page_id_user_id",
            table: "reminders");

        migrationBuilder.DropColumn(
            name: "attempts",
            table: "reminders");

        migrationBuilder.DropColumn(
            name: "next_attempt_at",
            table: "reminders");

        migrationBuilder.CreateIndex(
            name: "ix_reminders_page_id",
            table: "reminders",
            column: "page_id");
    }
}
