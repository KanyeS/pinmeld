using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinmeld.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WelcomeGuide : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "WelcomedAt",
                table: "Users",
                type: "TEXT",
                nullable: true);

            // People who were here before the welcome guide existed already know their way round: only new people get it.
            migrationBuilder.Sql("UPDATE \"Users\" SET \"WelcomedAt\" = \"CreatedAt\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WelcomedAt",
                table: "Users");
        }
    }
}
