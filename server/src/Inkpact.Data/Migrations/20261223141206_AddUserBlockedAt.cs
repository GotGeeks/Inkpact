using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddUserBlockedAt : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "blocked_at",
            table: "users",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_users_administrator_not_blocked",
            table: "users",
            sql: "NOT (is_admin AND blocked_at IS NOT NULL)");

        // The same function with one rule more: the link's creator is not blocked. A blocked person could otherwise go on reading,
        // or writing, through a link they made for themselves.
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION link_role(link uuid, target uuid, at timestamptz) RETURNS integer LANGUAGE sql STABLE AS $$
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
                  AND NOT EXISTS (SELECT 1 FROM users u WHERE u.id = l.created_by_id AND u.blocked_at IS NOT NULL)
                  AND EXISTS (SELECT 1 FROM chain c WHERE c.id = l.page_id AND c.workspace_id = creator.workspace_id)
                  AND NOT EXISTS (SELECT 1 FROM chain c WHERE c.deleted_at IS NOT NULL)
            $$;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // As AddLinkShares made it, before the column it reads goes.
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION link_role(link uuid, target uuid, at timestamptz) RETURNS integer LANGUAGE sql STABLE AS $$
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

        migrationBuilder.DropCheckConstraint(
            name: "ck_users_administrator_not_blocked",
            table: "users");

        migrationBuilder.DropColumn(
            name: "blocked_at",
            table: "users");
    }
}
