using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MediaDock.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAwardImportArchive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "ak_recommendation_award_weights_id_source",
                table: "recommendation_award_weights",
                columns: new[] { "id", "award_source" });

            migrationBuilder.CreateTable(
                name: "award_categories",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    stable_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_categories", x => x.id);
                    table.UniqueConstraint("ak_award_categories_id_source", x => new { x.id, x.source });
                    table.CheckConstraint("ck_award_categories_key", "btrim(stable_key) <> '' AND stable_key <> 'award_other'");
                    table.CheckConstraint("ck_award_categories_source", "source IN ('oscar', 'golden_globes')");
                });

            migrationBuilder.CreateTable(
                name: "award_editions",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    event_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    edition_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ceremony_year = table.Column<int>(type: "integer", nullable: false),
                    ceremony_number = table.Column<int>(type: "integer", nullable: true),
                    film_year = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_editions", x => x.id);
                    table.UniqueConstraint("ak_award_editions_id_source", x => new { x.id, x.source });
                    table.CheckConstraint("ck_award_editions_identity", "btrim(event_id) <> '' AND btrim(edition_id) <> ''");
                    table.CheckConstraint("ck_award_editions_source", "source IN ('oscar', 'golden_globes')");
                    table.CheckConstraint("ck_award_editions_years", "ceremony_year > 0 AND (ceremony_number IS NULL OR ceremony_number > 0) AND (film_year IS NULL OR film_year > 0)");
                });

            migrationBuilder.CreateTable(
                name: "award_category_alias_revisions",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    category_id = table.Column<long>(type: "bigint", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    adapter = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    raw_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    verified_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    from_edition = table.Column<int>(type: "integer", nullable: true),
                    through_edition = table.Column<int>(type: "integer", nullable: true),
                    decision = table.Column<string>(type: "text", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_category_alias_revisions", x => x.id);
                    table.CheckConstraint("ck_award_alias_revisions_scope", "(from_edition IS NULL OR from_edition > 0) AND (through_edition IS NULL OR through_edition > 0) AND (from_edition IS NULL OR through_edition IS NULL OR from_edition <= through_edition)");
                    table.CheckConstraint("ck_award_alias_revisions_values", "btrim(adapter) <> '' AND btrim(raw_name) <> '' AND btrim(decision) <> '' AND (verified_id IS NULL OR btrim(verified_id) <> '')");
                    table.ForeignKey(
                        name: "FK_award_category_alias_revisions_award_categories_category_id~",
                        columns: x => new { x.category_id, x.source },
                        principalTable: "award_categories",
                        principalColumns: new[] { "id", "source" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "award_category_participation",
                columns: table => new
                {
                    category_id = table.Column<long>(type: "bigint", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_category_participation", x => x.category_id);
                    table.ForeignKey(
                        name: "FK_award_category_participation_award_categories_category_id",
                        column: x => x.category_id,
                        principalTable: "award_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "award_category_weight_bindings",
                columns: table => new
                {
                    category_id = table.Column<long>(type: "bigint", nullable: false),
                    weight_id = table.Column<long>(type: "bigint", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_category_weight_bindings", x => x.category_id);
                    table.ForeignKey(
                        name: "FK_award_category_weight_bindings_award_categories_category_id~",
                        columns: x => new { x.category_id, x.source },
                        principalTable: "award_categories",
                        principalColumns: new[] { "id", "source" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_award_category_weight_bindings_recommendation_award_weights~",
                        columns: x => new { x.weight_id, x.source },
                        principalTable: "recommendation_award_weights",
                        principalColumns: new[] { "id", "award_source" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "award_captures",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    edition_id = table.Column<long>(type: "bigint", nullable: false),
                    input_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    adapter = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    schema_version = table.Column<int>(type: "integer", nullable: false),
                    parser_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    source_url = table.Column<string>(type: "text", nullable: false),
                    captured_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completeness = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    diagnostics = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_captures", x => x.id);
                    table.UniqueConstraint("ak_award_captures_id_edition_source", x => new { x.id, x.edition_id, x.source });
                    table.CheckConstraint("ck_award_captures_completeness", "completeness IN ('complete', 'incomplete')");
                    table.CheckConstraint("ck_award_captures_hash", "input_sha256 ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_award_captures_versions", "schema_version > 0 AND btrim(adapter) <> '' AND btrim(parser_version) <> ''");
                    table.ForeignKey(
                        name: "FK_award_captures_award_editions_edition_id_source",
                        columns: x => new { x.edition_id, x.source },
                        principalTable: "award_editions",
                        principalColumns: new[] { "id", "source" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "award_nominations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    edition_id = table.Column<long>(type: "bigint", nullable: false),
                    category_id = table.Column<long>(type: "bigint", nullable: true),
                    identity_namespace = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    identity_key = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    identity_tuple = table.Column<string>(type: "jsonb", nullable: true),
                    detail = table.Column<string>(type: "text", nullable: true),
                    external_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    oscar_nomination_id = table.Column<long>(type: "bigint", nullable: true),
                    golden_globe_nomination_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_nominations", x => x.id);
                    table.UniqueConstraint("ak_award_nominations_id_edition_source", x => new { x.id, x.edition_id, x.source });
                    table.UniqueConstraint("ak_award_nominations_id_source", x => new { x.id, x.source });
                    table.CheckConstraint("ck_award_nominations_external", "external_id IS NULL OR btrim(external_id) <> ''");
                    table.CheckConstraint("ck_award_nominations_identity", "(identity_namespace IS NULL AND identity_key IS NULL) OR (identity_namespace IS NOT NULL AND identity_key IS NOT NULL AND btrim(identity_namespace) <> '' AND btrim(identity_key) <> '')");
                    table.CheckConstraint("ck_award_nominations_outcome", "outcome IS NULL OR outcome IN ('unknown', 'pending', 'won', 'not_won')");
                    table.CheckConstraint("ck_award_nominations_owner", "(oscar_nomination_id IS NULL AND golden_globe_nomination_id IS NULL AND outcome IS NOT NULL) OR (source = 'oscar' AND oscar_nomination_id IS NOT NULL AND golden_globe_nomination_id IS NULL AND outcome IS NULL) OR (source = 'golden_globes' AND golden_globe_nomination_id IS NOT NULL AND oscar_nomination_id IS NULL AND outcome IS NULL)");
                    table.ForeignKey(
                        name: "FK_award_nominations_award_categories_category_id_source",
                        columns: x => new { x.category_id, x.source },
                        principalTable: "award_categories",
                        principalColumns: new[] { "id", "source" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_award_nominations_award_editions_edition_id_source",
                        columns: x => new { x.edition_id, x.source },
                        principalTable: "award_editions",
                        principalColumns: new[] { "id", "source" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_award_nominations_golden_globe_nominations_golden_globe_nom~",
                        column: x => x.golden_globe_nomination_id,
                        principalTable: "golden_globe_nominations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_award_nominations_oscar_nominations_oscar_nomination_id",
                        column: x => x.oscar_nomination_id,
                        principalTable: "oscar_nominations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "award_section_observations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    capture_id = table.Column<long>(type: "bigint", nullable: false),
                    edition_id = table.Column<long>(type: "bigint", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    raw_label = table.Column<string>(type: "text", nullable: false),
                    source_category_id = table.Column<string>(type: "text", nullable: true),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    result_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    raw_card_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_section_observations", x => x.id);
                    table.UniqueConstraint("ak_award_sections_id_edition_source", x => new { x.id, x.edition_id, x.source });
                    table.CheckConstraint("ck_award_sections_counts", "ordinal >= 0 AND raw_card_count >= 0 AND btrim(raw_label) <> ''");
                    table.CheckConstraint("ck_award_sections_result", "result_status IN ('unknown', 'pending', 'final')");
                    table.CheckConstraint("ck_award_sections_state", "state IN ('navigation_only', 'rendered_empty', 'partial', 'complete')");
                    table.ForeignKey(
                        name: "FK_award_section_observations_award_captures_capture_id_editio~",
                        columns: x => new { x.capture_id, x.edition_id, x.source },
                        principalTable: "award_captures",
                        principalColumns: new[] { "id", "edition_id", "source" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "award_credits",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    nomination_id = table.Column<long>(type: "bigint", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    source_id = table.Column<string>(type: "text", nullable: true),
                    role = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_credits", x => x.id);
                    table.CheckConstraint("ck_award_credits_values", "ordinal >= 0 AND btrim(name) <> ''");
                    table.ForeignKey(
                        name: "FK_award_credits_award_nominations_nomination_id",
                        column: x => x.nomination_id,
                        principalTable: "award_nominations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "award_nomination_aliases",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    nomination_id = table.Column<long>(type: "bigint", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    @namespace = table.Column<string>(name: "namespace", type: "character varying(64)", maxLength: 64, nullable: false),
                    key = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_nomination_aliases", x => x.id);
                    table.CheckConstraint("ck_award_nomination_aliases_values", "btrim(namespace) <> '' AND btrim(key) <> ''");
                    table.ForeignKey(
                        name: "FK_award_nomination_aliases_award_nominations_nomination_id_so~",
                        columns: x => new { x.nomination_id, x.source },
                        principalTable: "award_nominations",
                        principalColumns: new[] { "id", "source" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "award_nomination_revisions",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    nomination_id = table.Column<long>(type: "bigint", nullable: false),
                    actor = table.Column<string>(type: "text", nullable: false),
                    evidence = table.Column<string>(type: "text", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    before = table.Column<string>(type: "jsonb", nullable: true),
                    after = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_nomination_revisions", x => x.id);
                    table.CheckConstraint("ck_award_revisions_actor", "btrim(actor) <> '' AND btrim(evidence) <> ''");
                    table.ForeignKey(
                        name: "FK_award_nomination_revisions_award_nominations_nomination_id",
                        column: x => x.nomination_id,
                        principalTable: "award_nominations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "award_nomination_works",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    nomination_id = table.Column<long>(type: "bigint", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    label = table.Column<string>(type: "text", nullable: false),
                    film_year = table.Column<int>(type: "integer", nullable: true),
                    episode = table.Column<string>(type: "text", nullable: true),
                    oscar_movie_id = table.Column<long>(type: "bigint", nullable: true),
                    golden_globe_title_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_nomination_works", x => x.id);
                    table.CheckConstraint("ck_award_works_source", "(oscar_movie_id IS NULL AND golden_globe_title_id IS NULL) OR (source = 'oscar' AND oscar_movie_id IS NOT NULL AND golden_globe_title_id IS NULL) OR (source = 'golden_globes' AND golden_globe_title_id IS NOT NULL AND oscar_movie_id IS NULL)");
                    table.CheckConstraint("ck_award_works_values", "ordinal >= 0 AND btrim(label) <> '' AND (film_year IS NULL OR film_year > 0)");
                    table.ForeignKey(
                        name: "FK_award_nomination_works_award_nominations_nomination_id_sour~",
                        columns: x => new { x.nomination_id, x.source },
                        principalTable: "award_nominations",
                        principalColumns: new[] { "id", "source" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_award_nomination_works_golden_globe_titles_golden_globe_tit~",
                        column: x => x.golden_globe_title_id,
                        principalTable: "golden_globe_titles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_award_nomination_works_oscar_movies_oscar_movie_id",
                        column: x => x.oscar_movie_id,
                        principalTable: "oscar_movies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "award_nominees",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    nomination_id = table.Column<long>(type: "bigint", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    source_id = table.Column<string>(type: "text", nullable: true),
                    role = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_nominees", x => x.id);
                    table.CheckConstraint("ck_award_nominees_values", "ordinal >= 0 AND btrim(kind) <> '' AND btrim(name) <> ''");
                    table.ForeignKey(
                        name: "FK_award_nominees_award_nominations_nomination_id",
                        column: x => x.nomination_id,
                        principalTable: "award_nominations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "award_card_observations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    section_id = table.Column<long>(type: "bigint", nullable: false),
                    edition_id = table.Column<long>(type: "bigint", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    nomination_id = table.Column<long>(type: "bigint", nullable: true),
                    evidence = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_card_observations", x => x.id);
                    table.CheckConstraint("ck_award_cards_ordinal", "ordinal >= 0");
                    table.ForeignKey(
                        name: "FK_award_card_observations_award_nominations_nomination_id_edi~",
                        columns: x => new { x.nomination_id, x.edition_id, x.source },
                        principalTable: "award_nominations",
                        principalColumns: new[] { "id", "edition_id", "source" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_award_card_observations_award_section_observations_section_~",
                        columns: x => new { x.section_id, x.edition_id, x.source },
                        principalTable: "award_section_observations",
                        principalColumns: new[] { "id", "edition_id", "source" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_award_captures_edition_id_source",
                table: "award_captures",
                columns: new[] { "edition_id", "source" });

            migrationBuilder.CreateIndex(
                name: "ux_award_captures_edition_hash",
                table: "award_captures",
                columns: new[] { "edition_id", "input_sha256" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_award_card_observations_nomination_id_edition_id_source",
                table: "award_card_observations",
                columns: new[] { "nomination_id", "edition_id", "source" });

            migrationBuilder.CreateIndex(
                name: "IX_award_card_observations_section_id_edition_id_source",
                table: "award_card_observations",
                columns: new[] { "section_id", "edition_id", "source" });

            migrationBuilder.CreateIndex(
                name: "ux_award_cards_section_ordinal",
                table: "award_card_observations",
                columns: new[] { "section_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_award_categories_source_key",
                table: "award_categories",
                columns: new[] { "source", "stable_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_award_alias_revisions_name",
                table: "award_category_alias_revisions",
                columns: new[] { "source", "adapter", "raw_name" });

            migrationBuilder.CreateIndex(
                name: "ix_award_alias_revisions_verified",
                table: "award_category_alias_revisions",
                columns: new[] { "source", "adapter", "verified_id" });

            migrationBuilder.CreateIndex(
                name: "IX_award_category_alias_revisions_category_id_source",
                table: "award_category_alias_revisions",
                columns: new[] { "category_id", "source" });

            migrationBuilder.CreateIndex(
                name: "IX_award_category_weight_bindings_category_id_source",
                table: "award_category_weight_bindings",
                columns: new[] { "category_id", "source" });

            migrationBuilder.CreateIndex(
                name: "IX_award_category_weight_bindings_weight_id_source",
                table: "award_category_weight_bindings",
                columns: new[] { "weight_id", "source" });

            migrationBuilder.CreateIndex(
                name: "ux_award_category_weight_bindings_weight",
                table: "award_category_weight_bindings",
                column: "weight_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_award_credits_nomination_ordinal",
                table: "award_credits",
                columns: new[] { "nomination_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_award_editions_identity",
                table: "award_editions",
                columns: new[] { "source", "event_id", "edition_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_award_nomination_aliases_nomination_id_source",
                table: "award_nomination_aliases",
                columns: new[] { "nomination_id", "source" });

            migrationBuilder.CreateIndex(
                name: "ux_award_nomination_alias_identity",
                table: "award_nomination_aliases",
                columns: new[] { "source", "namespace", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_award_nomination_revisions_nomination_id",
                table: "award_nomination_revisions",
                column: "nomination_id");

            migrationBuilder.CreateIndex(
                name: "IX_award_nomination_works_golden_globe_title_id",
                table: "award_nomination_works",
                column: "golden_globe_title_id");

            migrationBuilder.CreateIndex(
                name: "IX_award_nomination_works_nomination_id_source",
                table: "award_nomination_works",
                columns: new[] { "nomination_id", "source" });

            migrationBuilder.CreateIndex(
                name: "IX_award_nomination_works_oscar_movie_id",
                table: "award_nomination_works",
                column: "oscar_movie_id");

            migrationBuilder.CreateIndex(
                name: "ux_award_works_nomination_ordinal",
                table: "award_nomination_works",
                columns: new[] { "nomination_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_award_nominations_category_id_source",
                table: "award_nominations",
                columns: new[] { "category_id", "source" });

            migrationBuilder.CreateIndex(
                name: "IX_award_nominations_edition_id_source",
                table: "award_nominations",
                columns: new[] { "edition_id", "source" });

            migrationBuilder.CreateIndex(
                name: "ux_award_nomination_globe_owner",
                table: "award_nominations",
                column: "golden_globe_nomination_id",
                unique: true,
                filter: "golden_globe_nomination_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_award_nomination_oscar_owner",
                table: "award_nominations",
                column: "oscar_nomination_id",
                unique: true,
                filter: "oscar_nomination_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_award_nominations_external",
                table: "award_nominations",
                columns: new[] { "source", "external_id" },
                unique: true,
                filter: "external_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_award_nominations_identity",
                table: "award_nominations",
                columns: new[] { "edition_id", "category_id", "identity_namespace", "identity_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_award_nominees_nomination_ordinal",
                table: "award_nominees",
                columns: new[] { "nomination_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_award_section_observations_capture_id_edition_id_source",
                table: "award_section_observations",
                columns: new[] { "capture_id", "edition_id", "source" });

            migrationBuilder.CreateIndex(
                name: "ux_award_sections_capture_ordinal",
                table: "award_section_observations",
                columns: new[] { "capture_id", "ordinal" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM award_categories)
                        OR EXISTS (SELECT 1 FROM award_editions)
                        OR EXISTS (SELECT 1 FROM award_category_alias_revisions)
                        OR EXISTS (SELECT 1 FROM award_category_participation)
                        OR EXISTS (SELECT 1 FROM award_category_weight_bindings)
                        OR EXISTS (SELECT 1 FROM award_captures)
                        OR EXISTS (SELECT 1 FROM award_section_observations)
                        OR EXISTS (SELECT 1 FROM award_card_observations)
                        OR EXISTS (SELECT 1 FROM award_nominations)
                        OR EXISTS (SELECT 1 FROM award_nomination_aliases)
                        OR EXISTS (SELECT 1 FROM award_nomination_works)
                        OR EXISTS (SELECT 1 FROM award_nominees)
                        OR EXISTS (SELECT 1 FROM award_credits)
                        OR EXISTS (SELECT 1 FROM award_nomination_revisions) THEN
                        RAISE EXCEPTION 'Cannot remove award import data; use a reviewed reverse transfer or verified backup.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropTable(
                name: "award_card_observations");

            migrationBuilder.DropTable(
                name: "award_category_alias_revisions");

            migrationBuilder.DropTable(
                name: "award_category_participation");

            migrationBuilder.DropTable(
                name: "award_category_weight_bindings");

            migrationBuilder.DropTable(
                name: "award_credits");

            migrationBuilder.DropTable(
                name: "award_nomination_aliases");

            migrationBuilder.DropTable(
                name: "award_nomination_revisions");

            migrationBuilder.DropTable(
                name: "award_nomination_works");

            migrationBuilder.DropTable(
                name: "award_nominees");

            migrationBuilder.DropTable(
                name: "award_section_observations");

            migrationBuilder.DropTable(
                name: "award_nominations");

            migrationBuilder.DropTable(
                name: "award_captures");

            migrationBuilder.DropTable(
                name: "award_categories");

            migrationBuilder.DropTable(
                name: "award_editions");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_recommendation_award_weights_id_source",
                table: "recommendation_award_weights");
        }
    }
}
