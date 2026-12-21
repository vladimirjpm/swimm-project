using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSourceLenexStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Sys_SourceDocuments_Kind",
                table: "Sys_SourceDocuments");

            migrationBuilder.AddColumn<DateTime>(
                name: "LenexCheckedAt",
                table: "Sys_SourceCompetitions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LenexStatus",
                table: "Sys_SourceCompetitions",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "unknown");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sys_SourceDocuments_Kind",
                table: "Sys_SourceDocuments",
                sql: "\"Kind\" IN ('final-protocol', 'online-results', 'lenex', 'other')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sys_SourceCompetitions_LenexStatus",
                table: "Sys_SourceCompetitions",
                sql: "\"LenexStatus\" IN ('unknown', 'absent', 'present', 'downloaded')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Sys_SourceDocuments_Kind",
                table: "Sys_SourceDocuments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Sys_SourceCompetitions_LenexStatus",
                table: "Sys_SourceCompetitions");

            migrationBuilder.DropColumn(
                name: "LenexCheckedAt",
                table: "Sys_SourceCompetitions");

            migrationBuilder.DropColumn(
                name: "LenexStatus",
                table: "Sys_SourceCompetitions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sys_SourceDocuments_Kind",
                table: "Sys_SourceDocuments",
                sql: "\"Kind\" IN ('final-protocol', 'online-results', 'other')");
        }
    }
}
