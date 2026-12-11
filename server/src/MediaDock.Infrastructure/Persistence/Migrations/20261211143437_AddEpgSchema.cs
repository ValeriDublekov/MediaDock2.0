using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace MediaDock.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEpgSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "epg_channels",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    external_channel_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_epg_channels", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "epg_titles",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    title = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    normalized_name = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    automatic_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    manual_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    description = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_epg_titles", x => x.id);
                    table.CheckConstraint("ck_epg_titles_automatic_type", "automatic_type IN ('movie', 'series', 'show')");
                    table.CheckConstraint("ck_epg_titles_manual_type", "manual_type IS NULL OR manual_type IN ('movie', 'series', 'show')");
                });

            migrationBuilder.CreateTable(
                name: "epg_channel_day_coverage",
                columns: table => new
                {
                    channel_id = table.Column<long>(type: "bigint", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    available_intervals = table.Column<string>(type: "jsonb", nullable: false),
                    latest_attempt_intervals = table.Column<string>(type: "jsonb", nullable: false),
                    available_slot_count = table.Column<int>(type: "integer", nullable: false),
                    latest_attempt_slot_count = table.Column<int>(type: "integer", nullable: false),
                    rejected_count = table.Column<int>(type: "integer", nullable: false),
                    latest_attempt_job_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_epg_channel_day_coverage", x => new { x.channel_id, x.date });
                    table.CheckConstraint("ck_epg_coverage_counts", "available_slot_count >= 0 AND latest_attempt_slot_count >= 0 AND rejected_count >= 0");
                    table.ForeignKey(
                        name: "FK_epg_channel_day_coverage_background_jobs_latest_attempt_job~",
                        column: x => x.latest_attempt_job_id,
                        principalTable: "background_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_epg_channel_day_coverage_epg_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "epg_channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "epg_episodes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    title_id = table.Column<long>(type: "bigint", nullable: false),
                    season_number = table.Column<int>(type: "integer", nullable: false),
                    episode_number = table.Column<int>(type: "integer", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_epg_episodes", x => x.id);
                    table.UniqueConstraint("ak_epg_episodes_id_title_id", x => new { x.id, x.title_id });
                    table.CheckConstraint("ck_epg_episodes_numbers", "season_number >= 0 AND episode_number >= 0");
                    table.ForeignKey(
                        name: "FK_epg_episodes_epg_titles_title_id",
                        column: x => x.title_id,
                        principalTable: "epg_titles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "epg_title_keys",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    version = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    value = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    title_id = table.Column<long>(type: "bigint", nullable: false),
                    channel_id = table.Column<long>(type: "bigint", nullable: true),
                    manual_only = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_epg_title_keys", x => x.id);
                    table.CheckConstraint("ck_epg_title_keys_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_epg_title_keys_epg_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "epg_channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_epg_title_keys_epg_titles_title_id",
                        column: x => x.title_id,
                        principalTable: "epg_titles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "epg_title_observations",
                columns: table => new
                {
                    channel_id = table.Column<long>(type: "bigint", nullable: false),
                    normalized_name = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    title_id = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_epg_title_observations", x => new { x.channel_id, x.normalized_name, x.title_id });
                    table.ForeignKey(
                        name: "FK_epg_title_observations_epg_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "epg_channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_epg_title_observations_epg_titles_title_id",
                        column: x => x.title_id,
                        principalTable: "epg_titles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "epg_airings",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    channel_id = table.Column<long>(type: "bigint", nullable: false),
                    title_id = table.Column<long>(type: "bigint", nullable: false),
                    episode_id = table.Column<long>(type: "bigint", nullable: true),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    original_title = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    last_import_job_id = table.Column<long>(type: "bigint", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_epg_airings", x => x.id);
                    table.CheckConstraint("ck_epg_airings_interval", "ends_at IS NULL OR ends_at > starts_at");
                    table.CheckConstraint("ck_epg_airings_status", "status IN ('active', 'unconfirmed', 'replaced')");
                    table.ForeignKey(
                        name: "FK_epg_airings_background_jobs_last_import_job_id",
                        column: x => x.last_import_job_id,
                        principalTable: "background_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_epg_airings_epg_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "epg_channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_epg_airings_epg_episodes_episode_id_title_id",
                        columns: x => new { x.episode_id, x.title_id },
                        principalTable: "epg_episodes",
                        principalColumns: new[] { "id", "title_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_epg_airings_epg_titles_title_id",
                        column: x => x.title_id,
                        principalTable: "epg_titles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "epg_channels",
                columns: new[] { "id", "external_channel_id", "is_active", "name", "sort_order", "source" },
                values: new object[,]
                {
                    { 1L, "btv.bg", true, "bTV", 1, "harrygg" },
                    { 2L, "nova.bg", true, "Nova TV", 2, "harrygg" },
                    { 3L, "diema.bg", true, "Diema", 3, "harrygg" },
                    { 4L, "moviestar.bg", true, "MovieStar", 4, "harrygg" },
                    { 5L, "kinonova.bg", true, "KinoNova", 5, "harrygg" },
                    { 6L, "btvaction.bg", true, "bTV Action", 6, "harrygg" },
                    { 7L, "btvcinema.bg", true, "bTV Cinema", 7, "harrygg" },
                    { 8L, "btvcomedy.bg", true, "bTV Comedy", 8, "harrygg" },
                    { 9L, "btvstory.bg", true, "bTV Story", 9, "harrygg" },
                    { 10L, "discoverychannel.bg", true, "Discovery Channel", 10, "harrygg" },
                    { 11L, "natgeo.bg", true, "National Geographic", 11, "harrygg" },
                    { 12L, "history.viasat.bg", true, "Viasat History", 12, "harrygg" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_epg_airings_episode_id_title_id",
                table: "epg_airings",
                columns: new[] { "episode_id", "title_id" });

            migrationBuilder.CreateIndex(
                name: "IX_epg_airings_last_import_job_id",
                table: "epg_airings",
                column: "last_import_job_id");

            migrationBuilder.CreateIndex(
                name: "ix_epg_airings_start_channel",
                table: "epg_airings",
                columns: new[] { "starts_at", "channel_id" });

            migrationBuilder.CreateIndex(
                name: "ix_epg_airings_title_channel_start",
                table: "epg_airings",
                columns: new[] { "title_id", "channel_id", "starts_at" });

            migrationBuilder.CreateIndex(
                name: "ux_epg_airings_channel_start",
                table: "epg_airings",
                columns: new[] { "channel_id", "starts_at" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_epg_channel_day_coverage_latest_attempt_job_id",
                table: "epg_channel_day_coverage",
                column: "latest_attempt_job_id");

            migrationBuilder.CreateIndex(
                name: "ux_epg_channels_source_external_id",
                table: "epg_channels",
                columns: new[] { "source", "external_channel_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_epg_episodes_identity",
                table: "epg_episodes",
                columns: new[] { "title_id", "season_number", "episode_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_epg_title_keys_channel_id",
                table: "epg_title_keys",
                column: "channel_id");

            migrationBuilder.CreateIndex(
                name: "IX_epg_title_keys_title_id",
                table: "epg_title_keys",
                column: "title_id");

            migrationBuilder.CreateIndex(
                name: "ux_epg_title_keys_identity",
                table: "epg_title_keys",
                columns: new[] { "version", "kind", "value" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_epg_title_observations_title_id",
                table: "epg_title_observations",
                column: "title_id");

            migrationBuilder.CreateIndex(
                name: "ix_epg_titles_normalized_name",
                table: "epg_titles",
                column: "normalized_name");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM epg_titles)
                        OR EXISTS (SELECT 1 FROM epg_channel_day_coverage)
                        OR EXISTS (
                            (SELECT id, source, external_channel_id, name, sort_order, is_active FROM epg_channels
                             EXCEPT
                             SELECT * FROM (VALUES
                                (1::bigint, 'harrygg', 'btv.bg', 'bTV', 1, true),
                                (2::bigint, 'harrygg', 'nova.bg', 'Nova TV', 2, true),
                                (3::bigint, 'harrygg', 'diema.bg', 'Diema', 3, true),
                                (4::bigint, 'harrygg', 'moviestar.bg', 'MovieStar', 4, true),
                                (5::bigint, 'harrygg', 'kinonova.bg', 'KinoNova', 5, true),
                                (6::bigint, 'harrygg', 'btvaction.bg', 'bTV Action', 6, true),
                                (7::bigint, 'harrygg', 'btvcinema.bg', 'bTV Cinema', 7, true),
                                (8::bigint, 'harrygg', 'btvcomedy.bg', 'bTV Comedy', 8, true),
                                (9::bigint, 'harrygg', 'btvstory.bg', 'bTV Story', 9, true),
                                (10::bigint, 'harrygg', 'discoverychannel.bg', 'Discovery Channel', 10, true),
                                (11::bigint, 'harrygg', 'natgeo.bg', 'National Geographic', 11, true),
                                (12::bigint, 'harrygg', 'history.viasat.bg', 'Viasat History', 12, true)
                             ) AS seed(id, source, external_channel_id, name, sort_order, is_active))
                        ) OR (SELECT COUNT(*) FROM epg_channels) <> 12 THEN
                        RAISE EXCEPTION 'Cannot remove EPG schema while EPG data or customized channels exist.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropTable(
                name: "epg_airings");

            migrationBuilder.DropTable(
                name: "epg_channel_day_coverage");

            migrationBuilder.DropTable(
                name: "epg_title_keys");

            migrationBuilder.DropTable(
                name: "epg_title_observations");

            migrationBuilder.DropTable(
                name: "epg_episodes");

            migrationBuilder.DropTable(
                name: "epg_channels");

            migrationBuilder.DropTable(
                name: "epg_titles");
        }
    }
}
