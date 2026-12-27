using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class _20261227101420_Decisions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "decisions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Vulnerability = table.Column<string>(type: "text", nullable: false),
                Component = table.Column<string>(type: "text", nullable: false),
                Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Scope = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Product = table.Column<string>(type: "text", nullable: true),
                IsContainer = table.Column<bool>(type: "boolean", nullable: false),
                Version = table.Column<string>(type: "text", nullable: true),
                Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                EndsOn = table.Column<DateOnly>(type: "date", nullable: true),
                MadeBy = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                MadeAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UndoneBy = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                UndoneAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_decisions", x => x.Id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "decisions");
    }
}
