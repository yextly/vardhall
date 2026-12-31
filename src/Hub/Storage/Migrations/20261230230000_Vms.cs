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

        // It knows no place of this kind, and nothing that has one. Only the links to an old device have a version, and that was an application
        migrationBuilder.Sql("""
            UPDATE links AS l SET "Kind" = 'Application' WHERE "Kind" = 'Vm' AND "Version" IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM links AS o WHERE o."PlaceId" = l."PlaceId" AND o."Kind" = 'Application' AND upper(o."Name") = upper(l."Name") AND o."Version" = l."Version");
            DELETE FROM links WHERE "Kind" = 'Vm';
            DELETE FROM places WHERE "Kind" = 'Vm';
            """);

        // The version before this one knew the old devices as applications, and cannot read another kind. Of two rows, the one of the VM counts
        migrationBuilder.Sql("""
            DELETE FROM builds AS o USING builds AS b WHERE o."Kind" = 'Application' AND b."Kind" = 'Vm' AND o."Key" = b."Key" AND o."Version" = b."Version";
            UPDATE builds SET "Kind" = 'Application' WHERE "Kind" = 'Vm';
            """);

        migrationBuilder.DropColumn(
            name: "IsVm",
            table: "decisions");
    }
}
