using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaDock.Infrastructure.Persistence.Configurations;

internal sealed class FavoriteAvailabilityNotificationConfiguration : IEntityTypeConfiguration<FavoriteAvailabilityNotification>
{
    public void Configure(EntityTypeBuilder<FavoriteAvailabilityNotification> builder)
    {
        builder.ToTable("favorite_availability_notifications");
        builder.HasKey(entity => entity.Id).HasName("pk_favorite_availability_notifications");
        builder.Property(entity => entity.Id).HasColumnName("id");
        builder.Property(entity => entity.UserId).HasColumnName("user_id");
        builder.Property(entity => entity.TorrentReleaseId).HasColumnName("torrent_release_id");
        builder.Property(entity => entity.ImdbId).HasColumnName("imdb_id").HasMaxLength(32).IsRequired();
        builder.Property(entity => entity.CreatedAt).HasColumnName("created_at");
        builder.Property(entity => entity.SentAt).HasColumnName("sent_at");
        builder.HasIndex(entity => new { entity.UserId, entity.TorrentReleaseId }).IsUnique();
        builder.HasIndex(entity => new { entity.SentAt, entity.CreatedAt });
        builder.HasOne(entity => entity.User).WithMany().HasForeignKey(entity => entity.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(entity => entity.ImdbTitle).WithMany().HasForeignKey(entity => entity.ImdbId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(entity => entity.TorrentRelease).WithMany().HasForeignKey(entity => entity.TorrentReleaseId).OnDelete(DeleteBehavior.Cascade);
    }
}