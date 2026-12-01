using System.Text.Json;
using MediaDock.Api.Catalog;
using MediaDock.Api.Middleware;
using MediaDock.Api.Sources;
using MediaDock.Application.Ingestion;
using MediaDock.Application.Metadata;
using MediaDock.Application.Parsing;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MediaDock.Api.BackgroundJobs;

public sealed record RecoveryPilotResponse(string Status, string? Reason, Guid? OperationId, long? JobId,
    string? Query, ImdbCandidateResponse? Candidate, bool CanRetry = false);

internal sealed class RecoveryPilotService(MediaDockDbContext db, TimeProvider clock, IConfiguration configuration,
    IHostEnvironment environment, GeminiRuntimeConfigurationReader geminiSettings, IOmdbClientFactory omdbFactory,
    IMetadataCacheStore cache, IImdbTitleLookup imdbLookup, ILogger<RecoveryPilotService> logger,
    Func<PostgresGeminiQuotaLimiter, TimeProvider, string, string, GeminiQuotaLimits, GeminiRecoveryRecommendationAdapter> createGemini)
{
    private const string FixtureRawTitle = "First Name / Second Name [2001]";
    private bool FixtureEnabled
    {
        get
        {
            if (!environment.IsDevelopment() || !configuration.GetValue<bool>("RecoveryPilot:FixtureEnabled")) return false;
            var connection = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
            return connection.Host is "localhost" or "127.0.0.1" or "::1" &&
                connection.Database?.StartsWith("mediadock_recovery_pilot_", StringComparison.Ordinal) == true;
        }
    }

    private bool LiveEnabled => configuration.GetValue<bool>("RecoveryPilot:LiveEnabled") &&
        !configuration.GetValue<bool>("RecoveryPilot:FixtureEnabled");
    private bool Enabled => FixtureEnabled || LiveEnabled;

    private async Task<(GeminiRuntimeConfiguration Gemini, string Model, string OmdbKey, int OmdbLimit)?> LiveSettingsAsync(CancellationToken token)
    {
        var model = configuration["RecoveryPilot:GeminiModel"];
        if (string.IsNullOrEmpty(model) || model.Length > 80 ||
            !model.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '.')) return null;
        var gemini = await geminiSettings.LoadAsync(token);
        var omdb = await db.Settings.AsNoTracking().Where(item => item.Id == 1)
            .Select(item => new { item.OmdbApiKey, item.OmdbDailyRequestLimit }).SingleOrDefaultAsync(token);
        if (gemini.Status != "available" || gemini.RequestsPerMinute < 2 || gemini.RequestsPerDay < 2 ||
            string.IsNullOrWhiteSpace(omdb?.OmdbApiKey) || omdb.OmdbDailyRequestLimit <= 0) return null;
        return (gemini, model, omdb.OmdbApiKey, omdb.OmdbDailyRequestLimit);
    }

    public async Task<RecoveryPilotResponse> EnqueueAsync(long logId, CancellationToken token)
    {
        if (!Enabled) throw new ApiConflictException("Recovery pilot is unavailable.");
        if (LiveEnabled && await LiveSettingsAsync(token) is null)
            throw new ApiConflictException("Recovery provider settings are incomplete or unavailable.");
        var result = await new PostgresRecoveryOperationStore(db).GetOrCreateAndEnqueueAsync(logId, clock.GetUtcNow(), token);
        if (result is null || result.Value.JobId == 0) throw new ApiConflictException("This entry is not eligible for recovery.");
        return await GetAsync(logId, token);
    }

    public async Task<RecoveryPilotResponse> RetryAsync(long logId, CancellationToken token)
    {
        if (!Enabled || LiveEnabled && await LiveSettingsAsync(token) is null)
            throw new ApiConflictException("Recovery provider settings are unavailable.");
        if (!await new PostgresRecoveryOperationStore(db).RetryUndispatchedAsync(logId, clock.GetUtcNow(), token))
            throw new ApiConflictException("This recovery cannot be safely retried.");
        return await GetAsync(logId, token);
    }

    public async Task<RecoveryPilotResponse> GetAsync(long logId, CancellationToken token)
    {
        var unavailableReason = !Enabled ? "Recovery pilot is disabled." :
            LiveEnabled && await LiveSettingsAsync(token) is null ? "Recovery provider settings are incomplete or unavailable." : null;
        if (unavailableReason is not null)
        {
            var previous = await db.RecoveryOperations.AsNoTracking().Where(item => item.OriginalLogId == logId)
                .OrderByDescending(item => item.CreatedAt).Select(item => new { item.Id, item.BackgroundJobId }).FirstOrDefaultAsync(token);
            return new("unavailable", unavailableReason, previous?.Id, previous?.BackgroundJobId, null, null);
        }
        var candidate = await new PostgresRecoveryCandidateSelector(db).GetAsync(logId, token);
        if (candidate is null)
        {
            var previous = await db.RecoveryOperations.AsNoTracking().Where(item => item.OriginalLogId == logId)
                .OrderByDescending(item => item.CreatedAt).Select(item => new { item.Id, item.BackgroundJobId }).FirstOrDefaultAsync(token);
            return new("unavailable", "This entry is no longer eligible.", previous?.Id, previous?.BackgroundJobId, null, null);
        }
        var fingerprint = PostgresRecoveryOperationStore.Fingerprint(candidate);
        var operation = await db.RecoveryOperations.AsNoTracking().SingleOrDefaultAsync(item => item.EvidenceFingerprint == fingerprint, token);
        if (operation is null) return new("eligible", null, null, null, null, null);
        var job = operation.BackgroundJobId is null ? null : await db.BackgroundJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == operation.BackgroundJobId, token);
        if (job?.Status == "failed") return new("failed", $"The job stopped ({job.ErrorCode ?? "unknown_error"}); it will not be replayed automatically.", operation.Id, job.Id, null, null);
        if (job?.Status is "queued" or "running") return new(job.Status, null, operation.Id, job.Id, null, null);
        var query = await db.RecoveryNovelQueries.AsNoTracking().Where(item => item.GroupId == operation.Id && item.Outcome == "found")
            .OrderBy(item => item.Id).FirstOrDefaultAsync(token);
        MetadataDetails? metadata = null;
        if (query?.ResultMetadataJson is not null)
        {
            try { metadata = JsonSerializer.Deserialize<MetadataDetails>(query.ResultMetadataJson); }
            catch (JsonException) { }
        }
        if (metadata is not null && ImdbIdNormalizer.IsValid(metadata.ImdbId) &&
            ImdbIdNormalizer.Normalize(metadata.ImdbId) == query!.ResultImdbId &&
            metadata.SourceType == RssFeedTypes.MetadataSourceType(candidate.FeedType) && !string.IsNullOrWhiteSpace(metadata.Title))
        {
            return new("proposal", FixtureEnabled ? "Offline fixture result; identity is uncertain and requires review." :
                "Candidate metadata was verified, but identity is uncertain and requires review.", operation.Id,
                operation.BackgroundJobId, query.Title, new(metadata.Title, metadata.Year, metadata.ImdbId, metadata.SourceType));
        }
        var decision = await db.RecoveryAiDecisions.AsNoTracking()
            .Where(item => item.OperationId == operation.Id && item.Stage == "recommend")
            .Select(item => item.DecisionJson).SingleOrDefaultAsync(token);
        string? error = null;
        if (decision is not null)
        {
            try
            {
                using var document = JsonDocument.Parse(decision);
                if (document.RootElement.TryGetProperty("Error", out var value) && value.ValueKind == JsonValueKind.String)
                    error = value.GetString();
            }
            catch (JsonException) { }
        }
        string? omdbError = null;
        if (error is null && await db.RecoveryNovelQueries.AsNoTracking().AnyAsync(item => item.GroupId == operation.Id && item.Outcome == "failed", token))
        {
            var detail = await db.BackgroundJobEvents.AsNoTracking().Where(item => item.JobId == operation.BackgroundJobId && item.Message == "Metadata result")
                .OrderByDescending(item => item.Id).Select(item => item.DataJson).FirstOrDefaultAsync(token);
            try
            {
                using var data = JsonDocument.Parse(detail ?? "{}");
                if (data.RootElement.TryGetProperty("detail", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    using var result = JsonDocument.Parse(text.GetString()!);
                    if (result.RootElement.TryGetProperty("ErrorCode", out var code) && code.ValueKind == JsonValueKind.String)
                        omdbError = code.GetString();
                }
            }
            catch (JsonException) { }
        }
        return new("needs_review", error is not null ? $"Gemini recovery error: {error}." : omdbError is not null ?
            $"OMDb recovery error: {omdbError}." : "No verified candidate was found, or a provider outcome requires review.", operation.Id, operation.BackgroundJobId, null, null,
            job?.Status == "succeeded" && operation.State == "needs_review" && operation.LeaseId is null &&
            PostgresRecoveryOperationStore.IsRetryableUndispatchedDecision(decision) &&
            !await db.RecoveryNovelQueries.AsNoTracking().AnyAsync(item => item.GroupId == operation.Id && item.Outcome != "not_found", token));
    }

    public async Task<MetadataDetails> GetConfirmedMetadataAsync(long logId, Guid operationId, string imdbId, CancellationToken token)
    {
        var response = await GetAsync(logId, token);
        if (response.Status != "proposal" || response.OperationId != operationId ||
            ImdbIdNormalizer.Normalize(response.Candidate?.ImdbId) != ImdbIdNormalizer.Normalize(imdbId))
            throw new ApiConflictException("This recovery proposal is unavailable or stale.");
        var json = await db.RecoveryNovelQueries.AsNoTracking().Where(item => item.GroupId == operationId &&
            item.Outcome == "found" && item.ResultImdbId == ImdbIdNormalizer.Normalize(imdbId))
            .Select(item => item.ResultMetadataJson).FirstAsync(token);
        return JsonSerializer.Deserialize<MetadataDetails>(json!) ?? throw new ApiConflictException("The candidate is unavailable.");
    }

    public async Task<string> RunJobAsync(long jobId, CancellationToken token)
    {
        if (!Enabled) throw new InvalidOperationException("Recovery pilot is unavailable.");
        var operation = await db.RecoveryOperations.AsNoTracking().SingleAsync(item => item.BackgroundJobId == jobId, token);
        if (LiveEnabled) return await RunLiveAsync(operation.Id, token);
        var rawTitle = await db.ParseLogs.AsNoTracking().Where(item => item.Id == operation.OriginalLogId)
            .Select(item => item.RawTitle).SingleOrDefaultAsync(token);
        var fixtureMatches = rawTitle == FixtureRawTitle;
        var executor = new PostgresRecoveryDeterministicExecutor(db, clock, (query, sourceType, _) =>
        {
            var found = fixtureMatches && query.Title == "Hidden Garden" && query.Year == 2001 && sourceType == "movie";
            var metadata = found ? new MetadataDetails("Hidden Garden", 2001, "tt1234567", "movie", "movie", "standard",
                null, null, null, null, [], [], null, null, null, null, null, null) : null;
            return Task.FromResult(new MetadataResolution(found ? MetadataLookupStatus.Found : MetadataLookupStatus.ConfirmedNotFound, metadata, false, 0));
        });
        var recommendation = new PostgresRecoveryOfflineRecommendationExecutor(db, clock, (_, _) => Task.FromResult(fixtureMatches
            ? "{\"items\":[{\"id\":\"group\",\"queries\":[{\"title\":\"Hidden Garden\",\"year\":2001}],\"reason\":\"alias\"}]}"
            : "{\"items\":[{\"id\":\"group\",\"queries\":[],\"reason\":\"insufficient\"}]}"));
        for (var index = 0; index < 8; index++)
        {
            var result = await executor.RunOneAsync(operation.Id, token);
            if (result == RecoveryExecutionResult.AwaitingSelection)
                result = await recommendation.RunOneAsync(operation.Id, token);
            if (result != RecoveryExecutionResult.Progressed) return result.ToString();
        }
        return "limit_reached";
    }

    private async Task<string> RunLiveAsync(Guid operationId, CancellationToken token)
    {
        logger.LogInformation("AI fix {OperationId}: starting live recovery", operationId);
        var settings = await LiveSettingsAsync(token) ?? throw new InvalidOperationException("Recovery provider settings are unavailable.");
        var jobId = await db.RecoveryOperations.AsNoTracking().Where(item => item.Id == operationId)
            .Select(item => item.BackgroundJobId).SingleAsync(token) ?? throw new InvalidOperationException("Recovery job is unavailable.");
        async Task RecordAsync(string message, string value, CancellationToken cancellationToken)
        {
            value = value.Replace("\0", "[NUL]", StringComparison.Ordinal);
            foreach (var key in new[] { settings.Gemini.ApiKey!, settings.OmdbKey })
                value = value.Replace(key, "[redacted]", StringComparison.Ordinal)
                    .Replace(Uri.EscapeDataString(key), "[redacted]", StringComparison.Ordinal)
                    .Replace(JsonSerializer.Serialize(key)[1..^1], "[redacted]", StringComparison.Ordinal);
            db.BackgroundJobEvents.Add(new BackgroundJobEvent { JobId = jobId, OccurredAt = clock.GetUtcNow(), Level = "information",
                EventCode = "recovery_diagnostic", Message = message, DataJson = JsonSerializer.Serialize(new { detail = value }) });
            await db.SaveChangesAsync(cancellationToken);
        }
        var limits = new GeminiQuotaLimits(settings.Gemini.RequestsPerMinute!.Value,
            settings.Gemini.InputTokensPerMinute!.Value, settings.Gemini.RequestsPerDay!.Value, 20);
        using var adapter = createGemini(new PostgresGeminiQuotaLimiter(db), clock,
            settings.Model, settings.Gemini.ApiKey!, limits);
        adapter.Diagnostics = RecordAsync;
        var executor = PostgresRecoveryDeterministicExecutor.CreateWithOmdb(db, clock, omdbFactory, cache, imdbLookup,
            settings.OmdbKey, settings.OmdbLimit, operationId, logger, RecordAsync);
        var recommendation = new PostgresRecoveryOfflineRecommendationExecutor(db, clock,
            (_, _) => throw new InvalidOperationException("Candidate context is required."), settings.Model,
            async (candidate, input, cancellationToken) =>
            {
                var aliases = RutrackerTitleParser.ExtractRecoveryCandidates(candidate.RawTitle, candidate.FeedType)
                    .Select(item => item.Title).Take(8).ToArray();
                var context = RecoveryQueryPlanner.SanitizeReleaseContext(candidate.RawTitle);
                var group = new GeminiRecoveryGroup(input.Id, aliases, candidate.FeedType, candidate.ParsedYear,
                    candidate.FailureReason, input.TriedQueries, input.PreviousNovelQueryCount, context);
                var response = await adapter.RecommendAsync([group], cancellationToken, operationId);
                logger.LogInformation("AI fix {OperationId}: Gemini recommendation status {Status}", operationId, response.Status);
                await RecordAsync("Gemini recommendation status", JsonSerializer.Serialize(response), cancellationToken);
                if (response.Status != "ok") return JsonSerializer.Serialize(new { recoveryError = response.Status });
                if (response.Validation?.Items.GetValueOrDefault(input.Id) is not { Error: null } result)
                    return JsonSerializer.Serialize(new { recoveryError = "invalid_response" });
                return JsonSerializer.Serialize(new { items = new[] { new { id = input.Id,
                    queries = result.Queries.Select(query => new { title = query.Title, year = query.Year }), reason = result.Reason } } });
            }, "v2");
        for (var index = 0; index < 8; index++)
        {
            var result = await executor.RunOneAsync(operationId, token);
            if (result == RecoveryExecutionResult.AwaitingSelection)
                result = await recommendation.RunOneAsync(operationId, token);
            logger.LogInformation("AI fix {OperationId}: step {Step} result {Result}", operationId, index + 1, result);
            await RecordAsync($"Recovery step {index + 1}", result.ToString(), token);
            if (result != RecoveryExecutionResult.Progressed) return result.ToString();
        }
        return "limit_reached";
    }
}