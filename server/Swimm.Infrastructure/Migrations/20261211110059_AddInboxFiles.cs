using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Swimm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddInboxFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Sys_InboxFiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    ETag = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    BlobLastModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Country = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    OrgCompId = table.Column<int>(type: "integer", nullable: true),
                    LogligId = table.Column<int>(type: "integer", nullable: true),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    JobRunId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sys_InboxFiles", x => x.Id);
                    table.CheckConstraint("CK_Sys_InboxFiles_Status", "\"Status\" IN ('new', 'done', 'skipped-duplicate', 'waiting-human', 'failed')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Sys_InboxFiles_ContentHash",
                table: "Sys_InboxFiles",
                column: "ContentHash");

            migrationBuilder.CreateIndex(
                name: "IX_Sys_InboxFiles_OrgCompId",
                table: "Sys_InboxFiles",
                column: "OrgCompId");

            migrationBuilder.CreateIndex(
                name: "IX_Sys_InboxFiles_Path_ETag",
                table: "Sys_InboxFiles",
                columns: new[] { "Path", "ETag" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Sys_InboxFiles");
        }
    }
}
