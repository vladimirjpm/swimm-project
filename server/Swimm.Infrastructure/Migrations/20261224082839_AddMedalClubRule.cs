using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMedalClubRule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Правило «по медалям» (решение Влада, 24.12.2026) для зарубежных стартов, где протокол
            // очков не печатает: шкала 10000/100/1 — вес медали, чтобы серебро никогда не
            // перевесило золото. Очков клубам не даёт и наружу не выходит. ManualOnly — подбор по
            // дате его не берёт, привязывает MedalRuleAssignment при пересчёте соревнования.
            migrationBuilder.Sql("""
                SELECT setval(pg_get_serial_sequence('"PointRulesClubs"', 'Id'),
                              GREATEST((SELECT COALESCE(MAX("Id"), 1) FROM "PointRulesClubs"), 1));
                SELECT setval(pg_get_serial_sequence('"PointRulesClubsEntries"', 'Id'),
                              GREATEST((SELECT COALESCE(MAX("Id"), 1) FROM "PointRulesClubsEntries"), 1));

                INSERT INTO "PointRulesClubs"
                    ("Version", "EffectiveFrom", "Description", "Scope", "DefaultPoints", "MaxScoringPlace",
                     "RelayMultiplier", "ManualOnly", "CountryId", "ScoringMethod", "IsUnofficial", "PublicNote")
                SELECT 'medals.10000-100-1', DATE '2000-01-01',
                       'Clubs ranked by medals: gold, then silver, then bronze', 'all', 0, 3,
                       1, true, NULL, 'medals', false, NULL
                WHERE NOT EXISTS (SELECT 1 FROM "PointRulesClubs" WHERE "Version" = 'medals.10000-100-1');

                INSERT INTO "PointRulesClubsEntries" ("RuleId", "Place", "Points")
                SELECT r."Id", v.place, v.weight
                FROM "PointRulesClubs" r, (VALUES (1, 10000), (2, 100), (3, 1)) AS v(place, weight)
                WHERE r."Version" = 'medals.10000-100-1'
                  AND NOT EXISTS (SELECT 1 FROM "PointRulesClubsEntries" e WHERE e."RuleId" = r."Id");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "Competitions" SET "PointRuleClubsId" = NULL
                WHERE "PointRuleClubsId" IN (SELECT "Id" FROM "PointRulesClubs" WHERE "Version" = 'medals.10000-100-1');
                DELETE FROM "PointRulesClubs" WHERE "Version" = 'medals.10000-100-1';
                """);
        }
    }
}
