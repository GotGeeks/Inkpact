using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <summary>
/// A session is known by the SHA-256 of the key in its cookie from now on, so that a copy of the database signs nobody in (run 2.10).
/// Everyone stays signed in: the sessions that are there, and the devices that take reminders, get the hash of the key they had.
/// </summary>
public partial class HashSessionKeys : Migration
{
    /// <summary>What PostgresTicketStore.IdOf makes of a key: its SHA-256, base64url, without padding.</summary>
    private static string IdOf(string column) =>
        $"rtrim(translate(encode(sha256(convert_to({column}, 'UTF8')), 'base64'), '+/', '-_'), '=')";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_push_subscriptions_session_id",
            table: "push_subscriptions");

        migrationBuilder.Sql($"UPDATE push_subscriptions SET session_id = {IdOf("session_id")};");

        // The ticket of a session that was renewed once has the key in it too. The hash is as long as the key, so it takes its
        // place without changing anything else in the ticket.
        migrationBuilder.Sql($"""
            UPDATE sessions SET
                ticket = CASE
                    WHEN octet_length(id) = 43 AND position(convert_to(id, 'UTF8') IN ticket) > 0
                    THEN overlay(ticket PLACING convert_to({IdOf("id")}, 'UTF8') FROM position(convert_to(id, 'UTF8') IN ticket))
                    ELSE ticket
                END,
                id = {IdOf("id")};
            """);

        migrationBuilder.AddForeignKey(
            name: "fk_push_subscriptions_session_id",
            table: "push_subscriptions",
            column: "session_id",
            principalTable: "sessions",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // A hash does not turn back into its key: everyone signs in again.
        migrationBuilder.Sql("DELETE FROM sessions;");
    }
}
