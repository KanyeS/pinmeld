using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinmeld.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SiteMapServerRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LoginHeaderName",
                table: "SiteMaps",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LoginHeaderValue",
                table: "SiteMaps",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LoginKind",
                table: "SiteMaps",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "none");

            migrationBuilder.AddColumn<string>(
                name: "LoginPassword",
                table: "SiteMaps",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LoginTotp",
                table: "SiteMaps",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LoginUrl",
                table: "SiteMaps",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LoginUsername",
                table: "SiteMaps",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextRunAt",
                table: "SiteMaps",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Schedule",
                table: "SiteMaps",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "none");

            migrationBuilder.AddColumn<int>(
                name: "ScheduleDay",
                table: "SiteMaps",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ScheduleMaxPages",
                table: "SiteMaps",
                type: "INTEGER",
                nullable: false,
                defaultValue: 200);

            migrationBuilder.AddColumn<int>(
                name: "ScheduleMinute",
                table: "SiteMaps",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ScheduleTimeZone",
                table: "SiteMaps",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "UTC");

            migrationBuilder.AddColumn<Guid>(
                name: "ScheduledByUserId",
                table: "SiteMaps",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ServerOrigin",
                table: "SiteMaps",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VerifyToken",
                table: "SiteMaps",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ClaimedAt",
                table: "SiteMapRuns",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "OnServer",
                table: "SiteMapRuns",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "StopRequested",
                table: "SiteMapRuns",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_SiteMaps_NextRunAt",
                table: "SiteMaps",
                column: "NextRunAt");

            migrationBuilder.CreateIndex(
                name: "IX_SiteMapRuns_OnServer_Status",
                table: "SiteMapRuns",
                columns: new[] { "OnServer", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SiteMaps_NextRunAt",
                table: "SiteMaps");

            migrationBuilder.DropIndex(
                name: "IX_SiteMapRuns_OnServer_Status",
                table: "SiteMapRuns");

            migrationBuilder.DropColumn(
                name: "LoginHeaderName",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "LoginHeaderValue",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "LoginKind",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "LoginPassword",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "LoginTotp",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "LoginUrl",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "LoginUsername",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "NextRunAt",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "Schedule",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "ScheduleDay",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "ScheduleMaxPages",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "ScheduleMinute",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "ScheduleTimeZone",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "ScheduledByUserId",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "ServerOrigin",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "VerifyToken",
                table: "SiteMaps");

            migrationBuilder.DropColumn(
                name: "ClaimedAt",
                table: "SiteMapRuns");

            migrationBuilder.DropColumn(
                name: "OnServer",
                table: "SiteMapRuns");

            migrationBuilder.DropColumn(
                name: "StopRequested",
                table: "SiteMapRuns");
        }
    }
}
