using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CompetitionLogligSplitsProbe : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "LogligHasSplits",
                table: "Competitions",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LogligSplitsProbeTries",
                table: "Competitions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "LogligSplitsProbedAt",
                table: "Competitions",
                type: "timestamp with time zone",
                nullable: true);

            // Бэкфилл: где промежуточные уже лежат у нас, ответ «на loglig есть» известен.
            // LogligSplitsProbedAt остаётся NULL — проба по ним не делалась.
            migrationBuilder.Sql("""UPDATE "Competitions" SET "LogligHasSplits" = true WHERE "HasSplits";""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LogligHasSplits",
                table: "Competitions");

            migrationBuilder.DropColumn(
                name: "LogligSplitsProbeTries",
                table: "Competitions");

            migrationBuilder.DropColumn(
                name: "LogligSplitsProbedAt",
                table: "Competitions");
        }
    }
}
