using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class BackfillOpenWater : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Открытая вода: площадка — поле WaterKind, бассейна нет (PoolType пуст, CHECK WK1).
            // Признак — тот же, что у WaterKinds.IsOpenWaterName (название дня или события), плюс
            // временный маркер, которым море помечали до появления поля (StandingKindOverride).
            // На проде 04.12.2026 это ровно 6 дней: события 45 (#1676–#1678) и 42 (#1693, #1694, #1547);
            // у всех стоял условный «25m» парсера.
            //
            // ⚠ StandingKindOverride НЕ снимаем: миграция накатывается ДО выката кода, и старый код
            // знает море только по этому маркеру (season best, слоты клуба). Он стал избыточным
            // (роль выводится из WaterKind и совпадает), но безвреден.
            migrationBuilder.Sql(@"
                UPDATE ""Competitions""
                   SET ""WaterKind"" = 'openwater', ""PoolType"" = ''
                 WHERE ""StandingKindOverride"" = 'openwater'
                    OR ""Name"" LIKE '%מים פתוחים%'
                    OR lower(""Name"") LIKE '%open water%'
                    OR lower(""Name"") LIKE '%openwater%'
                    OR coalesce(""SubName"", '') LIKE '%מים פתוחים%'
                    OR lower(coalesce(""SubName"", '')) LIKE '%open water%'
                    OR lower(coalesce(""SubName"", '')) LIKE '%openwater%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Возврат к условности парсера: до бэкфилла у всех морских дней стоял «25m».
            migrationBuilder.Sql(@"
                UPDATE ""Competitions""
                   SET ""WaterKind"" = 'pool', ""PoolType"" = '25m'
                 WHERE ""WaterKind"" = 'openwater';");
        }
    }
}
