using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaDock.Infrastructure.Persistence.Configurations;

internal sealed class EpgChannelConfiguration : IEntityTypeConfiguration<EpgChannel>
{
    public void Configure(EntityTypeBuilder<EpgChannel> builder)
    {
        builder.ToTable("epg_channels");
        builder.HasKey(item => item.Id).HasName("pk_epg_channels");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(item => item.ExternalChannelId).HasColumnName("external_channel_id").HasMaxLength(255).IsRequired();
        builder.Property(item => item.Name).HasColumnName("name").HasMaxLength(255).IsRequired();
        builder.Property(item => item.SortOrder).HasColumnName("sort_order");
        builder.Property(item => item.IsActive).HasColumnName("is_active");
        builder.HasIndex(item => new { item.Source, item.ExternalChannelId }).IsUnique().HasDatabaseName("ux_epg_channels_source_external_id");
        builder.HasData(
            Channel(1, "bTV", "btv.bg"), Channel(2, "Nova TV", "nova.bg"),
            Channel(3, "Diema", "diema.bg"), Channel(4, "MovieStar", "moviestar.bg"),
            Channel(5, "KinoNova", "kinonova.bg"), Channel(6, "bTV Action", "btvaction.bg"),
            Channel(7, "bTV Cinema", "btvcinema.bg"), Channel(8, "bTV Comedy", "btvcomedy.bg"),
            Channel(9, "bTV Story", "btvstory.bg"), Channel(10, "Discovery Channel", "discoverychannel.bg"),
            Channel(11, "National Geographic", "natgeo.bg"), Channel(12, "Viasat History", "history.viasat.bg"));
    }

    private static EpgChannel Channel(int id, string name, string externalId) => new()
    {
        Id = id, Source = "harrygg", Name = name, ExternalChannelId = externalId, SortOrder = id, IsActive = true
    };
}

internal sealed class EpgTitleConfiguration : IEntityTypeConfiguration<EpgTitle>
{
    public void Configure(EntityTypeBuilder<EpgTitle> builder)
    {
        builder.ToTable("epg_titles", table =>
        {
            table.HasCheckConstraint("ck_epg_titles_automatic_type", "automatic_type IN ('movie', 'series', 'show')");
            table.HasCheckConstraint("ck_epg_titles_manual_type", "manual_type IS NULL OR manual_type IN ('movie', 'series', 'show')");
        });
        builder.HasKey(item => item.Id).HasName("pk_epg_titles");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.Title).HasColumnName("title").HasMaxLength(1000).IsRequired();
        builder.Property(item => item.NormalizedName).HasColumnName("normalized_name").HasMaxLength(1000).IsRequired();
        builder.Property(item => item.AutomaticType).HasColumnName("automatic_type").HasMaxLength(16).IsRequired();
        builder.Property(item => item.ManualType).HasColumnName("manual_type").HasMaxLength(16);
        builder.Property(item => item.Description).HasColumnName("description");
        builder.HasIndex(item => item.NormalizedName).HasDatabaseName("ix_epg_titles_normalized_name");
    }
}

