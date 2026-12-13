using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddAttachmentAdoptedFrom : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "adopted_from_id",
            table: "attachments",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_attachments_page_id_adopted_from_id",
            table: "attachments",
            columns: new[] { "page_id", "adopted_from_id" },
            unique: true,
            filter: "adopted_from_id IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_attachments_page_id_adopted_from_id",
            table: "attachments");

        migrationBuilder.DropColumn(
            name: "adopted_from_id",
            table: "attachments");
    }
}
