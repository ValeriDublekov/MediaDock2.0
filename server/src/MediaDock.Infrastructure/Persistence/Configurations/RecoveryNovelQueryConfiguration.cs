using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaDock.Infrastructure.Persistence.Configurations;

internal sealed class RecoveryNovelQueryConfiguration : IEntityTypeConfiguration<RecoveryNovelQuery>
{
    public void Configure(EntityTypeBuilder<RecoveryNovelQuery> builder)
    {
        builder.ToTable("recovery_novel_queries", table =>
        {
            table.HasCheckConstraint("ck_recovery_novel_queries_year_key", "year_key = COALESCE(year, 0)");
            table.HasCheckConstraint("ck_recovery_novel_queries_outcome", "outcome IN ('unknown', 'found', 'not_found', 'failed')");
            table.HasCheckConstraint("ck_recovery_novel_queries_completion", "(outcome = 'unknown' AND completed_at IS NULL AND http_attempts IS NULL AND result_imdb_id IS NULL) OR (outcome <> 'unknown' AND completed_at IS NOT NULL AND http_attempts IS NOT NULL AND http_attempts BETWEEN 0 AND 6 AND ((outcome = 'found' AND result_imdb_id IS NOT NULL) OR (outcome <> 'found' AND result_imdb_id IS NULL)))");
        });
        builder.HasKey(entity => entity.Id).HasName("pk_recovery_novel_queries");
        builder.Property(entity => entity.Id).HasColumnName("id");
        builder.Property(entity => entity.GroupId).HasColumnName("group_id").IsRequired();
        builder.Property(entity => entity.Title).HasColumnName("title").HasMaxLength(160).IsRequired();
        builder.Property(entity => entity.NormalizedTitle).HasColumnName("normalized_title").IsRequired();
        builder.Property(entity => entity.Year).HasColumnName("year");
        builder.Property(entity => entity.YearKey).HasColumnName("year_key").IsRequired();
        builder.Property(entity => entity.ReservedAt).HasColumnName("reserved_at").IsRequired();
        builder.Property(entity => entity.Outcome).HasColumnName("outcome").HasMaxLength(16).HasDefaultValue("unknown").IsRequired();
        builder.Property(entity => entity.CompletedAt).HasColumnName("completed_at");
        builder.Property(entity => entity.ResultImdbId).HasColumnName("result_imdb_id").HasMaxLength(32);
        builder.Property(entity => entity.ResultMetadataJson).HasColumnName("result_metadata_json").HasMaxLength(32768);
        builder.Property(entity => entity.HttpAttempts).HasColumnName("http_attempts");
        builder.HasIndex(entity => new { entity.GroupId, entity.NormalizedTitle, entity.YearKey })
            .IsUnique().HasDatabaseName("ux_recovery_novel_queries_group_query");
    }
}