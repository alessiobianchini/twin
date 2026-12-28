using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Twin.Brain.Data.Migrations;

/// <inheritdoc />
public partial class _20261222225934_AddFactSupersededBy : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "SupersededById",
            table: "MemoryFacts",
            type: "uuid",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "SupersededById",
            table: "MemoryFacts");
    }
}
