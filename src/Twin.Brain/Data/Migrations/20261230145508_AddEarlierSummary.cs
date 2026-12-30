using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Twin.Brain.Data.Migrations;

/// <inheritdoc />
public partial class _20261230145508_AddEarlierSummary : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "EarlierSummary",
            table: "Conversations",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SummarisedUpTo",
            table: "Conversations",
            type: "integer",
            nullable: false,
            defaultValue: 0);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "EarlierSummary",
            table: "Conversations");

        migrationBuilder.DropColumn(
            name: "SummarisedUpTo",
            table: "Conversations");
    }
}
