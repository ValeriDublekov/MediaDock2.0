using MediaDock.Application.Ingestion;
using MediaDock.Application.Metadata;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace MediaDock.Infrastructure.Ingestion;

public enum RecoveryExecutionResult
{
    Busy,
    Progressed,
    AwaitingSelection,
    NeedsReview,
    Superseded,
    LeaseLost
}

public sealed class PostgresRecoveryDeterministicExecutor(
    MediaDockDbContext dbContext,
    TimeProvider timeProvider,
    Func<RecoveryTitleQuery, string, CancellationToken, Task<MetadataResolution>> lookup)
{
    private Guid? budgetOperationId;

    public static PostgresRecoveryDeterministicExecutor CreateWithOmdb(
        MediaDockDbContext dbContext, TimeProvider timeProvider, IOmdbClientFactory factory,
        IMetadataCacheStore cache, IImdbTitleLookup imdbLookup, string apiKey, int dailyRequestLimit, Guid operationId,
        ILogger? logger = null, Func<string, string, CancellationToken, Task>? diagnostics = null)
    {
        var client = factory.CreateRecovery(apiKey, dailyRequestLimit, operationId);
        if (client is OmdbClient omdbClient) omdbClient.RecoveryDiagnostics = diagnostics;
        var resolver = new MetadataResolver(client, cache, imdbLookup);
        return new PostgresRecoveryDeterministicExecutor(dbContext, timeProvider,
            async (query, sourceType, cancellationToken) =>
            {
                logger?.LogInformation("AI fix {OperationId}: metadata lookup title {Title}, year {Year}, type {Type}", operationId, query.Title.Replace(apiKey, "[redacted]", StringComparison.Ordinal), query.Year, sourceType);
                if (diagnostics is not null) await diagnostics("Metadata lookup", JsonSerializer.Serialize(new { query.Title, query.Year, sourceType }), cancellationToken);
                var result = await resolver.ResolveAsync(query.Title, query.Year, sourceType,
                    timeProvider.GetUtcNow(), cancellationToken, OmdbRequestPurpose.RssMatchRecovery, allowImdbTitleLookup: true);
                logger?.LogInformation("AI fix {OperationId}: metadata lookup status {Status}, error {Error}, cache hit {CacheHit}, IMDb catalog hit {CatalogHit}, OMDb HTTP attempts {Attempts}, result {Metadata}",
                    operationId, result.Status, result.ErrorCode, result.CacheHit, result.IsImdbTitleCatalogHit, result.HttpAttempts, JsonSerializer.Serialize(result.Metadata).Replace(apiKey, "[redacted]", StringComparison.Ordinal));
                if (diagnostics is not null) await diagnostics("Metadata result", JsonSerializer.Serialize(new { result.Status, result.ErrorCode, result.CacheHit, result.IsImdbTitleCatalogHit, result.HttpAttempts, result.Metadata }), cancellationToken);
                return result;
            }) { budgetOperationId = operationId };
    }

    public async Task<RecoveryExecutionResult> RunOneAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        if (budgetOperationId is not null && budgetOperationId != operationId)
        {
            throw new ArgumentException("The operation does not match the recovery budget.", nameof(operationId));
        }

        var store = new PostgresRecoveryOperationStore(dbContext);
        var ledger = new PostgresRecoveryNovelQueryLedger(dbContext);
        var lease = await store.TryClaimAsync(operationId, timeProvider.GetUtcNow(), TimeSpan.FromMinutes(2), cancellationToken);
        if (lease is null)
        {
            return RecoveryExecutionResult.Busy;
        }

        var candidate = await store.GetCurrentCandidateAsync(lease, timeProvider.GetUtcNow(), cancellationToken);
        if (candidate is null)
        {
            return await FinishAsync(store, lease, "superseded", RecoveryExecutionResult.Superseded, cancellationToken);
        }

        var entries = await dbContext.RecoveryNovelQueries.AsNoTracking()
            .Where(item => item.GroupId == operationId).OrderBy(item => item.Id).ToListAsync(cancellationToken);
        if (entries.Any(item => item.Outcome != "not_found"))
        {
            return await FinishAsync(store, lease, "needs_review", RecoveryExecutionResult.NeedsReview, cancellationToken);
        }

        var tried = candidate.LookupTitles.Select(title => new RecoveryTitleQuery(title, candidate.ParsedYear))
            .Concat(entries.Select(item => new RecoveryTitleQuery(item.Title, item.Year))).ToArray();
        var query = RecoveryQueryPlanner.PlanExplicitAliases(candidate.RawTitle, candidate.FeedType,
            candidate.ParsedYear, tried, entries.Count).FirstOrDefault();
        if (query is null && entries.Count < RecoveryQueryPlanner.MaximumNovelQueries)
        {
            var decision = await dbContext.RecoveryAiDecisions.AsNoTracking()
                .Where(item => item.OperationId == operationId && item.Stage == "recommend" && item.CompletedAt != null)
                .Select(item => item.DecisionJson).SingleOrDefaultAsync(cancellationToken);
            var recommendation = decision is null ? null : JsonSerializer.Deserialize<RecoveryRecommendationResult>(decision);
            var seen = tried.Select(RecoveryQueryPlanner.QueryKey).ToHashSet();
            query = recommendation?.Error is null ? recommendation?.Queries.FirstOrDefault(item =>
                !seen.Contains(RecoveryQueryPlanner.QueryKey(item))) : null;
        }
        if (query is null)
        {
            return await FinishAsync(store, lease, "awaiting_selection", RecoveryExecutionResult.AwaitingSelection, cancellationToken);
        }

        if (!RecoveryQueryPlanner.IsSafeProviderTitle(query.Title))
        {
            return await FinishAsync(store, lease, "needs_review", RecoveryExecutionResult.NeedsReview, cancellationToken);
        }

        var reservation = await ledger.TryReserveForLeaseAsync(lease, query, timeProvider.GetUtcNow(), cancellationToken);
        if (reservation != RecoveryNovelQueryReservation.Reserved)
        {
            return reservation == RecoveryNovelQueryReservation.LeaseLost ? RecoveryExecutionResult.LeaseLost :
                await FinishAsync(store, lease, "needs_review", RecoveryExecutionResult.NeedsReview, cancellationToken);
        }

        var sourceType = RssFeedTypes.MetadataSourceType(candidate.FeedType);
        var result = await lookup(query, sourceType, cancellationToken);
        var validCandidate = ImdbIdNormalizer.IsValid(result.Metadata?.ImdbId) &&
            !string.IsNullOrWhiteSpace(result.Metadata?.Title) && result.Metadata.SourceType == sourceType;
        var metadataJson = validCandidate ? JsonSerializer.Serialize(result.Metadata) : null;
        validCandidate = validCandidate && metadataJson!.Length <= 32768;
        var outcome = result.Status == MetadataLookupStatus.ConfirmedNotFound ? "not_found" :
            result.Status == MetadataLookupStatus.Found && validCandidate ? "found" : "failed";
        var imdbId = outcome == "found" ? ImdbIdNormalizer.Normalize(result.Metadata!.ImdbId) : null;
        if (!await ledger.TryCompleteAsync(lease, query, outcome, imdbId, result.HttpAttempts, timeProvider.GetUtcNow(),
            cancellationToken, outcome == "found" ? metadataJson : null))
        {
            return RecoveryExecutionResult.LeaseLost;
        }

        return outcome == "not_found"
            ? await FinishAsync(store, lease, "planned", RecoveryExecutionResult.Progressed, cancellationToken)
            : await FinishAsync(store, lease, "needs_review", RecoveryExecutionResult.NeedsReview, cancellationToken);
    }

    private async Task<RecoveryExecutionResult> FinishAsync(PostgresRecoveryOperationStore store,
        RecoveryOperationLease lease, string state, RecoveryExecutionResult result, CancellationToken cancellationToken) =>
        await store.TryCheckpointAsync(lease, state, timeProvider.GetUtcNow(), cancellationToken: cancellationToken)
            ? result : RecoveryExecutionResult.LeaseLost;
}