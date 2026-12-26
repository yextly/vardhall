using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class PluginAnswers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "plugin_answers",
            columns: table => new
            {
                Source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Plugin = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Question = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Format = table.Column<int>(type: "integer", nullable: false),
                ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ValidUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Content = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_plugin_answers", x => new { x.Source, x.Plugin, x.Question });
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "plugin_answers");
    }
}
