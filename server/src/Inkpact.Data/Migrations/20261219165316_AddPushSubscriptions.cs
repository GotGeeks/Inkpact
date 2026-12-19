using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddPushSubscriptions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "push_keys",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                public_key = table.Column<byte[]>(type: "bytea", maxLength: 65, nullable: false),
                private_key = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_push_keys", x => x.id);
                table.CheckConstraint("ck_push_keys_single", "id = 1");
            });

        migrationBuilder.CreateTable(
            name: "push_subscriptions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                session_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                endpoint = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                p256dh = table.Column<byte[]>(type: "bytea", maxLength: 65, nullable: false),
                auth = table.Column<byte[]>(type: "bytea", maxLength: 16, nullable: false),
                locale = table.Column<string>(type: "character varying(35)", maxLength: 35, nullable: false),
                origin = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_push_subscriptions", x => x.id);
                table.ForeignKey(
                    name: "fk_push_subscriptions_session_id",
                    column: x => x.session_id,
                    principalTable: "sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_push_subscriptions_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_push_subscriptions_endpoint",
            table: "push_subscriptions",
            column: "endpoint",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_push_subscriptions_session_id",
            table: "push_subscriptions",
            column: "session_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_push_subscriptions_user_id",
            table: "push_subscriptions",
            column: "user_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "push_keys");

        migrationBuilder.DropTable(
            name: "push_subscriptions");
    }
}
