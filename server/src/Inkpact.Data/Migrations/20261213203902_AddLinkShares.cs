using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddLinkShares : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "link_shares",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                page_id = table.Column<Guid>(type: "uuid", nullable: false),
                role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                token_hash = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                password_hash = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_link_shares", x => x.id);
                table.ForeignKey(
                    name: "fk_link_shares_created_by_id",
                    column: x => x.created_by_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_link_shares_page_id",
                    column: x => x.page_id,
                    principalTable: "pages",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "link_sessions",
            columns: table => new
            {
                key_hash = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                link_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_link_sessions", x => x.key_hash);
                table.ForeignKey(
                    name: "fk_link_sessions_link_id",
                    column: x => x.link_id,
                    principalTable: "link_shares",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_link_sessions_expires_at",
            table: "link_sessions",
            column: "expires_at");

        migrationBuilder.CreateIndex(
            name: "ix_link_sessions_link_id",
            table: "link_sessions",
            column: "link_id");

        migrationBuilder.CreateIndex(
            name: "ix_link_shares_created_by_id",
            table: "link_shares",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_link_shares_page_id",
            table: "link_shares",
            column: "page_id");

        migrationBuilder.CreateIndex(
            name: "ix_link_shares_token_hash",
            table: "link_shares",
            column: "token_hash",
            unique: true);

        // What a share link gives on a page, as a role_rank (architecture, "Permission resolution"), at the moment `at`: the link's
        // role, when all of these hold, else 0. The link is not revoked and has not expired. Its creator is still a member of the
        // page's workspace with at least that role (never more than its creator has, and not at all once the creator is gone). The
        // page is the link's page or below it. No page from the page up to the top of the tree is in the trash: a guest never sees
        // the trash, and a page moved out of the shared notebook leaves the link. The time is given, not read, so the application's
        // clock decides and a test can move it. The depth cap only guards against a cycle, which the tree's rules never allow.
        migrationBuilder.Sql("""
            CREATE FUNCTION link_role(link uuid, target uuid, at timestamptz) RETURNS integer LANGUAGE sql STABLE AS $$
                WITH RECURSIVE chain AS (
                    SELECT p.id, p.parent_id, p.workspace_id, p.deleted_at, 1 AS depth FROM pages p WHERE p.id = target
                  UNION ALL
                    SELECT a.id, a.parent_id, a.workspace_id, a.deleted_at, c.depth + 1
                    FROM pages a JOIN chain c ON a.id = c.parent_id
                    WHERE c.depth < 10000
                )
                SELECT COALESCE(MAX(role_rank(l.role)), 0)
                FROM link_shares l
                JOIN workspace_members creator ON creator.user_id = l.created_by_id
                WHERE l.id = link
                  AND l.revoked_at IS NULL
                  AND (l.expires_at IS NULL OR l.expires_at > at)
                  AND role_rank(creator.role) >= role_rank(l.role)
                  AND EXISTS (SELECT 1 FROM chain c WHERE c.id = l.page_id AND c.workspace_id = creator.workspace_id)
                  AND NOT EXISTS (SELECT 1 FROM chain c WHERE c.deleted_at IS NOT NULL)
            $$;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP FUNCTION link_role(uuid, uuid, timestamptz);");

        migrationBuilder.DropTable(
            name: "link_sessions");

        migrationBuilder.DropTable(
            name: "link_shares");
    }
}
