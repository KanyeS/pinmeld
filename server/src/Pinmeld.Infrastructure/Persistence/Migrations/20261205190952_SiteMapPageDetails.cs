using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinmeld.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SiteMapPageDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Axe",
                table: "SiteMapPages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AxeError",
                table: "SiteMapPages",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Skeleton",
                table: "SiteMapPages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Timing",
                table: "SiteMapPages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SiteMapAudits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    DocId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Url = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    Strategy = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Scores = table.Column<string>(type: "TEXT", nullable: false),
                    Lab = table.Column<string>(type: "TEXT", nullable: false),
                    Field = table.Column<string>(type: "TEXT", nullable: true),
                    RequestedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SiteMapAudits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SiteMapAudits_Docs_DocId",
                        column: x => x.DocId,
                        principalTable: "Docs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SiteMapAudits_DocId_Url_Strategy_CreatedAt",
                table: "SiteMapAudits",
                columns: new[] { "DocId", "Url", "Strategy", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SiteMapAudits");

            migrationBuilder.DropColumn(
                name: "Axe",
                table: "SiteMapPages");

            migrationBuilder.DropColumn(
                name: "AxeError",
                table: "SiteMapPages");

            migrationBuilder.DropColumn(
                name: "Skeleton",
                table: "SiteMapPages");

            migrationBuilder.DropColumn(
                name: "Timing",
                table: "SiteMapPages");
        }
    }
}
