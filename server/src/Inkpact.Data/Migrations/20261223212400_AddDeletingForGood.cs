using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddDeletingForGood : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "trash_counts_from",
            table: "pages",
            type: "timestamp with time zone",
            nullable: true);

        // What is in the trash now gets its full time from this moment: until this version nothing was ever deleted from the trash,
        // and on an older install nearly all of it would go in the first night.
        migrationBuilder.Sql("UPDATE pages SET trash_counts_from = now() WHERE deleted_at IS NOT NULL;");

        migrationBuilder.AddColumn<bool>(
            name: "bring_back_deleted",
            table: "imports",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "trash_counts_from",
            table: "pages");

        migrationBuilder.DropColumn(
            name: "bring_back_deleted",
            table: "imports");
    }
}
