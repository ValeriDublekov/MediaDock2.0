using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaDock.Infrastructure.Persistence.Configurations;

internal sealed class RecoveryAiDecisionConfiguration : IEntityTypeConfiguration<RecoveryAiDecision>
{
    public void Configure(EntityTypeBuilder<RecoveryAiDecision> builder)
    {
        builder.ToTable("recovery_ai_decisions", table =>
        {
            table.HasCheckConstraint("ck_recovery_ai_decisions_stage", "stage IN ('recommend', 'select', 'final_select')");
            table.HasCheckConstraint("ck_recovery_ai_decisions_completion", "(completed_at IS NULL) = (decision_json IS NULL)");
            table.HasCheckConstraint("ck_recovery_ai_decisions_size", "decision_json IS NULL OR length(decision_json) <= 8192");
        });
        builder.HasKey(entity => new { entity.OperationId, entity.Stage }).HasName("pk_recovery_ai_decisions");
        builder.Property(entity => entity.OperationId).HasColumnName("operation_id");
        builder.Property(entity => entity.Stage).HasColumnName("stage").HasMaxLength(16);
        builder.Property(entity => entity.Model).HasColumnName("model").HasMaxLength(80).IsRequired();
        builder.Property(entity => entity.ContractVersion).HasColumnName("contract_version").HasMaxLength(80).IsRequired();
        builder.Property(entity => entity.ReservationLeaseId).HasColumnName("reservation_lease_id").IsRequired();
        builder.Property(entity => entity.ReservationVersion).HasColumnName("reservation_version").IsRequired();
        builder.Property(entity => entity.ReservedAt).HasColumnName("reserved_at").IsRequired();
        builder.Property(entity => entity.CompletedAt).HasColumnName("completed_at");
        builder.Property(entity => entity.DecisionJson).HasColumnName("decision_json");
        builder.HasOne<RecoveryOperation>().WithMany().HasForeignKey(entity => entity.OperationId)
            .OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_recovery_ai_decisions_operation");
    }
}