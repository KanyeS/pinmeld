using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinmeld.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SiteMapDismissSelectors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DismissSelectors",
                table: "SiteMaps",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DismissSelectors",
                table: "SiteMaps");
        }
    }
}
