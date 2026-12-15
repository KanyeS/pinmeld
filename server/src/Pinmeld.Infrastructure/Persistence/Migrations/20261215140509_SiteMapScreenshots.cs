using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinmeld.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SiteMapScreenshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "TakeScreenshots",
                table: "SiteMaps",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "Screenshots",
                table: "SiteMapRuns",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ScreenshotHeight",
                table: "SiteMapPages",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ScreenshotKey",
                table: "SiteMapPages",
                type: "TEXT",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ScreenshotWidth",
                table: "SiteMapPages",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TakeScreenshots",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "Screenshots",
                table: "SiteMapRuns");

            migrationBuilder.DropColumn(
                name: "ScreenshotHeight",
                table: "SiteMapPages");

            migrationBuilder.DropColumn(
                name: "ScreenshotKey",
                table: "SiteMapPages");

            migrationBuilder.DropColumn(
                name: "ScreenshotWidth",
                table: "SiteMapPages");
        }
    }
}
