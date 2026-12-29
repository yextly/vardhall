using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class OwnRules : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "After",
            table: "audit_entries",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Before",
            table: "audit_entries",
            type: "text",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "own_rules",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                Mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Scope = table.Column<string>(type: "jsonb", nullable: false),
                ChangedBy = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_own_rules", x => x.Id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "own_rules");

        migrationBuilder.DropColumn(
            name: "After",
            table: "audit_entries");

        migrationBuilder.DropColumn(
            name: "Before",
            table: "audit_entries");
    }
}
