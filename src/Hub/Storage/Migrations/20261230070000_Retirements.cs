using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class Retirements : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "RetiredAt",
            table: "builds",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RetiredBy",
            table: "builds",
            type: "character varying(300)",
            maxLength: 300,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "RetiredImport",
            table: "builds",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RetiredLines",
            table: "builds",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "RetirementsTakenOverAt",
            table: "expiry",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "RetiredAt",
            table: "builds");

        migrationBuilder.DropColumn(
            name: "RetiredBy",
            table: "builds");

        migrationBuilder.DropColumn(
            name: "RetiredImport",
            table: "builds");

        migrationBuilder.DropColumn(
            name: "RetiredLines",
            table: "builds");

        migrationBuilder.DropColumn(
            name: "RetirementsTakenOverAt",
            table: "expiry");
    }
}
