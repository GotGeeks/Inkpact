using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddMailReminders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "locale",
            table: "users",
            type: "character varying(35)",
            maxLength: 35,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "reminder_mail_since",
            table: "users",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "time_zone",
            table: "users",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "mail_attempts",
            table: "reminders",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "mail_delivered_at",
            table: "reminders",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "mail_next_attempt_at",
            table: "reminders",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "email_changes",
            columns: table => new
            {
                token_hash = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                new_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_email_changes", x => x.token_hash);
                table.ForeignKey(
                    name: "fk_email_changes_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        // What is behind us stays there, for mail too: set in the past, or gone off already.
        migrationBuilder.Sql("UPDATE reminders SET mail_delivered_at = delivered_at WHERE delivered_at IS NOT NULL;");

        migrationBuilder.CreateIndex(
            name: "ix_reminders_remind_at_mail",
            table: "reminders",
            column: "remind_at",
            filter: "mail_delivered_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_email_changes_user_id",
            table: "email_changes",
            column: "user_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "email_changes");

        migrationBuilder.DropIndex(
            name: "ix_reminders_remind_at_mail",
            table: "reminders");

        migrationBuilder.DropColumn(
            name: "locale",
            table: "users");

        migrationBuilder.DropColumn(
            name: "reminder_mail_since",
            table: "users");

        migrationBuilder.DropColumn(
            name: "time_zone",
            table: "users");

        migrationBuilder.DropColumn(
            name: "mail_attempts",
            table: "reminders");

        migrationBuilder.DropColumn(
            name: "mail_delivered_at",
            table: "reminders");

        migrationBuilder.DropColumn(
            name: "mail_next_attempt_at",
            table: "reminders");
    }
}
