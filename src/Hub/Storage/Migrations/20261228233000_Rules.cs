using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class Rules : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "attacks",
            columns: table => new
            {
                Number = table.Column<string>(type: "text", nullable: false),
                SeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_attacks", x => x.Number);
            });

        migrationBuilder.CreateTable(
            name: "rules",
            columns: table => new
            {
                Kind = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                Mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                ChangedBy = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_rules", x => x.Kind);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "attacks");

        migrationBuilder.DropTable(
            name: "rules");
    }
}
