using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSourceDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Sys_SourceCompetitions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SourceKey = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ExternalKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Country = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    City = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DateLabel = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DateStart = table.Column<DateOnly>(type: "date", nullable: true),
                    EventUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    FirstSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastPulledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sys_SourceCompetitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Sys_SourceDocuments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SourceCompetitionId = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    BlobPath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    Size = table.Column<long>(type: "bigint", nullable: true),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SourceLastModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FirstSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DownloadedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sys_SourceDocuments", x => x.Id);
                    table.CheckConstraint("CK_Sys_SourceDocuments_Kind", "\"Kind\" IN ('final-protocol', 'online-results', 'other')");
                    table.CheckConstraint("CK_Sys_SourceDocuments_Status", "\"Status\" IN ('seen', 'downloaded', 'failed', 'gone')");
                    table.ForeignKey(
                        name: "FK_Sys_SourceDocuments_Sys_SourceCompetitions_SourceCompetitio~",
                        column: x => x.SourceCompetitionId,
                        principalTable: "Sys_SourceCompetitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Sys_SourceCompetitions_SourceKey_ExternalKey",
                table: "Sys_SourceCompetitions",
                columns: new[] { "SourceKey", "ExternalKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Sys_SourceDocuments_ContentHash",
                table: "Sys_SourceDocuments",
                column: "ContentHash");

            migrationBuilder.CreateIndex(
                name: "IX_Sys_SourceDocuments_SourceCompetitionId_Url",
                table: "Sys_SourceDocuments",
                columns: new[] { "SourceCompetitionId", "Url" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Sys_SourceDocuments_Status",
                table: "Sys_SourceDocuments",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Sys_SourceDocuments");

            migrationBuilder.DropTable(
                name: "Sys_SourceCompetitions");
        }
    }
}
