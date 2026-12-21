using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSourceDocumentImport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ImportAttemptAt",
                table: "Sys_SourceDocuments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImportError",
                table: "Sys_SourceDocuments",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImportStatus",
                table: "Sys_SourceDocuments",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ImportedRows",
                table: "Sys_SourceDocuments",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sys_SourceDocuments_ImportStatus",
                table: "Sys_SourceDocuments",
                sql: "\"ImportStatus\" IS NULL OR \"ImportStatus\" IN ('imported', 'failed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Sys_SourceDocuments_ImportStatus",
                table: "Sys_SourceDocuments");

            migrationBuilder.DropColumn(
                name: "ImportAttemptAt",
                table: "Sys_SourceDocuments");

            migrationBuilder.DropColumn(
                name: "ImportError",
                table: "Sys_SourceDocuments");

            migrationBuilder.DropColumn(
                name: "ImportStatus",
                table: "Sys_SourceDocuments");

            migrationBuilder.DropColumn(
                name: "ImportedRows",
                table: "Sys_SourceDocuments");
        }
    }
}
