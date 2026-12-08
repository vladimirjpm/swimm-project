using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAutoPullImportVerdicts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Sys_DiscoveredCompetitions_AutoPullVerdict",
                table: "Sys_DiscoveredCompetitions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sys_DiscoveredCompetitions_AutoPullVerdict",
                table: "Sys_DiscoveredCompetitions",
                sql: "\"AutoPullVerdict\" IS NULL OR \"AutoPullVerdict\" IN ('would-take', 'blocked', 'not-finished', 'failed', 'empty', 'imported', 'import-mismatch', 'import-failed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Sys_DiscoveredCompetitions_AutoPullVerdict",
                table: "Sys_DiscoveredCompetitions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sys_DiscoveredCompetitions_AutoPullVerdict",
                table: "Sys_DiscoveredCompetitions",
                sql: "\"AutoPullVerdict\" IS NULL OR \"AutoPullVerdict\" IN ('would-take', 'blocked', 'not-finished', 'failed', 'empty')");
        }
    }
}
