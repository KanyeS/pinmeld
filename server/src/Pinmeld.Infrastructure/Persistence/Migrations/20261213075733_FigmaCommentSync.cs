using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinmeld.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FigmaCommentSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CommentsSyncedAt",
                table: "FigmaSiteSources",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProtectedWebhookPasscode",
                table: "FigmaSiteSources",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SiteOrigin",
                table: "FigmaSiteSources",
                type: "TEXT",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "SyncComments",
                table: "FigmaSiteSources",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SyncError",
                table: "FigmaSiteSources",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SyncSince",
                table: "FigmaSiteSources",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WebhookId",
                table: "FigmaSiteSources",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FigmaComments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    DocId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FigmaId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    AnnotationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ReplyId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Origin = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    AuthorName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    AuthorAvatarUrl = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    PostedWithUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ResolvedNoted = table.Column<bool>(type: "INTEGER", nullable: false),
                    Deleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FigmaComments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FigmaComments_Annotations_AnnotationId",
                        column: x => x.AnnotationId,
                        principalTable: "Annotations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FigmaComments_Docs_DocId",
                        column: x => x.DocId,
                        principalTable: "Docs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FigmaComments_AnnotationId",
                table: "FigmaComments",
                column: "AnnotationId");

            migrationBuilder.CreateIndex(
                name: "IX_FigmaComments_DocId_FigmaId",
                table: "FigmaComments",
                columns: new[] { "DocId", "FigmaId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FigmaComments_ReplyId",
                table: "FigmaComments",
                column: "ReplyId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FigmaComments");

            migrationBuilder.DropColumn(
                name: "CommentsSyncedAt",
                table: "FigmaSiteSources");

            migrationBuilder.DropColumn(
                name: "ProtectedWebhookPasscode",
                table: "FigmaSiteSources");

            migrationBuilder.DropColumn(
                name: "SiteOrigin",
                table: "FigmaSiteSources");

            migrationBuilder.DropColumn(
                name: "SyncComments",
                table: "FigmaSiteSources");

            migrationBuilder.DropColumn(
                name: "SyncError",
                table: "FigmaSiteSources");

            migrationBuilder.DropColumn(
                name: "SyncSince",
                table: "FigmaSiteSources");

            migrationBuilder.DropColumn(
                name: "WebhookId",
                table: "FigmaSiteSources");
        }
    }
}
