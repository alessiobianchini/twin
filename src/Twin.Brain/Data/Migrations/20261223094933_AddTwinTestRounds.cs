using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Twin.Brain.Data.Migrations;

/// <inheritdoc />
public partial class _20261223094933_AddTwinTestRounds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "TwinTestRounds",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                PersonaVersion = table.Column<int>(type: "integer", nullable: false),
                Prompt = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                DraftA = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: false),
                DraftB = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: false),
                PersonaIsA = table.Column<bool>(type: "boolean", nullable: false),
                Choice = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                AnsweredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TwinTestRounds", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TwinTestRounds_PersonaVersion",
            table: "TwinTestRounds",
            column: "PersonaVersion");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TwinTestRounds");
    }
}
