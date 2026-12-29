using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class StoredLimits : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "limits",
            columns: table => new
            {
                Name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                Value = table.Column<decimal>(type: "numeric(9,2)", precision: 9, scale: 2, nullable: false),
                ChangedBy = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_limits", x => x.Name);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "limits");
    }
}
