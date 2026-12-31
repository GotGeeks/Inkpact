using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddFolders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "kind",
            table: "pages",
            type: "character varying(16)",
            maxLength: 16,
            nullable: false,
            defaultValue: "page");

        migrationBuilder.AddCheckConstraint(
            name: "ck_pages_kind",
            table: "pages",
            sql: "kind IN ('page', 'folder')");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_pages_kind",
            table: "pages");

        migrationBuilder.DropColumn(
            name: "kind",
            table: "pages");
    }
}
