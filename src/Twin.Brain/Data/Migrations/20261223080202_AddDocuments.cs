using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Pgvector;

#nullable disable

namespace Twin.Brain.Data.Migrations;

/// <inheritdoc />
public partial class _20261223080202_AddDocuments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Documents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Chars = table.Column<int>(type: "integer", nullable: false),
                ChunkCount = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Documents", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DocumentChunks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                Ordinal = table.Column<int>(type: "integer", nullable: false),
                Section = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                Text = table.Column<string>(type: "text", nullable: false),
                Embedding = table.Column<Vector>(type: "vector", nullable: true),
                EmbeddingModel = table.Column<string>(type: "text", nullable: true),
                EmbeddingDimensions = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DocumentChunks", x => x.Id);
                table.ForeignKey(
                    name: "FK_DocumentChunks_Documents_DocumentId",
                    column: x => x.DocumentId,
                    principalTable: "Documents",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DocumentChunks_DocumentId_Ordinal",
            table: "DocumentChunks",
            columns: new[] { "DocumentId", "Ordinal" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DocumentChunks");

        migrationBuilder.DropTable(
            name: "Documents");
    }
}
