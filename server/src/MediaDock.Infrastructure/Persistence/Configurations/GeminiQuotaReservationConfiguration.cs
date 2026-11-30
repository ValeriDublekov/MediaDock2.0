using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaDock.Infrastructure.Persistence.Configurations;

internal sealed class GeminiQuotaReservationConfiguration : IEntityTypeConfiguration<GeminiQuotaReservationEntity>
{
    public void Configure(EntityTypeBuilder<GeminiQuotaReservationEntity> builder)
    {
        builder.ToTable("gemini_quota_reservations", table => table.HasCheckConstraint(
            "ck_gemini_quota_reservations_input_tokens", "input_tokens > 0"));
        builder.HasKey(entity => entity.Id).HasName("pk_gemini_quota_reservations");
        builder.Property(entity => entity.Id).HasColumnName("id");
        builder.Property(entity => entity.ReservedAt).HasColumnName("reserved_at").IsRequired();
        builder.Property(entity => entity.InputTokens).HasColumnName("input_tokens").IsRequired();
        builder.Property(entity => entity.ProviderBlockedUntil).HasColumnName("provider_blocked_until");
        builder.HasIndex(entity => entity.ReservedAt).HasDatabaseName("ix_gemini_quota_reservations_reserved_at");
    }
}