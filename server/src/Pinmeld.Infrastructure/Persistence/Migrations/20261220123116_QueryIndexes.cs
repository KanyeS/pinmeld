using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinmeld.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QueryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SiteMapRuns_OnServer_Status",
                table: "SiteMapRuns");

            migrationBuilder.CreateIndex(
                name: "IX_TrackerAccounts_Kind_ExternalUserId",
                table: "TrackerAccounts",
                columns: new[] { "Kind", "ExternalUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_SiteMapRuns_Status_StartedAt",
                table: "SiteMapRuns",
                columns: new[] { "Status", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SiteMapPages_ScreenshotKey",
                table: "SiteMapPages",
                column: "ScreenshotKey",
                filter: "\"ScreenshotKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_CreatedAt",
                table: "OutboundMessages",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_OpenIddictTokens_Subject",
                table: "OpenIddictTokens",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_OpenIddictAuthorizations_Subject",
                table: "OpenIddictAuthorizations",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_KanbanTasks_Due",
                table: "KanbanTasks",
                column: "Due");

            migrationBuilder.CreateIndex(
                name: "IX_IssueTrackerConnections_OrganizationId",
                table: "IssueTrackerConnections",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_FigmaSiteSources_WebhookId",
                table: "FigmaSiteSources",
                column: "WebhookId");

            migrationBuilder.CreateIndex(
                name: "IX_AnnotationMedia_StorageKey",
                table: "AnnotationMedia",
                column: "StorageKey");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TrackerAccounts_Kind_ExternalUserId",
                table: "TrackerAccounts");

            migrationBuilder.DropIndex(
                name: "IX_SiteMapRuns_Status_StartedAt",
                table: "SiteMapRuns");

            migrationBuilder.DropIndex(
                name: "IX_SiteMapPages_ScreenshotKey",
                table: "SiteMapPages");

            migrationBuilder.DropIndex(
                name: "IX_OutboundMessages_CreatedAt",
                table: "OutboundMessages");

            migrationBuilder.DropIndex(
                name: "IX_OpenIddictTokens_Subject",
                table: "OpenIddictTokens");

            migrationBuilder.DropIndex(
                name: "IX_OpenIddictAuthorizations_Subject",
                table: "OpenIddictAuthorizations");

            migrationBuilder.DropIndex(
                name: "IX_KanbanTasks_Due",
                table: "KanbanTasks");

            migrationBuilder.DropIndex(
                name: "IX_IssueTrackerConnections_OrganizationId",
                table: "IssueTrackerConnections");

            migrationBuilder.DropIndex(
                name: "IX_FigmaSiteSources_WebhookId",
                table: "FigmaSiteSources");

            migrationBuilder.DropIndex(
                name: "IX_AnnotationMedia_StorageKey",
                table: "AnnotationMedia");

            migrationBuilder.CreateIndex(
                name: "IX_SiteMapRuns_OnServer_Status",
                table: "SiteMapRuns",
                columns: new[] { "OnServer", "Status" });
        }
    }
}
