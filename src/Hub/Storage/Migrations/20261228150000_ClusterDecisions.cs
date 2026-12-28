using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yextly.Vardhall.Hub.Storage.Migrations;

/// <inheritdoc />
public partial class ClusterDecisions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // A decision about a cluster was kept as one about an application. It is open again, because nobody can tell them apart
        migrationBuilder.AddColumn<bool>(
            name: "IsCluster",
            table: "decisions",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "IsCluster",
            table: "decisions");
    }
}
