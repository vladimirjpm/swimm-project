using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddResultRanksAndCompetitionSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AchievedRank",
                table: "Results",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EntryRank",
                table: "Results",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SeriesPoints",
                table: "Results",
                type: "numeric(8,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceExternalKey",
                table: "Competitions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceKey",
                table: "Competitions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AchievedRank",
                table: "Results");

            migrationBuilder.DropColumn(
                name: "EntryRank",
                table: "Results");

            migrationBuilder.DropColumn(
                name: "SeriesPoints",
                table: "Results");

            migrationBuilder.DropColumn(
                name: "SourceExternalKey",
                table: "Competitions");

            migrationBuilder.DropColumn(
                name: "SourceKey",
                table: "Competitions");
        }
    }
}
