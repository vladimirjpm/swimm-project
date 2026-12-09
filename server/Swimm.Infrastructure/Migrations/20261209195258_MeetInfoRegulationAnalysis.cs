using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MeetInfoRegulationAnalysis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RegulationAnalysisJson",
                table: "CompetitionMeetInfos",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RegulationFileName",
                table: "CompetitionMeetInfos",
                type: "character varying(260)",
                maxLength: 260,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RegulationSource",
                table: "CompetitionMeetInfos",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RegulationAnalysisJson",
                table: "CompetitionMeetInfos");

            migrationBuilder.DropColumn(
                name: "RegulationFileName",
                table: "CompetitionMeetInfos");

            migrationBuilder.DropColumn(
                name: "RegulationSource",
                table: "CompetitionMeetInfos");
        }
    }
}
