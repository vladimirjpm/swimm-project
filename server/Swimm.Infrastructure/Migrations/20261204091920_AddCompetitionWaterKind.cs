using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCompetitionWaterKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "WaterKind",
                table: "Competitions",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "pool");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Competitions_WaterKind_PoolType",
                table: "Competitions",
                sql: "(\"WaterKind\" = 'openwater' AND \"PoolType\" = '') OR (\"WaterKind\" = 'pool' AND \"PoolType\" <> '')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Competitions_WaterKind_PoolType",
                table: "Competitions");

            migrationBuilder.DropColumn(
                name: "WaterKind",
                table: "Competitions");
        }
    }
}
