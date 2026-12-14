using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaDock.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUserIgnoredEpgTitles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "user_ignored_epg_titles",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    title_id = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_ignored_epg_titles", x => new { x.user_id, x.title_id });
                    table.ForeignKey(
                        name: "FK_user_ignored_epg_titles_epg_titles_title_id",
                        column: x => x.title_id,
                        principalTable: "epg_titles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_user_ignored_epg_titles_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_user_ignored_epg_titles_title_id",
                table: "user_ignored_epg_titles",
                column: "title_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM user_ignored_epg_titles) THEN
                        RAISE EXCEPTION 'Cannot remove EPG ignores while personal choices exist.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "user_ignored_epg_titles");
        }
    }
}
