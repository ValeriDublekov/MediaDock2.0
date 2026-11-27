using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaDock.Infrastructure.Persistence.Configurations;

internal sealed class RecoveryNovelQueryConfiguration : IEntityTypeConfiguration<RecoveryNovelQuery>
{
    public void Configure(EntityTypeBuilder<RecoveryNovelQuery> builder)
    {
        builder.ToTable("recovery_novel_queries", table => table.HasCheckConstraint(
            "ck_recovery_novel_queries_year_key", "year_key = COALESCE(year, 0)"));
        builder.HasKey(entity => entity.Id).HasName("pk_recovery_novel_queries");
        builder.Property(entity => entity.Id).HasColumnName("id");
        builder.Property(entity => entity.GroupId).HasColumnName("group_id").IsRequired();
        builder.Property(entity => entity.Title).HasColumnName("title").HasMaxLength(160).IsRequired();
        builder.Property(entity => entity.NormalizedTitle).HasColumnName("normalized_title").IsRequired();
        builder.Property(entity => entity.Year).HasColumnName("year");
        builder.Property(entity => entity.YearKey).HasColumnName("year_key").IsRequired();
        builder.Property(entity => entity.ReservedAt).HasColumnName("reserved_at").IsRequired();
        builder.HasIndex(entity => new { entity.GroupId, entity.NormalizedTitle, entity.YearKey })
            .IsUnique().HasDatabaseName("ux_recovery_novel_queries_group_query");
    }
}