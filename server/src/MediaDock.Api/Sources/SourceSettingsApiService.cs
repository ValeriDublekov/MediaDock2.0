using MediaDock.Api.Middleware;
using MediaDock.Application.Ingestion;
using MediaDock.Application.Metadata;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using MediaDock.Infrastructure.Metadata;
using MediaDock.Infrastructure.Rss;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MediaDock.Api.Sources;

internal interface ISourceSettingsApiService
{
    Task<IReadOnlyList<SourceProfileResponse>> GetSourceProfilesAsync(CancellationToken cancellationToken);

    Task<SourceUrlResponse> AddSourceUrlAsync(
        string profileId,
        SourceUrlRequest request,
        CancellationToken cancellationToken);

    Task<SourceUrlResponse> ReplaceSourceUrlAsync(
        string profileId,
        long id,
        SourceUrlRequest request,
        CancellationToken cancellationToken);

    Task RemoveSourceUrlAsync(string profileId, long id, CancellationToken cancellationToken);

    Task<SettingsResponse> GetSettingsAsync(CancellationToken cancellationToken);

    Task<SettingsResponse> UpdateSettingsAsync(
        UpdateSettingsRequest request,
        CancellationToken cancellationToken);

    Task<ProviderSettingsResponse> GetProviderSettingsAsync(CancellationToken cancellationToken);

    Task<GeminiSettingsResponse> GetGeminiSettingsAsync(CancellationToken cancellationToken);

    Task<GeminiSettingsResponse> UpdateGeminiSettingsAsync(UpdateGeminiSettingsRequest request, CancellationToken cancellationToken);

    Task<IReadOnlyList<GeminiDailyUsageResponse>> GetGeminiDailyUsageAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<OmdbDailyUsageResponse>> GetOmdbDailyUsageAsync(CancellationToken cancellationToken);

    Task<OmdbDiagnosticResponse> TestOmdbApiAsync(CancellationToken cancellationToken);

    Task<ProviderSettingsResponse> UpdateProviderSettingsAsync(
        UpdateProviderSettingsRequest request,
        CancellationToken cancellationToken);
}

