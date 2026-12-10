using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class LogligNightQueueSplits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Sys_LogligNightQueue_Kind",
                table: "Sys_LogligNightQueue");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sys_LogligNightQueue_Kind",
                table: "Sys_LogligNightQueue",
                sql: "\"Kind\" IN ('heat-pages', 'gender-card', 'scale', 'splits')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Sys_LogligNightQueue_Kind",
                table: "Sys_LogligNightQueue");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sys_LogligNightQueue_Kind",
                table: "Sys_LogligNightQueue",
                sql: "\"Kind\" IN ('heat-pages', 'gender-card', 'scale')");
        }
    }
}
