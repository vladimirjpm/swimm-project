using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPointRuleCountry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CountryId",
                table: "PointRulesSwimmers",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CountryId",
                table: "PointRulesClubs",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PointRulesSwimmers_CountryId",
                table: "PointRulesSwimmers",
                column: "CountryId");

            migrationBuilder.CreateIndex(
                name: "IX_PointRulesClubs_CountryId",
                table: "PointRulesClubs",
                column: "CountryId");

            migrationBuilder.AddForeignKey(
                name: "FK_PointRulesClubs_Countries_CountryId",
                table: "PointRulesClubs",
                column: "CountryId",
                principalTable: "Countries",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_PointRulesSwimmers_Countries_CountryId",
                table: "PointRulesSwimmers",
                column: "CountryId",
                principalTable: "Countries",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // Все правила, что есть в базе до этой миграции, — израильские (решение Влада 21.12.2026:
            // страна у системы очков понадобилась с первыми соревнованиями России). Нет страны ISR в
            // справочнике (чистая база) — колонка остаётся пустой.
            migrationBuilder.Sql(@"
UPDATE ""PointRulesClubs"" SET ""CountryId"" = (SELECT ""Id"" FROM ""Countries"" WHERE ""CountryCode"" = 'ISR') WHERE ""CountryId"" IS NULL;
UPDATE ""PointRulesSwimmers"" SET ""CountryId"" = (SELECT ""Id"" FROM ""Countries"" WHERE ""CountryCode"" = 'ISR') WHERE ""CountryId"" IS NULL;
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PointRulesClubs_Countries_CountryId",
                table: "PointRulesClubs");

            migrationBuilder.DropForeignKey(
                name: "FK_PointRulesSwimmers_Countries_CountryId",
                table: "PointRulesSwimmers");

            migrationBuilder.DropIndex(
                name: "IX_PointRulesSwimmers_CountryId",
                table: "PointRulesSwimmers");

            migrationBuilder.DropIndex(
                name: "IX_PointRulesClubs_CountryId",
                table: "PointRulesClubs");

            migrationBuilder.DropColumn(
                name: "CountryId",
                table: "PointRulesSwimmers");

            migrationBuilder.DropColumn(
                name: "CountryId",
                table: "PointRulesClubs");
        }
    }
}
