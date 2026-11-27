using MediaDock.Application.Matching;

namespace MediaDock.Application.Metadata;

public enum MetadataLookupStatus
{
    Found,
    ConfirmedNotFound,
    QuotaExceeded,
    RequestBudgetExhausted,
    TransportFailure,
    AuthenticationFailure,
    InvalidRequest,
    ProviderFailure
}

public enum OmdbRequestPurpose
{
    RssIngestion,
    OscarEnrichment,
    GoldenGlobeEnrichment,
    ImdbTitleEnrichment,
    InteractiveLookup,
    InteractiveDiagnostic,
    RssMatchRecovery
}

public static class OmdbRequestBudgetLimits
{
    public const int MaximumDailyRequests = 1000;
    public const int MaximumDailyEnrichmentRequests = 900;
    public const int MaximumDailyRecoveryRequests = 30;
}

public sealed record MetadataDetails(
    string Title,
    int? Year,
    string? ImdbId,
    string MediaType,
    string SourceType,
    string ContentKind,
    BroadcastRange? BroadcastRange,
    decimal? ImdbRating,
    long? ImdbVotes,
    decimal? Metascore,
    string[] Genres,
    string[] Countries,
    string? Director,
    string? Plot,
    string? PosterUrl,
    string? Runtime,
    string? Awards,
    string? BoxOffice);

public static class ImdbIdNormalizer
{
    public static string? Normalize(string? imdbId) =>
        string.IsNullOrWhiteSpace(imdbId) ? null : imdbId.Trim().ToLowerInvariant();

    public static bool IsValid(string? imdbId)
    {
        var normalizedImdbId = Normalize(imdbId);
        return normalizedImdbId is { Length: >= 9 and <= 12 }
            && normalizedImdbId.StartsWith("tt", StringComparison.Ordinal)
            && normalizedImdbId.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    public static bool IsCompatible(string? first, string? second)
    {
        var normalizedFirst = Normalize(first);
        var normalizedSecond = Normalize(second);
        return normalizedFirst is null
            || normalizedSecond is null
            || string.Equals(normalizedFirst, normalizedSecond, StringComparison.Ordinal);
    }
}

public sealed record MetadataLookupResult(
    MetadataLookupStatus Status,
    MetadataDetails? Metadata = null,
    int HttpAttempts = 0,
    string? ErrorCode = null,
    string? ProviderMessage = null);

public sealed record MetadataSearchCandidate(string Title, int? Year, string? ImdbId, string SourceType);

public sealed record MetadataSearchResult(
    MetadataLookupStatus Status,
    IReadOnlyList<MetadataSearchCandidate> Candidates,
    int TotalResults,
    int HttpAttempts = 0,
    string? ErrorCode = null);

public interface IOmdbClient
{
    Task<MetadataLookupResult> LookupAsync(
        string title,
        int? year,
        string sourceType,
        CancellationToken cancellationToken = default,
        OmdbRequestPurpose requestPurpose = OmdbRequestPurpose.RssIngestion,
        string? imdbId = null);

    Task<MetadataSearchResult> SearchAsync(
        string title,
        string? sourceType,
        int page,
        CancellationToken cancellationToken = default,
        OmdbRequestPurpose requestPurpose = OmdbRequestPurpose.RssIngestion) =>
        Task.FromResult(new MetadataSearchResult(
            MetadataLookupStatus.ProviderFailure,
            [],
            0,
            ErrorCode: "search_not_supported"));
}

public interface IOmdbClientFactory
{
    IOmdbClient Create(string apiKey, int dailyRequestLimit);

    IOmdbClient CreateRecovery(string apiKey, int dailyRequestLimit, Guid groupId) =>
        throw new NotSupportedException("Recovery clients are not supported by this factory.");
}

public enum OmdbRecoveryReservation
{
    Allowed,
    AttemptBudgetExhausted,
    DailyBudgetExhausted
}

public interface IOmdbAttemptBudget
{
    Task<OmdbRecoveryReservation> TryReserveRequestAsync(
        DateOnly utcDate, int dailyRequestLimit, DateTimeOffset requestAt, CancellationToken cancellationToken = default);
}

public interface IOmdbRequestBudget
{
    Task<bool> TryReserveAsync(
        DateOnly utcDate,
        OmdbRequestPurpose requestPurpose,
        int dailyRequestLimit,
        CancellationToken cancellationToken = default,
        DateTimeOffset? requestAt = null);

    Task RecordProviderErrorAsync(
        DateOnly utcDate,
        string errorCode,
        bool providerQuotaExceeded,
        CancellationToken cancellationToken = default,
        DateTimeOffset? errorAt = null);

    Task RecordProviderSuccessAsync(
        DateOnly utcDate,
        CancellationToken cancellationToken = default,
        DateTimeOffset? completedAt = null);

    Task MarkQuotaRecoveryAttemptedAsync(
        DateOnly utcDate,
        DateTimeOffset attemptedAt,
        CancellationToken cancellationToken = default);

    Task MarkQuotaRecoverySucceededAsync(
        DateOnly utcDate,
        DateTimeOffset succeededAt,
        CancellationToken cancellationToken = default);

    Task ResetDailyUsageAsync(
        DateOnly utcDate,
        CancellationToken cancellationToken = default);
}

public sealed record MetadataCacheValue(
    string LookupTitle,
    int? LookupYear,
    string LookupYearSemantics,
    string SourceType,
    MetadataLookupStatus Status,
    MetadataDetails? Metadata,
    DateTimeOffset FetchedAt,
    DateTimeOffset ExpiresAt,
    string? LookupIdentity = null);

public sealed record ImdbTitleLookupCandidate(bool IsEnriched, MetadataDetails Metadata);

public interface IImdbTitleLookup
{
    Task<IReadOnlyList<ImdbTitleLookupCandidate>> FindByTitleAndYearAsync(
        string title,
        int year,
        string sourceType,
        CancellationToken cancellationToken = default);
}

public interface IMetadataCacheStore
{
    Task<MetadataCacheValue?> GetAsync(
        string cacheKey,
        CancellationToken cancellationToken = default);

    async Task<MetadataCacheValue?> GetByTitleAsync(
        string normalizedTitle,
        string sourceType,
        CancellationToken cancellationToken = default) => null;

    async Task<MetadataCacheValue?> GetByImdbIdAsync(
        string imdbId,
        string sourceType,
        CancellationToken cancellationToken = default) => null;

    Task StoreAsync(
        string cacheKey,
        MetadataCacheValue value,
        CancellationToken cancellationToken = default);
}

public sealed record MetadataResolution(
    MetadataLookupStatus Status,
    MetadataDetails? Metadata,
    bool CacheHit,
    int HttpAttempts,
    string? ErrorCode = null,
    bool IsImdbTitleCatalogHit = false);
