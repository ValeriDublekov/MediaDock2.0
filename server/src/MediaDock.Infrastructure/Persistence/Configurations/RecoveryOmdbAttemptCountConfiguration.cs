using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaDock.Infrastructure.Persistence.Configurations;

internal sealed class RecoveryOmdbAttemptCountConfiguration : IEntityTypeConfiguration<RecoveryOmdbAttemptCount>
{
    public void Configure(EntityTypeBuilder<RecoveryOmdbAttemptCount> builder)
    {
        builder.ToTable("recovery_omdb_attempt_counts", table => table.HasCheckConstraint(
            "ck_recovery_omdb_attempt_counts_attempts", "attempts BETWEEN 1 AND 6"));
        builder.HasKey(entity => entity.GroupId).HasName("pk_recovery_omdb_attempt_counts");
        builder.Property(entity => entity.GroupId).HasColumnName("group_id").ValueGeneratedNever();
        builder.Property(entity => entity.Attempts).HasColumnName("attempts").IsRequired();
    }
}