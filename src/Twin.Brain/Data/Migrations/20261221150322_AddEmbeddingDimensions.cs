using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Twin.Brain.Data.Migrations;

/// <inheritdoc />
public partial class _20261221150322_AddEmbeddingDimensions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "EmbeddingDimensions",
            table: "MemoryFacts",
            type: "integer",
            nullable: true);

        // Vectors saved before this column existed: read the length from the vector itself.
        migrationBuilder.Sql("""UPDATE "MemoryFacts" SET "EmbeddingDimensions" = vector_dims("Embedding") WHERE "Embedding" IS NOT NULL""");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "EmbeddingDimensions",
            table: "MemoryFacts");
    }
}
