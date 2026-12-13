using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinmeld.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PersonalVaults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PersonalUserId",
                table: "Organizations",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Organizations_PersonalUserId",
                table: "Organizations",
                column: "PersonalUserId",
                unique: true,
                filter: "\"PersonalUserId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Organizations_Users_PersonalUserId",
                table: "Organizations",
                column: "PersonalUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Organizations_Users_PersonalUserId",
                table: "Organizations");

            migrationBuilder.DropIndex(
                name: "IX_Organizations_PersonalUserId",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "PersonalUserId",
                table: "Organizations");
        }
    }
}
