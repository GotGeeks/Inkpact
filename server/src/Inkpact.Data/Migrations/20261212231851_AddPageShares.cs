using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddPageShares : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "page_id",
            table: "audit_events",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "page_shares",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                page_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_page_shares", x => x.id);
                table.ForeignKey(
                    name: "fk_page_shares_created_by_id",
                    column: x => x.created_by_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_page_shares_page_id",
                    column: x => x.page_id,
                    principalTable: "pages",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_page_shares_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_audit_events_page_id",
            table: "audit_events",
            column: "page_id");

        migrationBuilder.CreateIndex(
            name: "ix_page_shares_created_by_id",
            table: "page_shares",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_page_shares_page_id_user_id",
            table: "page_shares",
            columns: new[] { "page_id", "user_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_page_shares_user_id",
            table: "page_shares",
            column: "user_id");

        migrationBuilder.AddForeignKey(
            name: "fk_audit_events_page_id",
            table: "audit_events",
            column: "page_id",
            principalTable: "pages",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        // The roles as numbers, so that the highest grant is a MAX: none 0, viewer 1, editor 2, owner 3 (WorkspaceRole).
        migrationBuilder.Sql("""
            CREATE FUNCTION role_rank(role text) RETURNS integer LANGUAGE sql IMMUTABLE AS $$
                SELECT CASE role WHEN 'owner' THEN 3 WHEN 'editor' THEN 2 WHEN 'viewer' THEN 1 ELSE 0 END
            $$;
            """);

        // A person's role on a page (architecture, "Permission resolution"), as a role_rank: the highest of their role in the
        // page's workspace and every share to them on the page or a page above it whose creator is still a member of the
        // workspace with at least the role the share gives. 0 for a page that does not exist. Whether the page is in the
        // trash does not matter, as it does not for members. The depth cap only guards against a cycle, which the tree's
        // rules never let happen.
        migrationBuilder.Sql("""
            CREATE FUNCTION page_role(person uuid, target uuid) RETURNS integer LANGUAGE sql STABLE AS $$
                WITH RECURSIVE chain AS (
                    SELECT p.id, p.parent_id, p.workspace_id, 1 AS depth FROM pages p WHERE p.id = target
                  UNION ALL
                    SELECT a.id, a.parent_id, a.workspace_id, c.depth + 1
                    FROM pages a JOIN chain c ON a.id = c.parent_id
                    WHERE c.depth < 10000
                )
                SELECT COALESCE(MAX(grants.rank), 0) FROM (
                    SELECT role_rank(m.role) AS rank
                    FROM chain c JOIN workspace_members m ON m.workspace_id = c.workspace_id AND m.user_id = person
                    WHERE c.depth = 1
                  UNION ALL
                    SELECT role_rank(s.role)
                    FROM chain c
                    JOIN page_shares s ON s.page_id = c.id AND s.user_id = person
                    JOIN workspace_members creator ON creator.workspace_id = c.workspace_id AND creator.user_id = s.created_by_id
                    WHERE role_rank(creator.role) >= role_rank(s.role)
                ) grants
            $$;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP FUNCTION page_role(uuid, uuid);");
        migrationBuilder.Sql("DROP FUNCTION role_rank(text);");

        migrationBuilder.DropForeignKey(
            name: "fk_audit_events_page_id",
            table: "audit_events");

        migrationBuilder.DropTable(
            name: "page_shares");

        migrationBuilder.DropIndex(
            name: "ix_audit_events_page_id",
            table: "audit_events");

        migrationBuilder.DropColumn(
            name: "page_id",
            table: "audit_events");
    }
}
