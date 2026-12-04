using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PointRuleClubsDivisionScheme : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DivisionScheme",
                table: "PointRulesClubs",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.UpdateData(
                table: "PointRulesClubs",
                keyColumn: "Id",
                keyValue: 1,
                column: "DivisionScheme",
                value: null);

            migrationBuilder.UpdateData(
                table: "PointRulesClubs",
                keyColumn: "Id",
                keyValue: 2,
                column: "DivisionScheme",
                value: null);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DivisionScheme",
                table: "PointRulesClubs");
        }
    }
}
