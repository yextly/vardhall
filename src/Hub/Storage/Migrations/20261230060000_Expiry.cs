using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class Expiry : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "AnnouncedAt",
            table: "links",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "builds",
            columns: table => new
            {
                Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Key = table.Column<string>(type: "text", nullable: false),
                Version = table.Column<string>(type: "text", nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                RenewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                RenewedBy = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                AnnouncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_builds", x => new { x.Kind, x.Key, x.Version });
            });

        migrationBuilder.CreateTable(
            name: "expiry",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false),
                Mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                ChangedBy = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LastRoundAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_expiry", x => x.Id);
            });

        migrationBuilder.Sql("""INSERT INTO expiry ("Id", "Mode") VALUES (1, 'Count')""");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "builds");

        migrationBuilder.DropTable(
            name: "expiry");

        migrationBuilder.DropColumn(
            name: "AnnouncedAt",
            table: "links");
    }
}
