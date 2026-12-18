using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Persistence;

public sealed class MediaDockDbContext : DbContext
{
    public MediaDockDbContext(DbContextOptions<MediaDockDbContext> options)
        : base(options)
    {
    }

    public DbSet<ImdbTitle> ImdbTitles => Set<ImdbTitle>();
    public DbSet<Source> Sources => Set<Source>();
    public DbSet<RssItemProcessingState> RssItemStates => Set<RssItemProcessingState>();
    public DbSet<ScanRun> ScanRuns => Set<ScanRun>();
    public DbSet<ParseLog> ParseLogs => Set<ParseLog>();
    public DbSet<AppSetting> Settings => Set<AppSetting>();
    public DbSet<MetadataCacheEntry> MetadataCache => Set<MetadataCacheEntry>();
    public DbSet<RssFeedPreviewSnapshot> RssFeedPreviewSnapshots => Set<RssFeedPreviewSnapshot>();
    public DbSet<OmdbDailyUsage> OmdbDailyUsage => Set<OmdbDailyUsage>();
    public DbSet<GeminiQuotaReservationEntity> GeminiQuotaReservations => Set<GeminiQuotaReservationEntity>();
    public DbSet<RecoveryOmdbAttemptCount> RecoveryOmdbAttemptCounts => Set<RecoveryOmdbAttemptCount>();
    public DbSet<RecoveryNovelQuery> RecoveryNovelQueries => Set<RecoveryNovelQuery>();
    public DbSet<RecoveryOperation> RecoveryOperations => Set<RecoveryOperation>();
    public DbSet<RecoveryAiDecision> RecoveryAiDecisions => Set<RecoveryAiDecision>();
    public DbSet<OscarMovie> OscarMovies => Set<OscarMovie>();
    public DbSet<OscarNomination> OscarNominations => Set<OscarNomination>();
    public DbSet<OscarEnrichmentRun> OscarEnrichmentRuns => Set<OscarEnrichmentRun>();
    public DbSet<GoldenGlobeAward> GoldenGlobeAwards => Set<GoldenGlobeAward>();
    public DbSet<GoldenGlobeTitle> GoldenGlobeTitles => Set<GoldenGlobeTitle>();
    public DbSet<GoldenGlobeNomination> GoldenGlobeNominations => Set<GoldenGlobeNomination>();
    public DbSet<ImdbFavoriteMovie> ImdbFavoriteMovies => Set<ImdbFavoriteMovie>();
    public DbSet<FavoriteAvailabilityNotification> FavoriteAvailabilityNotifications => Set<FavoriteAvailabilityNotification>();
    public DbSet<UserIgnoredMovie> UserIgnoredMovies => Set<UserIgnoredMovie>();
    public DbSet<UserIgnoredEpgTitle> UserIgnoredEpgTitles => Set<UserIgnoredEpgTitle>();
    public DbSet<TorrentMovie> TorrentMovies => Set<TorrentMovie>();
    public DbSet<TorrentRelease> TorrentReleases => Set<TorrentRelease>();
    public DbSet<BackgroundJob> BackgroundJobs => Set<BackgroundJob>();
    public DbSet<BackgroundJobEvent> BackgroundJobEvents => Set<BackgroundJobEvent>();
    public DbSet<BackgroundSchedulerState> BackgroundSchedulerStates => Set<BackgroundSchedulerState>();
    public DbSet<PersonalRating> PersonalRatings => Set<PersonalRating>();
    public DbSet<GeneralRecommendationSettings> GeneralRecommendationSettings => Set<GeneralRecommendationSettings>();
    public DbSet<AwardCategoryAlias> AwardCategoryAliases => Set<AwardCategoryAlias>();
    public DbSet<RecommendationAwardWeight> RecommendationAwardWeights => Set<RecommendationAwardWeight>();
    public DbSet<AwardCategoryDefinition> AwardCategories => Set<AwardCategoryDefinition>();
    public DbSet<AwardCategoryParticipation> AwardCategoryParticipation => Set<AwardCategoryParticipation>();
    public DbSet<AwardCategoryWeightBinding> AwardCategoryWeightBindings => Set<AwardCategoryWeightBinding>();
    public DbSet<AwardCategoryAliasRevisionEntity> AwardCategoryAliasRevisions => Set<AwardCategoryAliasRevisionEntity>();
    public DbSet<AwardEditionEntity> AwardEditions => Set<AwardEditionEntity>();
    public DbSet<AwardEditionEquivalenceEntity> AwardEditionEquivalences => Set<AwardEditionEquivalenceEntity>();
    public DbSet<AwardNominationEntity> AwardNominations => Set<AwardNominationEntity>();
    public DbSet<AwardCaptureEntity> AwardCaptures => Set<AwardCaptureEntity>();
    public DbSet<AwardSectionObservationEntity> AwardSectionObservations => Set<AwardSectionObservationEntity>();
    public DbSet<AwardCardObservationEntity> AwardCardObservations => Set<AwardCardObservationEntity>();
    public DbSet<AwardNominationWorkEntity> AwardNominationWorks => Set<AwardNominationWorkEntity>();
    public DbSet<AwardNomineeEntity> AwardNominees => Set<AwardNomineeEntity>();
    public DbSet<AwardCreditEntity> AwardCredits => Set<AwardCreditEntity>();
    public DbSet<AwardNominationRevisionEntity> AwardNominationRevisions => Set<AwardNominationRevisionEntity>();
    public DbSet<AwardNominationAliasEntity> AwardNominationAliases => Set<AwardNominationAliasEntity>();
    public DbSet<User> Users => Set<User>();
    public DbSet<ExternalIdentity> ExternalIdentities => Set<ExternalIdentity>();
    public DbSet<RegistrationRequest> RegistrationRequests => Set<RegistrationRequest>();
    public DbSet<EpgChannel> EpgChannels => Set<EpgChannel>();
    public DbSet<EpgTitle> EpgTitles => Set<EpgTitle>();
    public DbSet<EpgTitleKey> EpgTitleKeys => Set<EpgTitleKey>();
    public DbSet<EpgTitleObservation> EpgTitleObservations => Set<EpgTitleObservation>();
    public DbSet<EpgEpisode> EpgEpisodes => Set<EpgEpisode>();
    public DbSet<EpgAiring> EpgAirings => Set<EpgAiring>();
    public DbSet<EpgChannelDayCoverage> EpgChannelDayCoverage => Set<EpgChannelDayCoverage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(MediaDockDbContext).Assembly);
    }
}
