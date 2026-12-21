using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSourceEventDocs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Sys_SourceDocuments_Kind",
                table: "Sys_SourceDocuments");

            migrationBuilder.AddColumn<DateTime>(
                name: "EventPageCheckedAt",
                table: "Sys_SourceCompetitions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sys_SourceDocuments_Kind",
                table: "Sys_SourceDocuments",
                sql: "\"Kind\" IN ('final-protocol', 'online-results', 'lenex', 'other', 'regulations', 'statute', 'entry-list', 'timing', 'event-other')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Прежний CHECK новых видов не знает: их строки журнала убираем (файлы на складе остаются).
            migrationBuilder.Sql("""DELETE FROM "Sys_SourceDocuments" WHERE "Kind" IN ('regulations', 'statute', 'entry-list', 'timing', 'event-other');""");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Sys_SourceDocuments_Kind",
                table: "Sys_SourceDocuments");

            migrationBuilder.DropColumn(
                name: "EventPageCheckedAt",
                table: "Sys_SourceCompetitions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sys_SourceDocuments_Kind",
                table: "Sys_SourceDocuments",
                sql: "\"Kind\" IN ('final-protocol', 'online-results', 'lenex', 'other')");
        }
    }
}
