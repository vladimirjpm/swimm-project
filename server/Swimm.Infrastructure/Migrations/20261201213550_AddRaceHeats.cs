using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRaceHeats : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_LanePlanEvents_Kind",
                table: "Sys_LanePlanEvents");

            migrationBuilder.AddColumn<int>(
                name: "HeatNo",
                table: "Sys_LanePlanSwimmers",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RaceOptOut",
                table: "Sys_HubGroupTrainingRsvps",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_LanePlanSwimmers_HeatNo",
                table: "Sys_LanePlanSwimmers",
                sql: "\"HeatNo\" IS NULL OR (\"HeatNo\" BETWEEN 1 AND 20 AND \"LaneNo\" IS NOT NULL)");

            // Клетка сетки заплывов «план + дорожка + заплыв» — одна на пловца (потоки занятия, этап 3).
            // ОТЛОЖЕННОЕ ограничение, а не уникальный индекс модели: редактор меняет двух пловцов
            // клетками, EF шлёт два UPDATE подряд, и обычный уникальный индекс падал бы на первом.
            // Проверка идёт на COMMIT — запись плана всегда в транзакции (GroupAdvisoryLock).
            // Строки без заплыва (HeatNo NULL) друг другу не мешают: NULL в UNIQUE различны.
            migrationBuilder.Sql(
                """
                ALTER TABLE "Sys_LanePlanSwimmers"
                    ADD CONSTRAINT "UQ_LanePlanSwimmers_Cell" UNIQUE ("PlanId", "LaneNo", "HeatNo")
                    DEFERRABLE INITIALLY DEFERRED;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_LanePlanEvents_Kind",
                table: "Sys_LanePlanEvents",
                sql: "\"Kind\" IN ('published', 'going', 'cant_come', 'moved', 'not_racing', 'racing')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                ALTER TABLE "Sys_LanePlanSwimmers" DROP CONSTRAINT IF EXISTS "UQ_LanePlanSwimmers_Cell";
                """);

            // Строки ленты новых видов старому CHECK не пройдут.
            migrationBuilder.Sql(
                """
                DELETE FROM "Sys_LanePlanEvents" WHERE "Kind" IN ('not_racing', 'racing');
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_LanePlanSwimmers_HeatNo",
                table: "Sys_LanePlanSwimmers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LanePlanEvents_Kind",
                table: "Sys_LanePlanEvents");

            migrationBuilder.DropColumn(
                name: "HeatNo",
                table: "Sys_LanePlanSwimmers");

            migrationBuilder.DropColumn(
                name: "RaceOptOut",
                table: "Sys_HubGroupTrainingRsvps");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LanePlanEvents_Kind",
                table: "Sys_LanePlanEvents",
                sql: "\"Kind\" IN ('published', 'going', 'cant_come', 'moved')");
        }
    }
}
