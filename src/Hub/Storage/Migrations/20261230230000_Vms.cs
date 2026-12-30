using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class Vms : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsVm",
            table: "decisions",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "vms",
            columns: table => new
            {
                Name = table.Column<string>(type: "text", nullable: false),
                SbomCreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Components = table.Column<int>(type: "integer", nullable: false),
                UsualComponents = table.Column<int>(type: "integer", nullable: false),
                ShortUploads = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_vms", x => x.Name);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "vms");

        // Without the column, they would be about the application with the same name
        migrationBuilder.Sql("DELETE FROM decisions WHERE \"IsVm\"");

        // The version before this one knew the old devices as applications, and cannot read another kind
        migrationBuilder.Sql("""
            UPDATE builds AS b SET "Kind" = 'Application' WHERE "Kind" = 'Vm'
                AND NOT EXISTS (SELECT 1 FROM builds AS o WHERE o."Kind" = 'Application' AND o."Key" = b."Key" AND o."Version" = b."Version");
            DELETE FROM builds WHERE "Kind" = 'Vm';
            """);

        migrationBuilder.DropColumn(
            name: "IsVm",
            table: "decisions");
    }
}
