using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddClubRuleScoringMethod : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsUnofficial",
                table: "PointRulesClubs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "PublicNote",
                table: "PointRulesClubs",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScoringMethod",
                table: "PointRulesClubs",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "places");

            // Сид-строки 1 и 2 получают «places» значением колонки по умолчанию — сгенерированные
            // UpdateData убраны. Правило России (решение Влада, 21.12.2026): клубного зачёта
            // организатор не ведёт, наш неофициальный зачёт — сумма очков пловцов, напечатанных
            // в протоколе. Страны RUS в базе может не быть (чистая установка) — тогда правила нет.
            migrationBuilder.Sql("""
                SELECT setval(pg_get_serial_sequence('"PointRulesClubs"', 'Id'),
                              GREATEST((SELECT COALESCE(MAX("Id"), 1) FROM "PointRulesClubs"), 1));

                INSERT INTO "PointRulesClubs"
                    ("Version", "EffectiveFrom", "Description", "Scope", "DefaultPoints", "MaxScoringPlace",
                     "RelayMultiplier", "ManualOnly", "CountryId", "ScoringMethod", "IsUnofficial", "PublicNote")
                SELECT 'rus.swimmer-points', DATE '2000-01-01',
                       'Russia: sum of swimmers'' points printed in the protocol', 'all', 0, NULL,
                       1, false, c."Id", 'swimmer-points', true,
                       'Unofficial standings: simply the sum of the swimmers'' points printed in the protocol. The organiser keeps no club standings.'
                FROM "Countries" c
                WHERE c."CountryCode" = 'RUS'
                  AND NOT EXISTS (SELECT 1 FROM "PointRulesClubs" WHERE "Version" = 'rus.swimmer-points');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DELETE FROM "PointRulesClubs" WHERE "Version" = 'rus.swimmer-points';""");

            migrationBuilder.DropColumn(
                name: "IsUnofficial",
                table: "PointRulesClubs");

            migrationBuilder.DropColumn(
                name: "PublicNote",
                table: "PointRulesClubs");

            migrationBuilder.DropColumn(
                name: "ScoringMethod",
                table: "PointRulesClubs");
        }
    }
}
