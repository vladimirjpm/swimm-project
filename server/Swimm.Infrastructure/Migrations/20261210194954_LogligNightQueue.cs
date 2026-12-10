using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class LogligNightQueue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Sys_LogligNightQueue",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OrgCompId = table.Column<int>(type: "integer", nullable: false),
                    DayId = table.Column<int>(type: "integer", nullable: true),
                    LogligId = table.Column<int>(type: "integer", nullable: true),
                    State = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    QueuedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PagesJson = table.Column<string>(type: "text", nullable: true),
                    PagesTotal = table.Column<int>(type: "integer", nullable: false),
                    Requests = table.Column<int>(type: "integer", nullable: false),
                    Nights = table.Column<int>(type: "integer", nullable: false),
                    IdleNights = table.Column<int>(type: "integer", nullable: false),
                    LastRunAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sys_LogligNightQueue", x => x.Id);
                    table.CheckConstraint("CK_Sys_LogligNightQueue_Kind", "\"Kind\" IN ('heat-pages', 'gender-card', 'scale')");
                    table.CheckConstraint("CK_Sys_LogligNightQueue_State", "\"State\" IN ('pending', 'partial', 'done', 'gave-up')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Sys_LogligNightQueue_Kind_OrgCompId_DayId",
                table: "Sys_LogligNightQueue",
                columns: new[] { "Kind", "OrgCompId", "DayId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_Sys_LogligNightQueue_State_QueuedAt",
                table: "Sys_LogligNightQueue",
                columns: new[] { "State", "QueuedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Sys_LogligNightQueue");
        }
    }
}