internal sealed class EpgTitleKeyConfiguration : IEntityTypeConfiguration<EpgTitleKey>
{
    public void Configure(EntityTypeBuilder<EpgTitleKey> builder)
    {
        builder.ToTable("epg_title_keys", table => table.HasCheckConstraint("ck_epg_title_keys_version", "version > 0"));
        builder.HasKey(item => item.Id).HasName("pk_epg_title_keys");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.Version).HasColumnName("version");
        builder.Property(item => item.Kind).HasColumnName("kind").HasMaxLength(32).IsRequired();
        builder.Property(item => item.Value).HasColumnName("value").HasMaxLength(64).IsRequired();
        builder.Property(item => item.TitleId).HasColumnName("title_id");
        builder.Property(item => item.ChannelId).HasColumnName("channel_id");
        builder.Property(item => item.ManualOnly).HasColumnName("manual_only");
        builder.HasIndex(item => new { item.Version, item.Kind, item.Value }).IsUnique().HasDatabaseName("ux_epg_title_keys_identity");
        builder.HasOne<EpgTitle>().WithMany().HasForeignKey(item => item.TitleId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EpgChannel>().WithMany().HasForeignKey(item => item.ChannelId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EpgTitleObservationConfiguration : IEntityTypeConfiguration<EpgTitleObservation>
{
    public void Configure(EntityTypeBuilder<EpgTitleObservation> builder)
    {
        builder.ToTable("epg_title_observations");
        builder.HasKey(item => new { item.ChannelId, item.NormalizedName, item.TitleId }).HasName("pk_epg_title_observations");
        builder.Property(item => item.ChannelId).HasColumnName("channel_id");
        builder.Property(item => item.NormalizedName).HasColumnName("normalized_name").HasMaxLength(1000);
        builder.Property(item => item.TitleId).HasColumnName("title_id");
        builder.HasOne<EpgTitle>().WithMany().HasForeignKey(item => item.TitleId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EpgChannel>().WithMany().HasForeignKey(item => item.ChannelId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EpgEpisodeConfiguration : IEntityTypeConfiguration<EpgEpisode>
{
    public void Configure(EntityTypeBuilder<EpgEpisode> builder)
    {
        builder.ToTable("epg_episodes", table => table.HasCheckConstraint("ck_epg_episodes_numbers", "season_number >= 0 AND episode_number >= 0"));
        builder.HasKey(item => item.Id).HasName("pk_epg_episodes");
        builder.HasAlternateKey(item => new { item.Id, item.TitleId }).HasName("ak_epg_episodes_id_title_id");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.TitleId).HasColumnName("title_id");
        builder.Property(item => item.SeasonNumber).HasColumnName("season_number");
        builder.Property(item => item.EpisodeNumber).HasColumnName("episode_number");
        builder.Property(item => item.Description).HasColumnName("description");
        builder.HasIndex(item => new { item.TitleId, item.SeasonNumber, item.EpisodeNumber }).IsUnique().HasDatabaseName("ux_epg_episodes_identity");
        builder.HasOne<EpgTitle>().WithMany().HasForeignKey(item => item.TitleId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EpgAiringConfiguration : IEntityTypeConfiguration<EpgAiring>
{
    public void Configure(EntityTypeBuilder<EpgAiring> builder)
    {
        builder.ToTable("epg_airings", table =>
        {
            table.HasCheckConstraint("ck_epg_airings_interval", "ends_at IS NULL OR ends_at > starts_at");
            table.HasCheckConstraint("ck_epg_airings_status", "status IN ('active', 'unconfirmed', 'replaced')");
        });
        builder.HasKey(item => item.Id).HasName("pk_epg_airings");
        builder.Property(item => item.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(item => item.ChannelId).HasColumnName("channel_id");
        builder.Property(item => item.TitleId).HasColumnName("title_id");
        builder.Property(item => item.EpisodeId).HasColumnName("episode_id");
        builder.Property(item => item.StartsAt).HasColumnName("starts_at");
        builder.Property(item => item.EndsAt).HasColumnName("ends_at");
        builder.Property(item => item.OriginalTitle).HasColumnName("original_title").HasMaxLength(1000).IsRequired();
        builder.Property(item => item.Description).HasColumnName("description");
        builder.Property(item => item.LastImportJobId).HasColumnName("last_import_job_id");
        builder.Property(item => item.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
        builder.HasIndex(item => new { item.ChannelId, item.StartsAt }).IsUnique().HasDatabaseName("ux_epg_airings_channel_start");
        builder.HasIndex(item => new { item.StartsAt, item.ChannelId }).HasDatabaseName("ix_epg_airings_start_channel");
        builder.HasIndex(item => new { item.TitleId, item.ChannelId, item.StartsAt }).HasDatabaseName("ix_epg_airings_title_channel_start");
        builder.HasOne<EpgChannel>().WithMany().HasForeignKey(item => item.ChannelId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EpgTitle>().WithMany().HasForeignKey(item => item.TitleId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EpgEpisode>().WithMany().HasForeignKey(item => new { item.EpisodeId, item.TitleId })
            .HasPrincipalKey(item => new { item.Id, item.TitleId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BackgroundJob>().WithMany().HasForeignKey(item => item.LastImportJobId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EpgChannelDayCoverageConfiguration : IEntityTypeConfiguration<EpgChannelDayCoverage>
{
    public void Configure(EntityTypeBuilder<EpgChannelDayCoverage> builder)
    {
        builder.ToTable("epg_channel_day_coverage", table => table.HasCheckConstraint("ck_epg_coverage_counts", "available_slot_count >= 0 AND latest_attempt_slot_count >= 0 AND rejected_count >= 0"));
        builder.HasKey(item => new { item.ChannelId, item.Date }).HasName("pk_epg_channel_day_coverage");
        builder.Property(item => item.ChannelId).HasColumnName("channel_id");
        builder.Property(item => item.Date).HasColumnName("date");
        builder.Property(item => item.AvailableIntervals).HasColumnName("available_intervals").HasColumnType("jsonb").IsRequired();
        builder.Property(item => item.LatestAttemptIntervals).HasColumnName("latest_attempt_intervals").HasColumnType("jsonb").IsRequired();
        builder.Property(item => item.AvailableSlotCount).HasColumnName("available_slot_count");
        builder.Property(item => item.LatestAttemptSlotCount).HasColumnName("latest_attempt_slot_count");
        builder.Property(item => item.RejectedCount).HasColumnName("rejected_count");
        builder.Property(item => item.LatestAttemptJobId).HasColumnName("latest_attempt_job_id");
        builder.HasOne<EpgChannel>().WithMany().HasForeignKey(item => item.ChannelId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BackgroundJob>().WithMany().HasForeignKey(item => item.LatestAttemptJobId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class UserIgnoredEpgTitleConfiguration : IEntityTypeConfiguration<UserIgnoredEpgTitle>
{
    public void Configure(EntityTypeBuilder<UserIgnoredEpgTitle> builder)
    {
        builder.ToTable("user_ignored_epg_titles");
        builder.HasKey(item => new { item.UserId, item.TitleId }).HasName("pk_user_ignored_epg_titles");
        builder.Property(item => item.UserId).HasColumnName("user_id");
        builder.Property(item => item.TitleId).HasColumnName("title_id");
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.HasOne<User>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EpgTitle>().WithMany().HasForeignKey(item => item.TitleId).OnDelete(DeleteBehavior.Restrict);
    }
}