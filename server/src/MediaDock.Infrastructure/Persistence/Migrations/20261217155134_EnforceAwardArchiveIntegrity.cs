using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaDock.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnforceAwardArchiveIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "award_edition_equivalences",
                columns: table => new
                {
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    capture_event_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    capture_edition_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    legacy_edition_id = table.Column<long>(type: "bigint", nullable: false),
                    actor = table.Column<string>(type: "text", nullable: false),
                    evidence = table.Column<string>(type: "text", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_award_edition_equivalences", x => new { x.source, x.capture_event_id, x.capture_edition_id });
                    table.CheckConstraint("ck_award_edition_equivalence_evidence", "btrim(capture_event_id) <> '' AND capture_event_id <> 'legacy-csv' AND btrim(capture_edition_id) <> '' AND btrim(actor) <> '' AND btrim(evidence) <> ''");
                    table.ForeignKey(
                        name: "FK_award_edition_equivalences_award_editions_legacy_edition_id~",
                        columns: x => new { x.legacy_edition_id, x.source },
                        principalTable: "award_editions",
                        principalColumns: new[] { "id", "source" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_award_edition_equivalences_legacy_edition_id_source",
                table: "award_edition_equivalences",
                columns: new[] { "legacy_edition_id", "source" });

            migrationBuilder.Sql("""
                CREATE EXTENSION IF NOT EXISTS btree_gist;
                ALTER TABLE award_categories ADD CONSTRAINT fk_award_categories_required_participation
                    FOREIGN KEY (id) REFERENCES award_category_participation(category_id) DEFERRABLE INITIALLY DEFERRED;
                ALTER TABLE award_category_alias_revisions
                    ADD CONSTRAINT ex_award_category_alias_raw EXCLUDE USING gist
                    (source WITH =, adapter WITH =, raw_name WITH =,
                        int8range(from_edition::bigint, through_edition::bigint, '[]') WITH &&, category_id WITH <>),
                    ADD CONSTRAINT ex_award_category_alias_verified EXCLUDE USING gist
                    (source WITH =, adapter WITH =, verified_id WITH =,
                        int8range(from_edition::bigint, through_edition::bigint, '[]') WITH &&, category_id WITH <>)
                    WHERE (verified_id IS NOT NULL);

                CREATE FUNCTION reject_award_evidence_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Award evidence is append-only: %', TG_TABLE_NAME USING ERRCODE = '23514';
                END $$;

                CREATE TRIGGER award_capture_immutable BEFORE UPDATE OR DELETE ON award_captures
                    FOR EACH ROW EXECUTE FUNCTION reject_award_evidence_change();
                CREATE TRIGGER award_section_immutable BEFORE UPDATE OR DELETE ON award_section_observations
                    FOR EACH ROW EXECUTE FUNCTION reject_award_evidence_change();
                CREATE TRIGGER award_card_immutable BEFORE UPDATE OR DELETE ON award_card_observations
                    FOR EACH ROW EXECUTE FUNCTION reject_award_evidence_change();
                CREATE TRIGGER award_category_alias_immutable BEFORE UPDATE OR DELETE ON award_category_alias_revisions
                    FOR EACH ROW EXECUTE FUNCTION reject_award_evidence_change();
                CREATE TRIGGER award_nomination_revision_immutable BEFORE UPDATE OR DELETE ON award_nomination_revisions
                    FOR EACH ROW EXECUTE FUNCTION reject_award_evidence_change();
                CREATE TRIGGER award_edition_equivalence_immutable BEFORE UPDATE OR DELETE ON award_edition_equivalences
                    FOR EACH ROW EXECUTE FUNCTION reject_award_evidence_change();

                CREATE FUNCTION verify_award_legacy_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.oscar_nomination_id IS NOT NULL AND NOT EXISTS (
                        SELECT FROM oscar_nominations source_row
                        JOIN award_editions edition ON edition.id = NEW.edition_id AND edition.event_id = 'legacy-csv'
                            AND edition.ceremony_number = source_row.ceremony
                        JOIN award_categories category ON category.id = NEW.category_id
                            AND category.stable_key = source_row.canonical_category
                        WHERE source_row.id = NEW.oscar_nomination_id
                    ) OR NEW.golden_globe_nomination_id IS NOT NULL AND NOT EXISTS (
                        SELECT FROM golden_globe_nominations source_row
                        JOIN golden_globe_awards award ON award.id = source_row.award_id
                        JOIN golden_globe_titles title ON title.id = source_row.golden_globe_title_id
                        JOIN award_editions edition ON edition.id = NEW.edition_id AND edition.event_id = 'legacy-csv'
                            AND edition.ceremony_year = title.year
                        JOIN award_categories category ON category.id = NEW.category_id AND category.stable_key = award.category_key
                        WHERE source_row.id = NEW.golden_globe_nomination_id
                    ) THEN
                        RAISE EXCEPTION 'Award registry owner must agree with the legacy ceremony and category' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER award_legacy_owner_scope BEFORE INSERT OR UPDATE ON award_nominations
                    FOR EACH ROW EXECUTE FUNCTION verify_award_legacy_owner();
                UPDATE award_nominations SET edition_id = edition_id
                    WHERE oscar_nomination_id IS NOT NULL OR golden_globe_nomination_id IS NOT NULL;

                CREATE FUNCTION verify_award_legacy_edition() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NOT EXISTS (SELECT FROM award_editions WHERE id = NEW.legacy_edition_id AND source = NEW.source
                        AND event_id = 'legacy-csv') THEN
                        RAISE EXCEPTION 'Reviewed equivalence must target a legacy edition of the same source' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER award_legacy_edition_scope BEFORE INSERT ON award_edition_equivalences
                    FOR EACH ROW EXECUTE FUNCTION verify_award_legacy_edition();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM award_edition_equivalences) THEN
                        RAISE EXCEPTION 'Cannot remove reviewed award edition equivalences';
                    END IF;
                END $$;
                DROP TRIGGER award_legacy_edition_scope ON award_edition_equivalences;
                DROP FUNCTION verify_award_legacy_edition();
                DROP TRIGGER award_legacy_owner_scope ON award_nominations;
                DROP FUNCTION verify_award_legacy_owner();
                DROP TRIGGER award_edition_equivalence_immutable ON award_edition_equivalences;
                DROP TRIGGER award_nomination_revision_immutable ON award_nomination_revisions;
                DROP TRIGGER award_category_alias_immutable ON award_category_alias_revisions;
                DROP TRIGGER award_card_immutable ON award_card_observations;
                DROP TRIGGER award_section_immutable ON award_section_observations;
                DROP TRIGGER award_capture_immutable ON award_captures;
                DROP FUNCTION reject_award_evidence_change();
                ALTER TABLE award_category_alias_revisions DROP CONSTRAINT ex_award_category_alias_verified,
                    DROP CONSTRAINT ex_award_category_alias_raw;
                ALTER TABLE award_categories DROP CONSTRAINT fk_award_categories_required_participation;
                """);
            migrationBuilder.DropTable(
                name: "award_edition_equivalences");
        }
    }
}
