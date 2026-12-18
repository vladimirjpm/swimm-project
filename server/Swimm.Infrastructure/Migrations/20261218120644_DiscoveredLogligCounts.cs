using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DiscoveredLogligCounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LogligCountsAt",
                table: "Sys_DiscoveredCompetitions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LogligParticipants",
                table: "Sys_DiscoveredCompetitions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LogligRegistered",
                table: "Sys_DiscoveredCompetitions",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LogligCountsAt",
                table: "Sys_DiscoveredCompetitions");

            migrationBuilder.DropColumn(
                name: "LogligParticipants",
                table: "Sys_DiscoveredCompetitions");

            migrationBuilder.DropColumn(
                name: "LogligRegistered",
                table: "Sys_DiscoveredCompetitions");
        }
    }
}
