using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddVersionAuthors : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "authors_complete",
            table: "page_versions",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "authors_missing",
            table: "page_history_state",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "page_version_authors",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                version_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                is_guest = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_page_version_authors", x => x.id);
                table.CheckConstraint("ck_page_version_authors_guest", "not (is_guest and user_id is not null)");
                table.ForeignKey(
                    name: "fk_page_version_authors_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_page_version_authors_version_id",
                    column: x => x.version_id,
                    principalTable: "page_versions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_page_version_authors_user_id",
            table: "page_version_authors",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_page_version_authors_version_id_user_id",
            table: "page_version_authors",
            columns: new[] { "version_id", "user_id" },
            unique: true);

        // A page whose newest version was already removed (by the retention or a cap): its next version holds edits of
        // before the upgrade, whose authors are not known. An older version outlives a newer one only when it was protected.
        migrationBuilder.Sql("""
            UPDATE page_history_state s SET authors_missing = true
            WHERE s.captured_updates > 0 AND NOT EXISTS (
                SELECT 1 FROM page_versions v
                WHERE v.page_id = s.page_id AND (v.protected_until IS NULL OR v.content_seq >= s.captured_seq))
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "page_version_authors");

        migrationBuilder.DropColumn(
            name: "authors_complete",
            table: "page_versions");

        migrationBuilder.DropColumn(
            name: "authors_missing",
            table: "page_history_state");
    }
}
