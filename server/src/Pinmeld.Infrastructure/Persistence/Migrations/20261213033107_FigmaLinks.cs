using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinmeld.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FigmaLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FigmaConnections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProtectedToken = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    TokenLogin = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    TokenExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RenderUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    AllProjects = table.Column<bool>(type: "INTEGER", nullable: false),
                    ProjectIds = table.Column<string>(type: "TEXT", maxLength: 18500, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    LastErrorAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FigmaConnections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FigmaConnections_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FigmaFileLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FeatureId = table.Column<Guid>(type: "TEXT", nullable: true),
                    FileKey = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Version = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    LastModified = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CheckedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FigmaFileLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FigmaFileLinks_ProductFeatures_FeatureId",
                        column: x => x.FeatureId,
                        principalTable: "ProductFeatures",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_FigmaFileLinks_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FigmaFrames",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    FileLinkId = table.Column<Guid>(type: "TEXT", nullable: false),
                    NodeId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Width = table.Column<double>(type: "REAL", nullable: false),
                    Height = table.Column<double>(type: "REAL", nullable: false),
                    PagePatterns = table.Column<string>(type: "TEXT", maxLength: 25050, nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    ImageKey = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    RenderedVersion = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    RenderedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FigmaFrames", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FigmaFrames_FigmaFileLinks_FileLinkId",
                        column: x => x.FileLinkId,
                        principalTable: "FigmaFileLinks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FigmaConnections_OrganizationId",
                table: "FigmaConnections",
                column: "OrganizationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FigmaFileLinks_FeatureId",
                table: "FigmaFileLinks",
                column: "FeatureId");

            migrationBuilder.CreateIndex(
                name: "IX_FigmaFileLinks_OrganizationId",
                table: "FigmaFileLinks",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_FigmaFileLinks_ProjectId_FileKey",
                table: "FigmaFileLinks",
                columns: new[] { "ProjectId", "FileKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FigmaFrames_FileLinkId_NodeId",
                table: "FigmaFrames",
                columns: new[] { "FileLinkId", "NodeId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FigmaConnections");

            migrationBuilder.DropTable(
                name: "FigmaFrames");

            migrationBuilder.DropTable(
                name: "FigmaFileLinks");
        }
    }
}
