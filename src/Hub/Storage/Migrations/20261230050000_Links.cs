using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class Links : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LinksTakenOverAt",
            table: "installation",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "places",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                IsKindKnown = table.Column<bool>(type: "boolean", nullable: false),
                LastFile = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_places", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "links",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                PlaceId = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                Version = table.Column<string>(type: "text", nullable: true),
                DataFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                RenewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                RenewedBy = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_links", x => x.Id);
                table.ForeignKey(
                    name: "FK_links_places_PlaceId",
                    column: x => x.PlaceId,
                    principalTable: "places",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_links_PlaceId",
            table: "links",
            column: "PlaceId");

        migrationBuilder.CreateIndex(
            name: "IX_places_Name",
            table: "places",
            column: "Name",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "links");

        migrationBuilder.DropTable(
            name: "places");

        migrationBuilder.DropColumn(
            name: "LinksTakenOverAt",
            table: "installation");
    }
}
