using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaDock.Infrastructure.Persistence.Configurations;

internal sealed class RecoveryOperationConfiguration : IEntityTypeConfiguration<RecoveryOperation>
{
    public void Configure(EntityTypeBuilder<RecoveryOperation> builder)
    {
        builder.ToTable("recovery_operations", table =>
        {
            table.HasCheckConstraint("ck_recovery_operations_state", "state IN ('pending', 'planned', 'searching', 'awaiting_selection', 'deferred', 'needs_review', 'exhausted', 'superseded')");
            table.HasCheckConstraint("ck_recovery_operations_version", "version >= 0");
            table.HasCheckConstraint("ck_recovery_operations_lease", "(lease_id IS NULL) = (lease_until IS NULL)");
        });
        builder.HasKey(entity => entity.Id).HasName("pk_recovery_operations");
        builder.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(entity => entity.EvidenceFingerprint).HasColumnName("evidence_fingerprint").HasMaxLength(64).IsRequired();
        builder.Property(entity => entity.SourceId).HasColumnName("source_id").IsRequired();
        builder.Property(entity => entity.SourceItemKey).HasColumnName("source_item_key").IsRequired();
        builder.Property(entity => entity.OriginalLogId).HasColumnName("original_log_id").IsRequired();
        builder.Property(entity => entity.BackgroundJobId).HasColumnName("background_job_id");
        builder.Property(entity => entity.State).HasColumnName("state").HasMaxLength(32).IsRequired();
        builder.Property(entity => entity.Version).HasColumnName("version").IsRequired();
        builder.Property(entity => entity.LeaseId).HasColumnName("lease_id");
        builder.Property(entity => entity.LeaseUntil).HasColumnName("lease_until");
        builder.Property(entity => entity.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(entity => entity.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(entity => entity.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.HasIndex(entity => entity.EvidenceFingerprint).IsUnique().HasDatabaseName("ux_recovery_operations_evidence");
        builder.HasOne<BackgroundJob>().WithMany().HasForeignKey(entity => entity.BackgroundJobId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_recovery_operations_background_job");
        builder.HasIndex(entity => entity.BackgroundJobId).IsUnique().HasDatabaseName("ux_recovery_operations_background_job");
    }
}