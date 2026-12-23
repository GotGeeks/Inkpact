using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inkpact.Data.Migrations;

/// <inheritdoc />
public partial class AddOidcIssuer : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_users_oidc_subject",
            table: "users");

        migrationBuilder.AddColumn<string>(
            name: "oidc_issuer",
            table: "users",
            type: "character varying(512)",
            maxLength: 512,
            nullable: true);

        // Nothing in the app ever wrote a subject. One that was put there by hand names no provider, so it identifies nobody.
        migrationBuilder.Sql("UPDATE users SET oidc_subject = NULL WHERE oidc_subject IS NOT NULL;");

        migrationBuilder.CreateIndex(
            name: "ix_users_oidc_issuer_oidc_subject",
            table: "users",
            columns: new[] { "oidc_issuer", "oidc_subject" },
            unique: true,
            filter: "oidc_subject IS NOT NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_users_oidc_issuer_and_subject",
            table: "users",
            sql: "(oidc_issuer IS NULL) = (oidc_subject IS NULL)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_users_oidc_issuer_oidc_subject",
            table: "users");

        migrationBuilder.DropCheckConstraint(
            name: "ck_users_oidc_issuer_and_subject",
            table: "users");

        migrationBuilder.DropColumn(
            name: "oidc_issuer",
            table: "users");

        migrationBuilder.CreateIndex(
            name: "ix_users_oidc_subject",
            table: "users",
            column: "oidc_subject",
            unique: true,
            filter: "oidc_subject IS NOT NULL");
    }
}
