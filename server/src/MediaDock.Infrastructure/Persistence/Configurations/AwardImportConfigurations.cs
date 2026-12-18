using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaDock.Infrastructure.Persistence.Configurations;

internal sealed class AwardCategoryDefinitionConfiguration : IEntityTypeConfiguration<AwardCategoryDefinition>
{
    public void Configure(EntityTypeBuilder<AwardCategoryDefinition> builder)
    {
        builder.ToTable("award_categories", table =>
        {
            table.HasCheckConstraint("ck_award_categories_source", "source IN ('oscar', 'golden_globes')");
            table.HasCheckConstraint("ck_award_categories_key", "btrim(stable_key) <> '' AND stable_key <> 'award_other'");
        });
        builder.HasKey(item => item.Id).HasName("pk_award_categories");
        builder.HasAlternateKey(item => new { item.Id, item.Source }).HasName("ak_award_categories_id_source");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(item => item.StableKey).HasColumnName("stable_key").HasMaxLength(128).IsRequired();
        builder.HasIndex(item => new { item.Source, item.StableKey }).IsUnique().HasDatabaseName("ux_award_categories_source_key");
    }
}

internal sealed class AwardCategoryParticipationConfiguration : IEntityTypeConfiguration<AwardCategoryParticipation>
{
    public void Configure(EntityTypeBuilder<AwardCategoryParticipation> builder)
    {
        builder.ToTable("award_category_participation");
        builder.HasKey(item => item.CategoryId).HasName("pk_award_category_participation");
        builder.Property(item => item.CategoryId).HasColumnName("category_id").ValueGeneratedNever();
        builder.Property(item => item.Enabled).HasColumnName("enabled").HasDefaultValue(false);
        builder.HasOne<AwardCategoryDefinition>().WithOne().HasForeignKey<AwardCategoryParticipation>(item => item.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardCategoryWeightBindingConfiguration : IEntityTypeConfiguration<AwardCategoryWeightBinding>
{
    public void Configure(EntityTypeBuilder<AwardCategoryWeightBinding> builder)
    {
        builder.ToTable("award_category_weight_bindings");
        builder.HasKey(item => item.CategoryId).HasName("pk_award_category_weight_bindings");
        builder.Property(item => item.CategoryId).HasColumnName("category_id").ValueGeneratedNever();
        builder.Property(item => item.WeightId).HasColumnName("weight_id");
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.HasIndex(item => item.WeightId).IsUnique().HasDatabaseName("ux_award_category_weight_bindings_weight");
        builder.HasOne<AwardCategoryDefinition>().WithMany().HasForeignKey(item => new { item.CategoryId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.Source }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RecommendationAwardWeight>().WithMany().HasForeignKey(item => new { item.WeightId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.AwardSource }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardCategoryAliasRevisionEntityConfiguration : IEntityTypeConfiguration<AwardCategoryAliasRevisionEntity>
{
    public void Configure(EntityTypeBuilder<AwardCategoryAliasRevisionEntity> builder)
    {
        builder.ToTable("award_category_alias_revisions", table =>
        {
            table.HasCheckConstraint("ck_award_alias_revisions_values", "btrim(adapter) <> '' AND btrim(raw_name) <> '' AND btrim(decision) <> '' AND (verified_id IS NULL OR btrim(verified_id) <> '')");
            table.HasCheckConstraint("ck_award_alias_revisions_scope", "(from_edition IS NULL OR from_edition > 0) AND (through_edition IS NULL OR through_edition > 0) AND (from_edition IS NULL OR through_edition IS NULL OR from_edition <= through_edition)");
        });
        builder.HasKey(item => item.Id).HasName("pk_award_category_alias_revisions");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.CategoryId).HasColumnName("category_id");
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(item => item.Adapter).HasColumnName("adapter").HasMaxLength(128).IsRequired();
        builder.Property(item => item.RawName).HasColumnName("raw_name").HasMaxLength(500).IsRequired();
        builder.Property(item => item.VerifiedId).HasColumnName("verified_id").HasMaxLength(255);
        builder.Property(item => item.FromEdition).HasColumnName("from_edition");
        builder.Property(item => item.ThroughEdition).HasColumnName("through_edition");
        builder.Property(item => item.Decision).HasColumnName("decision").IsRequired();
        builder.Property(item => item.RecordedAt).HasColumnName("recorded_at");
        builder.HasIndex(item => new { item.Source, item.Adapter, item.RawName }).HasDatabaseName("ix_award_alias_revisions_name");
        builder.HasIndex(item => new { item.Source, item.Adapter, item.VerifiedId }).HasDatabaseName("ix_award_alias_revisions_verified");
        builder.HasOne<AwardCategoryDefinition>().WithMany().HasForeignKey(item => new { item.CategoryId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.Source }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardEditionEntityConfiguration : IEntityTypeConfiguration<AwardEditionEntity>
{
    public void Configure(EntityTypeBuilder<AwardEditionEntity> builder)
    {
        builder.ToTable("award_editions", table =>
        {
            table.HasCheckConstraint("ck_award_editions_source", "source IN ('oscar', 'golden_globes')");
            table.HasCheckConstraint("ck_award_editions_identity", "btrim(event_id) <> '' AND btrim(edition_id) <> ''");
            table.HasCheckConstraint("ck_award_editions_years", "(ceremony_year IS NULL OR ceremony_year > 0) AND (ceremony_number IS NULL OR ceremony_number > 0) AND (film_year IS NULL OR film_year > 0)");
        });
        builder.HasKey(item => item.Id).HasName("pk_award_editions");
        builder.HasAlternateKey(item => new { item.Id, item.Source }).HasName("ak_award_editions_id_source");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(item => item.EventId).HasColumnName("event_id").HasMaxLength(128).IsRequired();
        builder.Property(item => item.EditionId).HasColumnName("edition_id").HasMaxLength(128).IsRequired();
        builder.Property(item => item.CeremonyYear).HasColumnName("ceremony_year");
        builder.Property(item => item.CeremonyNumber).HasColumnName("ceremony_number");
        builder.Property(item => item.FilmYear).HasColumnName("film_year");
        builder.HasIndex(item => new { item.Source, item.EventId, item.EditionId }).IsUnique().HasDatabaseName("ux_award_editions_identity");
    }
}

internal sealed class AwardEditionEquivalenceConfiguration : IEntityTypeConfiguration<AwardEditionEquivalenceEntity>
{
    public void Configure(EntityTypeBuilder<AwardEditionEquivalenceEntity> builder)
    {
        builder.ToTable("award_edition_equivalences", table => table.HasCheckConstraint("ck_award_edition_equivalence_evidence",
            "btrim(capture_event_id) <> '' AND capture_event_id <> 'legacy-csv' AND btrim(capture_edition_id) <> '' AND btrim(actor) <> '' AND btrim(evidence) <> ''"));
        builder.HasKey(item => new { item.Source, item.CaptureEventId, item.CaptureEditionId }).HasName("pk_award_edition_equivalences");
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32);
        builder.Property(item => item.CaptureEventId).HasColumnName("capture_event_id").HasMaxLength(128);
        builder.Property(item => item.CaptureEditionId).HasColumnName("capture_edition_id").HasMaxLength(128);
        builder.Property(item => item.LegacyEditionId).HasColumnName("legacy_edition_id");
        builder.Property(item => item.Actor).HasColumnName("actor").IsRequired();
        builder.Property(item => item.Evidence).HasColumnName("evidence").IsRequired();
        builder.Property(item => item.RecordedAt).HasColumnName("recorded_at");
        builder.HasOne<AwardEditionEntity>().WithMany().HasForeignKey(item => new { item.LegacyEditionId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.Source }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardNominationEntityConfiguration : IEntityTypeConfiguration<AwardNominationEntity>
{
    public void Configure(EntityTypeBuilder<AwardNominationEntity> builder)
    {
        builder.ToTable("award_nominations", table =>
        {
            table.HasCheckConstraint("ck_award_nominations_identity", "(identity_namespace IS NULL AND identity_key IS NULL) OR (identity_namespace IS NOT NULL AND identity_key IS NOT NULL AND btrim(identity_namespace) <> '' AND btrim(identity_key) <> '')");
            table.HasCheckConstraint("ck_award_nominations_external", "external_id IS NULL OR btrim(external_id) <> ''");
            table.HasCheckConstraint("ck_award_nominations_outcome", "outcome IS NULL OR outcome IN ('unknown', 'pending', 'won', 'not_won')");
            table.HasCheckConstraint("ck_award_nominations_owner", "(oscar_nomination_id IS NULL AND golden_globe_nomination_id IS NULL AND outcome IS NOT NULL) OR (source = 'oscar' AND oscar_nomination_id IS NOT NULL AND golden_globe_nomination_id IS NULL AND outcome IS NULL) OR (source = 'golden_globes' AND golden_globe_nomination_id IS NOT NULL AND oscar_nomination_id IS NULL AND outcome IS NULL)");
        });
        builder.HasKey(item => item.Id).HasName("pk_award_nominations");
        builder.HasAlternateKey(item => new { item.Id, item.Source }).HasName("ak_award_nominations_id_source");
        builder.HasAlternateKey(item => new { item.Id, item.EditionId, item.Source }).HasName("ak_award_nominations_id_edition_source");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(item => item.EditionId).HasColumnName("edition_id");
        builder.Property(item => item.CategoryId).HasColumnName("category_id");
        builder.Property(item => item.IdentityNamespace).HasColumnName("identity_namespace").HasMaxLength(64);
        builder.Property(item => item.IdentityKey).HasColumnName("identity_key").HasMaxLength(255);
        builder.Property(item => item.IdentityTuple).HasColumnName("identity_tuple").HasColumnType("jsonb");
        builder.Property(item => item.Detail).HasColumnName("detail");
        builder.Property(item => item.ExternalId).HasColumnName("external_id").HasMaxLength(255);
        builder.Property(item => item.Outcome).HasColumnName("outcome").HasMaxLength(16);
        builder.Property(item => item.OscarNominationId).HasColumnName("oscar_nomination_id");
        builder.Property(item => item.GoldenGlobeNominationId).HasColumnName("golden_globe_nomination_id");
        builder.HasIndex(item => new { item.EditionId, item.CategoryId, item.IdentityNamespace, item.IdentityKey })
            .IsUnique().HasDatabaseName("ux_award_nominations_identity");
        builder.HasIndex(item => new { item.Source, item.ExternalId }).IsUnique().HasFilter("external_id IS NOT NULL")
            .HasDatabaseName("ux_award_nominations_external");
        builder.HasIndex(item => item.OscarNominationId).IsUnique().HasFilter("oscar_nomination_id IS NOT NULL").HasDatabaseName("ux_award_nomination_oscar_owner");
        builder.HasIndex(item => item.GoldenGlobeNominationId).IsUnique().HasFilter("golden_globe_nomination_id IS NOT NULL").HasDatabaseName("ux_award_nomination_globe_owner");
        builder.HasOne<AwardEditionEntity>().WithMany().HasForeignKey(item => new { item.EditionId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.Source }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AwardCategoryDefinition>().WithMany().HasForeignKey(item => new { item.CategoryId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.Source }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OscarNomination>().WithMany().HasForeignKey(item => item.OscarNominationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GoldenGlobeNomination>().WithMany().HasForeignKey(item => item.GoldenGlobeNominationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardCaptureEntityConfiguration : IEntityTypeConfiguration<AwardCaptureEntity>
{
    public void Configure(EntityTypeBuilder<AwardCaptureEntity> builder)
    {
        builder.ToTable("award_captures", table =>
        {
            table.HasCheckConstraint("ck_award_captures_hash", "input_sha256 ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_award_captures_versions", "schema_version > 0 AND btrim(adapter) <> '' AND btrim(parser_version) <> ''");
            table.HasCheckConstraint("ck_award_captures_completeness", "completeness IN ('complete', 'incomplete')");
        });
        builder.HasKey(item => item.Id).HasName("pk_award_captures");
        builder.HasAlternateKey(item => new { item.Id, item.EditionId, item.Source }).HasName("ak_award_captures_id_edition_source");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(item => item.EditionId).HasColumnName("edition_id");
        builder.Property(item => item.InputSha256).HasColumnName("input_sha256").HasMaxLength(64).IsRequired();
        builder.Property(item => item.Adapter).HasColumnName("adapter").HasMaxLength(128).IsRequired();
        builder.Property(item => item.SchemaVersion).HasColumnName("schema_version");
        builder.Property(item => item.ParserVersion).HasColumnName("parser_version").HasMaxLength(128).IsRequired();
        builder.Property(item => item.SourceUrl).HasColumnName("source_url").IsRequired();
        builder.Property(item => item.CapturedAt).HasColumnName("captured_at");
        builder.Property(item => item.Completeness).HasColumnName("completeness").HasMaxLength(16).IsRequired();
        builder.Property(item => item.Diagnostics).HasColumnName("diagnostics").HasColumnType("jsonb").IsRequired();
        builder.HasIndex(item => new { item.EditionId, item.InputSha256 }).IsUnique().HasDatabaseName("ux_award_captures_edition_hash");
        builder.HasOne<AwardEditionEntity>().WithMany().HasForeignKey(item => new { item.EditionId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.Source }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardSectionObservationEntityConfiguration : IEntityTypeConfiguration<AwardSectionObservationEntity>
{
    public void Configure(EntityTypeBuilder<AwardSectionObservationEntity> builder)
    {
        builder.ToTable("award_section_observations", table =>
        {
            table.HasCheckConstraint("ck_award_sections_state", "state IN ('navigation_only', 'rendered_empty', 'partial', 'complete')");
            table.HasCheckConstraint("ck_award_sections_result", "result_status IN ('unknown', 'pending', 'final')");
            table.HasCheckConstraint("ck_award_sections_counts", "ordinal >= 0 AND raw_card_count >= 0 AND btrim(raw_label) <> ''");
        });
        builder.HasKey(item => item.Id).HasName("pk_award_section_observations");
        builder.HasAlternateKey(item => new { item.Id, item.EditionId, item.Source }).HasName("ak_award_sections_id_edition_source");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.CaptureId).HasColumnName("capture_id");
        builder.Property(item => item.EditionId).HasColumnName("edition_id");
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(item => item.Ordinal).HasColumnName("ordinal");
        builder.Property(item => item.RawLabel).HasColumnName("raw_label").IsRequired();
        builder.Property(item => item.SourceCategoryId).HasColumnName("source_category_id");
        builder.Property(item => item.State).HasColumnName("state").HasMaxLength(32).IsRequired();
        builder.Property(item => item.ResultStatus).HasColumnName("result_status").HasMaxLength(16).IsRequired();
        builder.Property(item => item.RawCardCount).HasColumnName("raw_card_count");
        builder.HasIndex(item => new { item.CaptureId, item.Ordinal }).IsUnique().HasDatabaseName("ux_award_sections_capture_ordinal");
        builder.HasOne<AwardCaptureEntity>().WithMany().HasForeignKey(item => new { item.CaptureId, item.EditionId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.EditionId, item.Source }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardCardObservationEntityConfiguration : IEntityTypeConfiguration<AwardCardObservationEntity>
{
    public void Configure(EntityTypeBuilder<AwardCardObservationEntity> builder)
    {
        builder.ToTable("award_card_observations", table => table.HasCheckConstraint("ck_award_cards_ordinal", "ordinal >= 0"));
        builder.HasKey(item => item.Id).HasName("pk_award_card_observations");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.SectionId).HasColumnName("section_id");
        builder.Property(item => item.EditionId).HasColumnName("edition_id");
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(item => item.Ordinal).HasColumnName("ordinal");
        builder.Property(item => item.NominationId).HasColumnName("nomination_id");
        builder.Property(item => item.Evidence).HasColumnName("evidence").HasColumnType("jsonb").IsRequired();
        builder.HasIndex(item => new { item.SectionId, item.Ordinal }).IsUnique().HasDatabaseName("ux_award_cards_section_ordinal");
        builder.HasOne<AwardSectionObservationEntity>().WithMany().HasForeignKey(item => new { item.SectionId, item.EditionId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.EditionId, item.Source }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AwardNominationEntity>().WithMany().HasForeignKey(item => new { item.NominationId, item.EditionId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.EditionId, item.Source }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardNominationWorkEntityConfiguration : IEntityTypeConfiguration<AwardNominationWorkEntity>
{
    public void Configure(EntityTypeBuilder<AwardNominationWorkEntity> builder)
    {
        builder.ToTable("award_nomination_works", table =>
        {
            table.HasCheckConstraint("ck_award_works_values", "ordinal >= 0 AND btrim(label) <> '' AND (film_year IS NULL OR film_year > 0)");
            table.HasCheckConstraint("ck_award_works_source", "(oscar_movie_id IS NULL AND golden_globe_title_id IS NULL) OR (source = 'oscar' AND oscar_movie_id IS NOT NULL AND golden_globe_title_id IS NULL) OR (source = 'golden_globes' AND golden_globe_title_id IS NOT NULL AND oscar_movie_id IS NULL)");
        });
        builder.HasKey(item => item.Id).HasName("pk_award_nomination_works");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.NominationId).HasColumnName("nomination_id");
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(item => item.Ordinal).HasColumnName("ordinal");
        builder.Property(item => item.Label).HasColumnName("label").IsRequired();
        builder.Property(item => item.FilmYear).HasColumnName("film_year");
        builder.Property(item => item.Episode).HasColumnName("episode");
        builder.Property(item => item.OscarMovieId).HasColumnName("oscar_movie_id");
        builder.Property(item => item.GoldenGlobeTitleId).HasColumnName("golden_globe_title_id");
        builder.HasIndex(item => new { item.NominationId, item.Ordinal }).IsUnique().HasDatabaseName("ux_award_works_nomination_ordinal");
        builder.HasOne<AwardNominationEntity>().WithMany().HasForeignKey(item => new { item.NominationId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.Source }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OscarMovie>().WithMany().HasForeignKey(item => item.OscarMovieId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GoldenGlobeTitle>().WithMany().HasForeignKey(item => item.GoldenGlobeTitleId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardNomineeEntityConfiguration : IEntityTypeConfiguration<AwardNomineeEntity>
{
    public void Configure(EntityTypeBuilder<AwardNomineeEntity> builder)
    {
        builder.ToTable("award_nominees", table => table.HasCheckConstraint("ck_award_nominees_values", "ordinal >= 0 AND btrim(kind) <> '' AND btrim(name) <> ''"));
        builder.HasKey(item => item.Id).HasName("pk_award_nominees");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.NominationId).HasColumnName("nomination_id");
        builder.Property(item => item.Ordinal).HasColumnName("ordinal");
        builder.Property(item => item.Kind).HasColumnName("kind").HasMaxLength(64).IsRequired();
        builder.Property(item => item.Name).HasColumnName("name").IsRequired();
        builder.Property(item => item.SourceId).HasColumnName("source_id");
        builder.Property(item => item.Role).HasColumnName("role");
        builder.HasIndex(item => new { item.NominationId, item.Ordinal }).IsUnique().HasDatabaseName("ux_award_nominees_nomination_ordinal");
        builder.HasOne<AwardNominationEntity>().WithMany().HasForeignKey(item => item.NominationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardCreditEntityConfiguration : IEntityTypeConfiguration<AwardCreditEntity>
{
    public void Configure(EntityTypeBuilder<AwardCreditEntity> builder)
    {
        builder.ToTable("award_credits", table => table.HasCheckConstraint("ck_award_credits_values", "ordinal >= 0 AND btrim(name) <> ''"));
        builder.HasKey(item => item.Id).HasName("pk_award_credits");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.NominationId).HasColumnName("nomination_id");
        builder.Property(item => item.Ordinal).HasColumnName("ordinal");
        builder.Property(item => item.Name).HasColumnName("name").IsRequired();
        builder.Property(item => item.SourceId).HasColumnName("source_id");
        builder.Property(item => item.Role).HasColumnName("role");
        builder.HasIndex(item => new { item.NominationId, item.Ordinal }).IsUnique().HasDatabaseName("ux_award_credits_nomination_ordinal");
        builder.HasOne<AwardNominationEntity>().WithMany().HasForeignKey(item => item.NominationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardNominationRevisionEntityConfiguration : IEntityTypeConfiguration<AwardNominationRevisionEntity>
{
    public void Configure(EntityTypeBuilder<AwardNominationRevisionEntity> builder)
    {
        builder.ToTable("award_nomination_revisions", table => table.HasCheckConstraint("ck_award_revisions_actor", "btrim(actor) <> '' AND btrim(evidence) <> ''"));
        builder.HasKey(item => item.Id).HasName("pk_award_nomination_revisions");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.NominationId).HasColumnName("nomination_id");
        builder.Property(item => item.Actor).HasColumnName("actor").IsRequired();
        builder.Property(item => item.Evidence).HasColumnName("evidence").IsRequired();
        builder.Property(item => item.RecordedAt).HasColumnName("recorded_at");
        builder.Property(item => item.Before).HasColumnName("before").HasColumnType("jsonb");
        builder.Property(item => item.After).HasColumnName("after").HasColumnType("jsonb").IsRequired();
        builder.HasOne<AwardNominationEntity>().WithMany().HasForeignKey(item => item.NominationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AwardNominationAliasEntityConfiguration : IEntityTypeConfiguration<AwardNominationAliasEntity>
{
    public void Configure(EntityTypeBuilder<AwardNominationAliasEntity> builder)
    {
        builder.ToTable("award_nomination_aliases", table => table.HasCheckConstraint("ck_award_nomination_aliases_values", "btrim(namespace) <> '' AND btrim(key) <> ''"));
        builder.HasKey(item => item.Id).HasName("pk_award_nomination_aliases");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.NominationId).HasColumnName("nomination_id");
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(item => item.Namespace).HasColumnName("namespace").HasMaxLength(64).IsRequired();
        builder.Property(item => item.Key).HasColumnName("key").HasMaxLength(255).IsRequired();
        builder.HasIndex(item => new { item.Source, item.Namespace, item.Key }).IsUnique().HasDatabaseName("ux_award_nomination_alias_identity");
        builder.HasOne<AwardNominationEntity>().WithMany().HasForeignKey(item => new { item.NominationId, item.Source })
            .HasPrincipalKey(item => new { item.Id, item.Source }).OnDelete(DeleteBehavior.Restrict);
    }
}