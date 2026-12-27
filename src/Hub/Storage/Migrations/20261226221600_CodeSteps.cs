using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class _20261226221600_CodeSteps : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "LastCode",
            table: "accounts");

        migrationBuilder.AddColumn<long>(
            name: "LastCodeStep",
            table: "accounts",
            type: "bigint",
            nullable: true);

        // Nothing says which step the last code was from. It was at most two after the last sign-in
        migrationBuilder.Sql("""UPDATE accounts SET "LastCodeStep" = floor(extract(epoch FROM "LastSignIn") / 30) + 2 WHERE "TwoFactorEnabled" """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "LastCodeStep",
            table: "accounts");

        migrationBuilder.AddColumn<string>(
            name: "LastCode",
            table: "accounts",
            type: "character varying(10)",
            maxLength: 10,
            nullable: true);
    }
}
