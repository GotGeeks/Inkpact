using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddVisiblePages : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The shares to a person that count (architecture, "Permission resolution"): the creator is still a member of the
        // page's workspace with at least the role the share gives. All of them, or those in one workspace. A share on a
        // page in the trash counts too, as it does in page_role: whether the page is in the trash is asked by live_pages.
        migrationBuilder.Sql("""
            CREATE FUNCTION counting_shares(person uuid, target_workspace uuid DEFAULT NULL)
            RETURNS TABLE (share_id uuid, page_id uuid, workspace_id uuid, role text, created_at timestamptz, created_by_id uuid)
            LANGUAGE sql STABLE AS $$
                SELECT s.id, s.page_id, p.workspace_id, s.role, s.created_at, s.created_by_id
                FROM page_shares s
                JOIN pages p ON p.id = s.page_id
                JOIN workspace_members creator ON creator.workspace_id = p.workspace_id AND creator.user_id = s.created_by_id
                WHERE s.user_id = person
                  AND (target_workspace IS NULL OR p.workspace_id = target_workspace)
                  AND role_rank(creator.role) >= role_rank(s.role)
            $$;
            """);

        // The pages of a workspace that a person reaches through shares: each page a counting share names, and everything
        // below it. Trash is not looked at (as in page_role). For a person who is a member, use it only for the part the
        // shares add; visible_live_pages answers for both.
        migrationBuilder.Sql("""
            CREATE FUNCTION visible_pages(person uuid, target_workspace uuid) RETURNS TABLE (page_id uuid)
            LANGUAGE sql STABLE AS $$
                WITH RECURSIVE below AS (
                    SELECT c.page_id AS id FROM counting_shares(person, target_workspace) c
                  UNION
                    SELECT child.id FROM pages child JOIN below b ON child.parent_id = b.id
                )
                SELECT id FROM below
            $$;
            """);

        // What the tree, search, tags, favorites and recent show a person: the live pages (live_pages, AddSearch) of the
        // workspace for a member, and for anyone else only those a share reaches.
        migrationBuilder.Sql("""
            CREATE FUNCTION visible_live_pages(person uuid, target_workspace uuid) RETURNS TABLE (page_id uuid)
            LANGUAGE sql STABLE AS $$
                SELECT l.page_id FROM live_pages(target_workspace) l
                WHERE EXISTS (SELECT 1 FROM workspace_members m WHERE m.workspace_id = target_workspace AND m.user_id = person)
                   OR l.page_id IN (SELECT v.page_id FROM visible_pages(person, target_workspace) v)
            $$;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP FUNCTION visible_live_pages(uuid, uuid);");
        migrationBuilder.Sql("DROP FUNCTION visible_pages(uuid, uuid);");
        migrationBuilder.Sql("DROP FUNCTION counting_shares(uuid, uuid);");
    }
}
