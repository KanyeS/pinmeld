using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinmeld.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PersonalTrackerConnections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PersonalForUserId",
                table: "IssueTrackerConnections",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_IssueTrackerConnections_ProjectId_PersonalForUserId",
                table: "IssueTrackerConnections",
                columns: new[] { "ProjectId", "PersonalForUserId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_IssueTrackerConnections_ProjectId_PersonalForUserId",
                table: "IssueTrackerConnections");

            migrationBuilder.DropColumn(
                name: "PersonalForUserId",
                table: "IssueTrackerConnections");
        }
    }
}
