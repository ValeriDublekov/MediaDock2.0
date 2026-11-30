using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MediaDock.Api.Operations;
using MediaDock.Api.Sources;
using MediaDock.Application.Metadata;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Api")]
public sealed class SettingsApiTests
{
    [Fact]
    public async Task GeminiDailyUsageGroupsReservationsAtPacificMidnight()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_gemini_usage_test");
        var pacific = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, pacific).DateTime);
        var midnight = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(today.ToDateTime(TimeOnly.MinValue), pacific));
        host.Db.GeminiQuotaReservations.AddRange(
            new GeminiQuotaReservationEntity { ReservedAt = midnight.AddTicks(-10), InputTokens = 1 },
            new GeminiQuotaReservationEntity { ReservedAt = midnight, InputTokens = 1 },
            new GeminiQuotaReservationEntity { ReservedAt = midnight.AddMinutes(1), InputTokens = 1 },
            new GeminiQuotaReservationEntity { ReservedAt = midnight.AddDays(-40), InputTokens = 1 });
        await host.Db.SaveChangesAsync();

        using var response = await host.Client.GetAsync("/api/settings/providers/gemini/usage");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var usage = await response.Content.ReadFromJsonAsync<List<GeminiDailyUsageResponse>>();
        Assert.NotNull(usage);
        Assert.Equal(30, usage.Count);
        Assert.Equal(new GeminiDailyUsageResponse(today, 2), usage[0]);
        Assert.Equal(new GeminiDailyUsageResponse(today.AddDays(-1), 1), usage[1]);
        Assert.Equal(0, usage[2].ReservedRequests);
    }

    [Fact]
    public async Task GeminiRuntimeConfigurationRequiresReadableKeyAndExplicitQuotas()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_gemini_runtime_config_test");
        var reader = new GeminiRuntimeConfigurationReader(host.Db, host.Services.GetRequiredService<IDataProtectionProvider>());
        Assert.Equal("key_not_configured", (await reader.LoadAsync()).Status);
        const string key = "runtime-test-secret";
        using var incomplete = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest { ApiKey = key });
        Assert.Equal(HttpStatusCode.OK, incomplete.StatusCode);
        Assert.Equal("quota_not_configured", (await reader.LoadAsync()).Status);
        using var complete = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest
        {
            RequestsPerMinute = 5, InputTokensPerMinute = 10000, RequestsPerDay = 20
        });
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        var configuration = await reader.LoadAsync();
        Assert.Equal("available", configuration.Status);
        Assert.Equal(key, configuration.ApiKey);
        Assert.DoesNotContain(key, JsonSerializer.Serialize(configuration));
        Assert.DoesNotContain(key, configuration.ToString());
        var settings = await host.Db.Settings.SingleAsync();
        settings.GeminiApiKeyProtected = "invalid-ciphertext";
        await host.Db.SaveChangesAsync();
        Assert.Equal("key_unavailable", (await reader.LoadAsync()).Status);
    }

    [Fact]
    public async Task GeminiSettingsStoreAnEncryptedWriteOnlyKey()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_gemini_settings_test");
        const string key = "test-gemini-secret";
        using var saved = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest
        {
            ApiKey = key,
            RequestsPerMinute = 5,
            InputTokensPerMinute = 10000,
            RequestsPerDay = 20
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.DoesNotContain(key, await saved.Content.ReadAsStringAsync());
        Assert.True((await saved.Content.ReadFromJsonAsync<GeminiSettingsResponse>())!.ApiKeyConfigured);
        host.Db.ChangeTracker.Clear();
        var stored = await host.Db.Settings.AsNoTracking().SingleAsync();
        Assert.NotNull(stored.GeminiApiKeyProtected);
        Assert.DoesNotContain(key, stored.GeminiApiKeyProtected);
        var protector = host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("MediaDock.Gemini.ApiKey.v1");
        Assert.Equal(key, protector.Unprotect(stored.GeminiApiKeyProtected));

        using var read = await host.Client.GetAsync("/api/settings/providers/gemini");
        Assert.DoesNotContain(key, await read.Content.ReadAsStringAsync());
        Assert.Equal(5, (await read.Content.ReadFromJsonAsync<GeminiSettingsResponse>())!.RequestsPerMinute);
        using var invalidKey = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest { ApiKey = "bad\0key" });
        Assert.Equal(HttpStatusCode.BadRequest, invalidKey.StatusCode);
        using var invalid = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest { RequestsPerDay = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var preserve = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest());
        Assert.True((await preserve.Content.ReadFromJsonAsync<GeminiSettingsResponse>())!.ApiKeyConfigured);
        using var clear = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest { ClearApiKey = true });
        Assert.False((await clear.Content.ReadFromJsonAsync<GeminiSettingsResponse>())!.ApiKeyConfigured);
    }

    [Fact]
    public async Task SettingsAndOmdbProviderSettingsCanBeReadAndUpdated()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_settings_api_test");
        var db = host.Db;
        var client = host.Client;

        using var settingsResponse = await client.GetAsync("/api/settings");
        var defaultSettings = await settingsResponse.Content.ReadFromJsonAsync<SettingsResponse>();
        Assert.NotNull(defaultSettings);
        Assert.Empty(defaultSettings.ExcludedGenres);
        Assert.Empty(defaultSettings.ExcludedCountries);
        Assert.Equal(0m, defaultSettings.MinMovieRating);
        Assert.Equal(0m, defaultSettings.MinSeriesRating);
        Assert.Equal(0, defaultSettings.MinImdbVotes);
        Assert.Null(defaultSettings.UpdatedAt);
        var initialSettingsRow = await db.Settings.AsNoTracking().SingleAsync();
        Assert.Null(initialSettingsRow.UpdatedAt);
        var initialRecommendationSettingsRow = await db.GeneralRecommendationSettings.AsNoTracking().SingleAsync();
        Assert.Equal(5, initialRecommendationSettingsRow.MedianPeriodYears);
        Assert.False(initialRecommendationSettingsRow.RequiresVoteRecalculation);

        using var updateSettingsResponse = await client.PutAsJsonAsync("/api/settings", new UpdateSettingsRequest
        {
            ExcludedGenres = ["Horror"],
            ExcludedCountries = ["USA"],
            MinMovieRating = 6.5m,
            MinSeriesRating = 7m,
            MinImdbVotes = 1000
        });
        Assert.Equal(HttpStatusCode.OK, updateSettingsResponse.StatusCode);
        Assert.Equal(6.5m, (await updateSettingsResponse.Content.ReadFromJsonAsync<SettingsResponse>())?.MinMovieRating);

        using var invalidSettingsResponse = await client.PutAsJsonAsync("/api/settings", new UpdateSettingsRequest
        {
            MinMovieRating = 11,
            MinSeriesRating = 0,
            MinImdbVotes = 0
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidSettingsResponse.StatusCode);
        Assert.NotNull(await invalidSettingsResponse.Content.ReadFromJsonAsync<ValidationProblemDetails>());

        using var defaultProviderSettingsResponse = await client.GetAsync("/api/settings/providers/omdb");
        var defaultProviderSettings = await defaultProviderSettingsResponse.Content
            .ReadFromJsonAsync<ProviderSettingsResponse>();
        Assert.NotNull(defaultProviderSettings);
        Assert.False(defaultProviderSettings.OmdbApiKeyConfigured);
        Assert.Equal(0, defaultProviderSettings.OmdbDailyRequestLimit);
        Assert.NotNull(defaultProviderSettings.UpdatedAt);

        var currentUtcDate = DateOnly.FromDateTime(DateTime.UtcNow);
        db.OmdbDailyUsage.AddRange(
            new OmdbDailyUsage
            {
                UtcDate = currentUtcDate,
                TotalRequests = 12,
                TorrentRequests = 3,
                OscarRequests = 3,
                DailyRequestLimitReached = true,
                ProviderQuotaExceeded = true,
                LastErrorCode = "quota_exceeded"
            },
            new OmdbDailyUsage
            {
                UtcDate = currentUtcDate.AddDays(-40),
                TotalRequests = 1
            });
        await db.SaveChangesAsync();

        using var omdbUsageResponse = await client.GetAsync("/api/settings/providers/omdb/usage");
        var omdbUsage = await omdbUsageResponse.Content.ReadFromJsonAsync<List<OmdbDailyUsageResponse>>();
        Assert.NotNull(omdbUsage);
        var currentUsage = Assert.Single(omdbUsage);
        Assert.Equal(currentUtcDate, currentUsage.UtcDate);
        Assert.Equal(12, currentUsage.TotalRequests);
        Assert.Equal(3, currentUsage.TorrentRequests);
        Assert.Equal(9, currentUsage.EnrichmentRequests);
        Assert.Equal(3, currentUsage.OscarRequests);
        Assert.True(currentUsage.DailyRequestLimitReached);
        Assert.False(currentUsage.EnrichmentRequestLimitReached);
        Assert.True(currentUsage.ProviderQuotaExceeded);
        Assert.Equal("quota_exceeded", currentUsage.LastErrorCode);

        using var invalidProviderSettingsResponse = await client.PutAsJsonAsync(
            "/api/settings/providers/omdb",
            new UpdateProviderSettingsRequest
            {
                OmdbApiKey = "test-omdb-key-value"
            });
        Assert.Equal(HttpStatusCode.BadRequest, invalidProviderSettingsResponse.StatusCode);
        Assert.NotNull(await invalidProviderSettingsResponse.Content.ReadFromJsonAsync<ValidationProblemDetails>());

        using var aboveMaximumProviderSettingsResponse = await client.PutAsJsonAsync(
            "/api/settings/providers/omdb",
            new UpdateProviderSettingsRequest
            {
                OmdbApiKey = "test-omdb-key-value",
                OmdbDailyRequestLimit = 1001
            });
        Assert.Equal(HttpStatusCode.BadRequest, aboveMaximumProviderSettingsResponse.StatusCode);

        const string testOmdbApiKey = "test-omdb-key-value";
        using var updateProviderSettingsResponse = await client.PutAsJsonAsync(
            "/api/settings/providers/omdb",
            new UpdateProviderSettingsRequest
            {
                OmdbApiKey = testOmdbApiKey,
                OmdbDailyRequestLimit = 20
            });
        Assert.Equal(HttpStatusCode.OK, updateProviderSettingsResponse.StatusCode);
        var providerSettingsJson = await updateProviderSettingsResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain(testOmdbApiKey, providerSettingsJson);
        var savedProviderSettings = await updateProviderSettingsResponse.Content
            .ReadFromJsonAsync<ProviderSettingsResponse>();
        Assert.NotNull(savedProviderSettings);
        Assert.True(savedProviderSettings.OmdbApiKeyConfigured);
        Assert.Equal(20, savedProviderSettings.OmdbDailyRequestLimit);

        db.ChangeTracker.Clear();
        var providerSettingsInDatabase = await db.Settings.AsNoTracking().SingleAsync();
        Assert.Equal(1, providerSettingsInDatabase.Id);
        Assert.Equal(testOmdbApiKey, providerSettingsInDatabase.OmdbApiKey);

        using var clearProviderSettingsResponse = await client.PutAsJsonAsync(
            "/api/settings/providers/omdb",
            new UpdateProviderSettingsRequest
            {
                ClearOmdbApiKey = true,
                OmdbDailyRequestLimit = 20
            });
        Assert.Equal(HttpStatusCode.OK, clearProviderSettingsResponse.StatusCode);
        Assert.False((await clearProviderSettingsResponse.Content
            .ReadFromJsonAsync<ProviderSettingsResponse>())?.OmdbApiKeyConfigured);
    }

    [Fact]
    public async Task OmdbDiagnosticResetsDailyUsageOnlyAfterSuccessfulProviderResponse()
    {
        var omdbClient = new StubOmdbClient
        {
            Result = new MetadataLookupResult(
                MetadataLookupStatus.ProviderFailure,
                HttpAttempts: 1,
                ErrorCode: "provider_error")
        };
        await using var host = await CatalogApiTestHost.CreateAsync(
            "mediadock_omdb_diagnostic_api_test",
            omdbClientFactory: new StubOmdbClientFactory(omdbClient));

        using var settingsResponse = await host.Client.PutAsJsonAsync(
            "/api/settings/providers/omdb",
            new UpdateProviderSettingsRequest
            {
                OmdbApiKey = "test-omdb-key",
                OmdbDailyRequestLimit = 1
            });
        Assert.Equal(HttpStatusCode.OK, settingsResponse.StatusCode);

        var utcDate = DateOnly.FromDateTime(DateTime.UtcNow);
        host.Db.OmdbDailyUsage.Add(new OmdbDailyUsage
        {
            UtcDate = utcDate,
            TotalRequests = 12,
            TorrentRequests = 3,
            OscarRequests = 3,
            DailyRequestLimitReached = true,
            ProviderQuotaExceeded = true,
            LastErrorCode = "quota_exceeded"
        });
        await host.Db.SaveChangesAsync();

        using var failedResponse = await host.Client.PostAsync("/api/settings/providers/omdb/test", content: null);
        Assert.Equal(HttpStatusCode.OK, failedResponse.StatusCode);
        var failedDiagnostic = await failedResponse.Content.ReadFromJsonAsync<OmdbDiagnosticResponse>();
        Assert.NotNull(failedDiagnostic);
        Assert.False(failedDiagnostic.IsSuccessful);
        Assert.Equal(OmdbRequestPurpose.InteractiveDiagnostic, omdbClient.LastRequestPurpose);

        host.Db.ChangeTracker.Clear();
        var usageAfterFailure = await host.Db.OmdbDailyUsage.SingleAsync(row => row.UtcDate == utcDate);
        Assert.Equal(12, usageAfterFailure.TotalRequests);
        Assert.True(usageAfterFailure.DailyRequestLimitReached);
        Assert.True(usageAfterFailure.ProviderQuotaExceeded);
        Assert.Equal("quota_exceeded", usageAfterFailure.LastErrorCode);

        omdbClient.Result = new MetadataLookupResult(MetadataLookupStatus.ConfirmedNotFound, HttpAttempts: 1);
        using var successfulResponse = await host.Client.PostAsync("/api/settings/providers/omdb/test", content: null);
        Assert.Equal(HttpStatusCode.OK, successfulResponse.StatusCode);
        var successfulDiagnostic = await successfulResponse.Content.ReadFromJsonAsync<OmdbDiagnosticResponse>();
        Assert.NotNull(successfulDiagnostic);
        Assert.True(successfulDiagnostic.IsSuccessful);

        host.Db.ChangeTracker.Clear();
        var resetUsage = await host.Db.OmdbDailyUsage.SingleAsync(row => row.UtcDate == utcDate);
        Assert.Equal(0, resetUsage.TotalRequests);
        Assert.Equal(0, resetUsage.TorrentRequests);
        Assert.Equal(0, resetUsage.OscarRequests);
        Assert.False(resetUsage.DailyRequestLimitReached);
        Assert.False(resetUsage.ProviderQuotaExceeded);
        Assert.Null(resetUsage.LastErrorCode);
    }

    private sealed class StubOmdbClientFactory(StubOmdbClient client) : IOmdbClientFactory
    {
        public IOmdbClient Create(string apiKey, int dailyRequestLimit) => client;
    }

    private sealed class StubOmdbClient : IOmdbClient
    {
        public MetadataLookupResult Result { get; set; } = new(MetadataLookupStatus.ProviderFailure);
        public OmdbRequestPurpose? LastRequestPurpose { get; private set; }

        public Task<MetadataLookupResult> LookupAsync(
            string title,
            int? year,
            string sourceType,
            CancellationToken cancellationToken = default,
            OmdbRequestPurpose requestPurpose = OmdbRequestPurpose.RssIngestion,
            string? imdbId = null)
        {
            LastRequestPurpose = requestPurpose;
            return Task.FromResult(Result);
        }
    }
}