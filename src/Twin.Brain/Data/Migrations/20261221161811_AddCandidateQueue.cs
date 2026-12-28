using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Twin.Brain.Data.Migrations;

/// <inheritdoc />
public partial class _20261221161811_AddCandidateQueue : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ImportJobId",
            table: "MemoryFacts",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ImportJobs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                SourceKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ImportJobs", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "MemoryCandidates",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ImportJobId = table.Column<Guid>(type: "uuid", nullable: true),
                Text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                SourceKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                SourceRef = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                Excerpt = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                Confidence = table.Column<double>(type: "double precision", nullable: false),
                Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                DuplicateOfFactId = table.Column<Guid>(type: "uuid", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ReviewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MemoryCandidates", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_MemoryFacts_ImportJobId",
            table: "MemoryFacts",
            column: "ImportJobId");

        migrationBuilder.CreateIndex(
            name: "IX_MemoryCandidates_Status_ImportJobId",
            table: "MemoryCandidates",
            columns: new[] { "Status", "ImportJobId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ImportJobs");

        migrationBuilder.DropTable(
            name: "MemoryCandidates");

        migrationBuilder.DropIndex(
            name: "IX_MemoryFacts_ImportJobId",
            table: "MemoryFacts");

        migrationBuilder.DropColumn(
            name: "ImportJobId",
            table: "MemoryFacts");
    }
}