internal sealed class SourceSettingsApiService(
    MediaDockDbContext dbContext,
    IOmdbClientFactory omdbClientFactory,
    IOmdbRequestBudget omdbRequestBudget,
    IDataProtectionProvider dataProtectionProvider) : ISourceSettingsApiService
{
    private const string DiagnosticImdbId = "tt16311594";

    public async Task<IReadOnlyList<SourceProfileResponse>> GetSourceProfilesAsync(CancellationToken cancellationToken)
    {
        var sources = await dbContext.Sources
            .AsNoTracking()
            .Where(source => source.IsEnabled)
            .OrderBy(source => source.Id)
            .Select(source => new SourceProfileUrl(source.Id, source.FeedType, source.Url))
            .ToListAsync(cancellationToken);

        return RssFeedTypes.Profiles
            .Select(profile => new SourceProfileResponse(
                profile.Id,
                profile.Name,
                sources.Where(source => source.FeedType == profile.Id)
                    .Select(source => new SourceUrlResponse(source.Id, source.Url))
                    .ToArray()))
            .ToArray();
    }

    public async Task<SourceUrlResponse> AddSourceUrlAsync(
        string profileId,
        SourceUrlRequest request,
        CancellationToken cancellationToken)
    {
        var profile = GetProfile(profileId);
        var url = ValidateFeedUrl(request.Url);
        var existing = await dbContext.Sources.FirstOrDefaultAsync(source => source.Url == url, cancellationToken);
        if (existing is not null)
        {
            if (existing.IsEnabled)
            {
                if (existing.FeedType != profile.Id)
                {
                    throw new ApiConflictException("This URL is already assigned to another profile.");
                }

                throw new ApiConflictException("This URL is already configured in the profile.");
            }

            // A removed URL is retained for occurrence/parse-log history. Reusing it
            // from another profile is the supported way to repair a misclassified feed.
            existing.FeedType = profile.Id;
            existing.Name = profile.Name;
            existing.IsEnabled = true;
            await dbContext.SaveChangesAsync(cancellationToken);
            return new SourceUrlResponse(existing.Id, existing.Url);
        }

        var source = new Source
        {
            StableKey = $"{profile.Id}-{Guid.NewGuid():N}",
            Name = profile.Name,
            FeedType = profile.Id,
            Url = url,
            IsEnabled = true
        };
        dbContext.Sources.Add(source);
        await dbContext.SaveChangesAsync(cancellationToken);
        return new SourceUrlResponse(source.Id, source.Url);
    }

    public async Task<SourceUrlResponse> ReplaceSourceUrlAsync(
        string profileId,
        long id,
        SourceUrlRequest request,
        CancellationToken cancellationToken)
    {
        var profile = GetProfile(profileId);
        var url = ValidateFeedUrl(request.Url);
        var source = await dbContext.Sources.FirstOrDefaultAsync(
            entity => entity.Id == id && entity.FeedType == profile.Id && entity.IsEnabled,
            cancellationToken)
            ?? throw new ApiNotFoundException("RSS URL not found in this profile.");
        if (await dbContext.Sources.AnyAsync(
                entity => entity.Id != id && entity.Url == url && entity.IsEnabled,
                cancellationToken))
        {
            throw new ApiConflictException("This URL is already configured.");
        }

        source.Url = url;
        await dbContext.SaveChangesAsync(cancellationToken);
        return new SourceUrlResponse(source.Id, source.Url);
    }

    public async Task RemoveSourceUrlAsync(string profileId, long id, CancellationToken cancellationToken)
    {
        var profile = GetProfile(profileId);
        var source = await dbContext.Sources.FirstOrDefaultAsync(
            entity => entity.Id == id && entity.FeedType == profile.Id && entity.IsEnabled,
            cancellationToken)
            ?? throw new ApiNotFoundException("RSS URL not found in this profile.");

        source.IsEnabled = false;
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<SettingsResponse> GetSettingsAsync(CancellationToken cancellationToken)
    {
        var settings = await dbContext.Settings
            .AsNoTracking()
            .Where(setting => setting.Id == 1)
            .Select(setting => new SettingsResponse(
                setting.ExcludedGenres,
                setting.ExcludedCountries,
                setting.MinMovieRating,
                setting.MinSeriesRating,
                setting.MinImdbVotes,
                setting.UpdatedAt))
            .SingleOrDefaultAsync(cancellationToken);

        return settings ?? new SettingsResponse([], [], 0m, 0m, 0, null);
    }

    public async Task<SettingsResponse> UpdateSettingsAsync(
        UpdateSettingsRequest request,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var excludedGenres = NormalizeFilterValues(request.ExcludedGenres, nameof(request.ExcludedGenres), errors);
        var excludedCountries = NormalizeFilterValues(request.ExcludedCountries, nameof(request.ExcludedCountries), errors);
        if (errors.Count > 0)
        {
            throw new ApiValidationException(errors);
        }

        var settings = await dbContext.Settings.SingleOrDefaultAsync(value => value.Id == 1, cancellationToken)
            ?? await GetOrCreateSettingsAsync(cancellationToken);

        settings.ExcludedGenres = excludedGenres;
        settings.ExcludedCountries = excludedCountries;
        settings.MinMovieRating = request.MinMovieRating;
        settings.MinSeriesRating = request.MinSeriesRating;
        settings.MinImdbVotes = request.MinImdbVotes;
        settings.UpdatedAt = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        return new SettingsResponse(
            settings.ExcludedGenres,
            settings.ExcludedCountries,
            settings.MinMovieRating,
            settings.MinSeriesRating,
            settings.MinImdbVotes,
            settings.UpdatedAt);
    }

    public async Task<ProviderSettingsResponse> GetProviderSettingsAsync(CancellationToken cancellationToken)
    {
        var settings = await dbContext.Settings
            .AsNoTracking()
            .Where(setting => setting.Id == 1)
            .SingleOrDefaultAsync(cancellationToken);

        return settings is null
            ? new ProviderSettingsResponse(false, 0, null)
            : ToProviderSettingsResponse(settings);
    }

    public async Task<GeminiSettingsResponse> GetGeminiSettingsAsync(CancellationToken cancellationToken)
    {
        var settings = await dbContext.Settings.AsNoTracking().SingleOrDefaultAsync(value => value.Id == 1, cancellationToken);
        return ToGeminiSettingsResponse(settings);
    }

    public async Task<GeminiSettingsResponse> UpdateGeminiSettingsAsync(UpdateGeminiSettingsRequest request, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.ApiKey is { Length: > 512 } || request.ApiKey?.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)) == true ||
            (request.ClearApiKey && !string.IsNullOrEmpty(request.ApiKey)))
        {
            errors[nameof(request.ApiKey)] = ["Provide a valid key or clear the saved key, not both."];
        }
        if (request.RequestsPerMinute is <= 0 or > 1000000 || request.InputTokensPerMinute is <= 0 or > 1000000000 ||
            request.RequestsPerDay is <= 0 or > 1000000000)
        {
            errors["quotas"] = ["Configured quotas must be positive and within supported limits."];
        }
        if (errors.Count > 0)
        {
            throw new ApiValidationException(errors);
        }

        var settings = await GetOrCreateSettingsAsync(cancellationToken);
        if (request.ClearApiKey)
        {
            settings.GeminiApiKeyProtected = null;
        }
        else if (!string.IsNullOrEmpty(request.ApiKey))
        {
            settings.GeminiApiKeyProtected = dataProtectionProvider.CreateProtector(GeminiRuntimeConfigurationReader.ProtectionPurpose).Protect(request.ApiKey);
        }
        settings.GeminiRequestsPerMinute = request.RequestsPerMinute;
        settings.GeminiInputTokensPerMinute = request.InputTokensPerMinute;
        settings.GeminiRequestsPerDay = request.RequestsPerDay;
        settings.UpdatedAt = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);
        return ToGeminiSettingsResponse(settings);
    }

    private static GeminiSettingsResponse ToGeminiSettingsResponse(AppSetting? settings) => new(
        !string.IsNullOrEmpty(settings?.GeminiApiKeyProtected),
        settings?.GeminiRequestsPerMinute,
        settings?.GeminiInputTokensPerMinute,
        settings?.GeminiRequestsPerDay);

    public async Task<IReadOnlyList<GeminiDailyUsageResponse>> GetGeminiDailyUsageAsync(CancellationToken cancellationToken)
    {
        var pacific = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, pacific).DateTime);
        var firstDay = today.AddDays(-29);
        var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(firstDay.ToDateTime(TimeOnly.MinValue), pacific));
        var end = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(today.AddDays(1).ToDateTime(TimeOnly.MinValue), pacific));
        var reservations = await dbContext.GeminiQuotaReservations.AsNoTracking()
            .Where(item => item.ReservedAt >= start && item.ReservedAt < end)
            .Select(item => item.ReservedAt).ToArrayAsync(cancellationToken);
        var counts = reservations.GroupBy(value => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(value, pacific).DateTime))
            .ToDictionary(group => group.Key, group => group.Count());
        return Enumerable.Range(0, 30).Select(offset => today.AddDays(-offset))
            .Select(day => new GeminiDailyUsageResponse(day, counts.GetValueOrDefault(day))).ToArray();
    }

    public async Task<IReadOnlyList<OmdbDailyUsageResponse>> GetOmdbDailyUsageAsync(
        CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var firstDay = today.AddDays(-29);
        return await dbContext.OmdbDailyUsage
            .AsNoTracking()
            .Where(usage => usage.UtcDate >= firstDay && usage.UtcDate <= today)
            .OrderByDescending(usage => usage.UtcDate)
            .Select(usage => new OmdbDailyUsageResponse(
                usage.UtcDate,
                usage.TotalRequests,
                usage.TorrentRequests,
                usage.TotalRequests - usage.TorrentRequests,
                usage.OscarRequests,
                usage.DailyRequestLimitReached,
                usage.TotalRequests - usage.TorrentRequests >= OmdbRequestBudgetLimits.MaximumDailyEnrichmentRequests,
                usage.ProviderQuotaExceeded,
                usage.LastErrorCode))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<OmdbDiagnosticResponse> TestOmdbApiAsync(CancellationToken cancellationToken)
    {
        var settings = await dbContext.Settings
            .AsNoTracking()
            .Where(setting => setting.Id == 1)
            .Select(setting => new { setting.OmdbApiKey, setting.OmdbDailyRequestLimit })
            .SingleOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(settings?.OmdbApiKey))
        {
            throw new ApiConflictException("Configure an OMDb API key before running the diagnostic request.");
        }
        if (settings.OmdbDailyRequestLimit <= 0)
        {
            throw new ApiConflictException("Configure a positive OMDb daily request limit before running the diagnostic request.");
        }

        var client = omdbClientFactory.Create(settings.OmdbApiKey, settings.OmdbDailyRequestLimit);
        var result = await client.LookupAsync(
            "MediaDock diagnostic lookup",
            null,
            "movie",
            cancellationToken: cancellationToken,
            requestPurpose: OmdbRequestPurpose.InteractiveDiagnostic,
            imdbId: DiagnosticImdbId);
        if (result.Status is MetadataLookupStatus.Found or MetadataLookupStatus.ConfirmedNotFound)
        {
            await omdbRequestBudget.ResetDailyUsageAsync(
                DateOnly.FromDateTime(DateTime.UtcNow),
                cancellationToken);
        }

        var status = DiagnosticStatus(result.Status);
        var message = result.ProviderMessage ?? result.ErrorCode switch
        {
            "daily_budget_exhausted" => "MediaDock's shared daily OMDb request limit is exhausted.",
            "timeout" => "The OMDb request timed out.",
            "transport_error" => "MediaDock could not connect to OMDb.",
            _ => result.Status == MetadataLookupStatus.Found
                ? "OMDb returned a title for the diagnostic IMDb ID."
                : "OMDb did not return a provider message."
        };

        return new OmdbDiagnosticResponse(
            DiagnosticImdbId,
            status,
            result.Status is MetadataLookupStatus.Found or MetadataLookupStatus.ConfirmedNotFound,
            message,
            result.Metadata?.Title,
            result.Metadata?.Year,
            result.HttpAttempts);
    }

    private static string DiagnosticStatus(MetadataLookupStatus status) => status switch
    {
        MetadataLookupStatus.Found => "found",
        MetadataLookupStatus.ConfirmedNotFound => "not_found",
        MetadataLookupStatus.QuotaExceeded => "quota_exceeded",
        MetadataLookupStatus.RequestBudgetExhausted => "daily_budget_exhausted",
        MetadataLookupStatus.TransportFailure => "transport_error",
        MetadataLookupStatus.AuthenticationFailure => "authentication_failed",
        MetadataLookupStatus.InvalidRequest => "invalid_request",
        _ => "provider_error"
    };

    public async Task<ProviderSettingsResponse> UpdateProviderSettingsAsync(
        UpdateProviderSettingsRequest request,
        CancellationToken cancellationToken)
    {
        var settings = await dbContext.Settings.SingleOrDefaultAsync(value => value.Id == 1, cancellationToken);
        var errors = new Dictionary<string, string[]>();
        if (request.ClearOmdbApiKey && !string.IsNullOrWhiteSpace(request.OmdbApiKey))
        {
            errors[nameof(request.OmdbApiKey)] = ["Provide a key or clear the saved key, not both."];
        }

        var hasOmdbApiKey = !request.ClearOmdbApiKey
            && (!string.IsNullOrWhiteSpace(request.OmdbApiKey)
                || !string.IsNullOrWhiteSpace(settings?.OmdbApiKey));
        if (hasOmdbApiKey && request.OmdbDailyRequestLimit <= 0)
        {
            errors[nameof(request.OmdbDailyRequestLimit)] =
                ["A positive shared daily request limit is required when an API key is configured."];
        }
        if (request.OmdbDailyRequestLimit > OmdbRequestBudgetLimits.MaximumDailyRequests)
        {
            errors[nameof(request.OmdbDailyRequestLimit)] =
                [$"The shared daily request limit cannot exceed {OmdbRequestBudgetLimits.MaximumDailyRequests}."];
        }

        if (errors.Count > 0)
        {
            throw new ApiValidationException(errors);
        }

        if (settings is null)
        {
            settings = await GetOrCreateSettingsAsync(cancellationToken);
        }

        if (request.ClearOmdbApiKey)
        {
            settings.OmdbApiKey = null;
        }
        else if (!string.IsNullOrWhiteSpace(request.OmdbApiKey))
        {
            settings.OmdbApiKey = request.OmdbApiKey.Trim();
        }

        settings.OmdbDailyRequestLimit = request.OmdbDailyRequestLimit;
        settings.UpdatedAt = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        return ToProviderSettingsResponse(settings);
    }

    private static RssFeedProfile GetProfile(string profileId) =>
        RssFeedTypes.Profiles.FirstOrDefault(profile => profile.Id == profileId)
        ?? throw new ApiValidationException(new Dictionary<string, string[]>
        {
            ["profileId"] = ["Unknown RSS profile."]
        });

    private static string ValidateFeedUrl(string url)
    {
        var trimmedUrl = url.Trim();
        if (trimmedUrl.Length <= 2048
            && !trimmedUrl.Any(char.IsWhiteSpace)
            && Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var uri)
            && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.Equals(
                uri.IdnHost.TrimEnd('.'),
                RssFeedTransport.AllowedFeedHost,
                StringComparison.OrdinalIgnoreCase))
        {
            return trimmedUrl;
        }

        throw new ApiValidationException(new Dictionary<string, string[]>
        {
            [nameof(SourceUrlRequest.Url)] = ["Feed URLs must use HTTPS on the configured feed host."]
        });
    }

    private static string[] NormalizeFilterValues(
        string[]? values,
        string propertyName,
        IDictionary<string, string[]> errors)
    {
        if (values is null || values.Any(value =>
                string.IsNullOrWhiteSpace(value) || value.Trim().Length > 100))
        {
            errors[propertyName] = ["Values must be non-empty and at most 100 characters."];
            return [];
        }

        return values
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private sealed record SourceProfileUrl(long Id, string FeedType, string Url);

    private static ProviderSettingsResponse ToProviderSettingsResponse(AppSetting settings) => new(
        !string.IsNullOrWhiteSpace(settings.OmdbApiKey),
        Math.Min(settings.OmdbDailyRequestLimit, OmdbRequestBudgetLimits.MaximumDailyRequests),
        settings.UpdatedAt);

    private async Task<AppSetting> GetOrCreateSettingsAsync(CancellationToken cancellationToken)
    {
        var settings = await dbContext.Settings.SingleOrDefaultAsync(value => value.Id == 1, cancellationToken);
        if (settings is not null)
        {
            return settings;
        }

        settings = new AppSetting { Id = 1, UpdatedAt = DateTimeOffset.UtcNow };
        dbContext.Settings.Add(settings);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return settings;
        }
        catch (DbUpdateException exception) when (IsSettingsSingletonViolation(exception))
        {
            dbContext.ChangeTracker.Clear();
            return await dbContext.Settings.SingleAsync(value => value.Id == 1, cancellationToken);
        }
    }

    private static bool IsSettingsSingletonViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "pk_settings"
        };
}
