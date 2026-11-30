using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MediaDock.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFavoriteAvailabilityNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "favorite_availability_notifications",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    torrent_release_id = table.Column<long>(type: "bigint", nullable: false),
                    imdb_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_favorite_availability_notifications", x => x.id);
                    table.ForeignKey(
                        name: "FK_favorite_availability_notifications_imdb_titles_imdb_id",
                        column: x => x.imdb_id,
                        principalTable: "imdb_titles",
                        principalColumn: "imdb_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_favorite_availability_notifications_torrent_releases_torren~",
                        column: x => x.torrent_release_id,
                        principalTable: "torrent_releases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_favorite_availability_notifications_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_favorite_availability_notifications_imdb_id",
                table: "favorite_availability_notifications",
                column: "imdb_id");

            migrationBuilder.CreateIndex(
                name: "IX_favorite_availability_notifications_sent_at_created_at",
                table: "favorite_availability_notifications",
                columns: new[] { "sent_at", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_favorite_availability_notifications_torrent_release_id",
                table: "favorite_availability_notifications",
                column: "torrent_release_id");

            migrationBuilder.CreateIndex(
                name: "IX_favorite_availability_notifications_user_id_torrent_release~",
                table: "favorite_availability_notifications",
                columns: new[] { "user_id", "torrent_release_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "favorite_availability_notifications");
        }
    }
}
