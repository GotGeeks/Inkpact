using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddStoredFiles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "stored_files",
            columns: table => new
            {
                sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                size = table.Column<long>(type: "bigint", nullable: false),
                added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                unused_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stored_files", x => x.sha256);
            });

        migrationBuilder.CreateIndex(
            name: "ix_stored_files_unused_since",
            table: "stored_files",
            column: "unused_since",
            filter: "unused_since IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "stored_files");
    }
}
