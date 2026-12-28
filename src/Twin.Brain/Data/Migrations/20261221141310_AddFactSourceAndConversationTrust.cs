using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Twin.Brain.Data.Migrations;

/// <inheritdoc />
public partial class _20261221141310_AddFactSourceAndConversationTrust : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Source",
            table: "MemoryFacts",
            type: "character varying(16)",
            maxLength: 16,
            nullable: false,
            defaultValue: "Unverified");

        migrationBuilder.AddColumn<bool>(
            name: "HasUntrustedContent",
            table: "Conversations",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Source",
            table: "MemoryFacts");

        migrationBuilder.DropColumn(
            name: "HasUntrustedContent",
            table: "Conversations");
    }
}
