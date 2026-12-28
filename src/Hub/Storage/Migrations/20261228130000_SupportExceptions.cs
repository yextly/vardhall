using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class SupportExceptions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "support_exceptions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Cause = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                EndedBy = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                Environments = table.Column<List<string>>(type: "text[]", nullable: false),
                IsEverywhere = table.Column<bool>(type: "boolean", nullable: false),
                Line = table.Column<string>(type: "text", nullable: false),
                MadeAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                MadeBy = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                Measures = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                Product = table.Column<string>(type: "text", nullable: false),
                Reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                ReplacedBy = table.Column<Guid>(type: "uuid", nullable: true),
                RequiredUntil = table.Column<DateOnly>(type: "date", nullable: false),
                Responsible = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                ReviewOn = table.Column<DateOnly>(type: "date", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_support_exceptions", x => x.Id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "support_exceptions");
    }
}
