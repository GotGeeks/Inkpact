using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddFilesInUse : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "files_read",
            table: "page_versions",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "files_read",
            table: "page_snapshots",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "unused_since",
            table: "attachments",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "page_files",
            columns: table => new
            {
                page_id = table.Column<Guid>(type: "uuid", nullable: false),
                attachment_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_page_files", x => new { x.page_id, x.attachment_id });
                table.ForeignKey(
                    name: "fk_page_files_page_id",
                    column: x => x.page_id,
                    principalTable: "pages",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "page_version_files",
            columns: table => new
            {
                version_id = table.Column<Guid>(type: "uuid", nullable: false),
                attachment_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_page_version_files", x => new { x.version_id, x.attachment_id });
                table.ForeignKey(
                    name: "fk_page_version_files_version_id",
                    column: x => x.version_id,
                    principalTable: "page_versions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_page_versions_page_id",
            table: "page_versions",
            column: "page_id",
            filter: "NOT files_read");

        migrationBuilder.CreateIndex(
            name: "ix_page_snapshots_page_id",
            table: "page_snapshots",
            column: "page_id",
            filter: "NOT files_read");

        migrationBuilder.CreateIndex(
            name: "ix_attachments_unused_since",
            table: "attachments",
            column: "unused_since",
            filter: "unused_since IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_page_files_attachment_id",
            table: "page_files",
            column: "attachment_id");

        migrationBuilder.CreateIndex(
            name: "ix_page_version_files_attachment_id",
            table: "page_version_files",
            column: "attachment_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "page_files");

        migrationBuilder.DropTable(
            name: "page_version_files");

        migrationBuilder.DropIndex(
            name: "ix_page_versions_page_id",
            table: "page_versions");

        migrationBuilder.DropIndex(
            name: "ix_page_snapshots_page_id",
            table: "page_snapshots");

        migrationBuilder.DropIndex(
            name: "ix_attachments_unused_since",
            table: "attachments");

        migrationBuilder.DropColumn(
            name: "files_read",
            table: "page_versions");

        migrationBuilder.DropColumn(
            name: "files_read",
            table: "page_snapshots");

        migrationBuilder.DropColumn(
            name: "unused_since",
            table: "attachments");
    }
}
