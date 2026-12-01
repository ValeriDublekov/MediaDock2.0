using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace MediaDock.Infrastructure.Ingestion;

public sealed class PostgresRecoveryOfflineRecommendationExecutor(
    MediaDockDbContext dbContext, TimeProvider timeProvider,
    Func<RecoveryRecommendationInput, CancellationToken, Task<string>> recommend,
    string model = "offline-fixture",
    Func<RecoveryCandidate, RecoveryRecommendationInput, CancellationToken, Task<string>>? recommendWithCandidate = null,
    string contractVersion = "v1")
{
    public async Task<RecoveryExecutionResult> RunOneAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        var operations = new PostgresRecoveryOperationStore(dbContext);
        var decisions = new PostgresRecoveryAiDecisionStore(dbContext);
        var lease = await operations.TryClaimAwaitingSelectionAsync(operationId, timeProvider.GetUtcNow(),
            TimeSpan.FromMinutes(2), cancellationToken);
        if (lease is null) return RecoveryExecutionResult.Busy;

        var candidate = await operations.GetCurrentCandidateAsync(lease, timeProvider.GetUtcNow(), cancellationToken);
        if (candidate is null)
        {
            return await FinishAsync(operations, lease, "superseded", RecoveryExecutionResult.Superseded, cancellationToken);
        }

        var entries = await dbContext.RecoveryNovelQueries.AsNoTracking()
            .Where(item => item.GroupId == operationId).OrderBy(item => item.Id).ToListAsync(cancellationToken);
        if (entries.Any(item => item.Outcome != "not_found") || entries.Count >= RecoveryQueryPlanner.MaximumNovelQueries)
        {
            return await FinishAsync(operations, lease, "needs_review", RecoveryExecutionResult.NeedsReview, cancellationToken);
        }

        var reservation = await decisions.TryReserveAsync(lease, "recommend", model, contractVersion,
            timeProvider.GetUtcNow(), cancellationToken);
        if (reservation == RecoveryAiReservation.LeaseLost) return RecoveryExecutionResult.LeaseLost;
        if (reservation != RecoveryAiReservation.Reserved)
        {
            return await FinishAsync(operations, lease, "needs_review", RecoveryExecutionResult.NeedsReview, cancellationToken);
        }

        var tried = candidate.LookupTitles.Select(title => new RecoveryTitleQuery(title, candidate.ParsedYear))
            .Concat(entries.Select(item => new RecoveryTitleQuery(item.Title, item.Year))).ToArray();
        var input = new RecoveryRecommendationInput("group", tried, entries.Count);
        var response = recommendWithCandidate is null
            ? await recommend(input, cancellationToken)
            : await recommendWithCandidate(candidate, input, cancellationToken);
        if (await operations.GetCurrentCandidateAsync(lease, timeProvider.GetUtcNow(), cancellationToken) is null)
        {
            return await FinishAsync(operations, lease, "superseded", RecoveryExecutionResult.Superseded, cancellationToken);
        }

        string? providerError = null;
        if (recommendWithCandidate is not null)
        {
            try
            {
                using var document = JsonDocument.Parse(response);
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("recoveryError", out var error) && error.ValueKind == JsonValueKind.String)
                    providerError = error.GetString();
            }
            catch (JsonException) { }
        }
        var completed = providerError is null
            ? await decisions.CompleteRecommendationAsync(lease, response, input, timeProvider.GetUtcNow(), cancellationToken)
            : await decisions.CompleteRecommendationErrorAsync(lease, providerError, timeProvider.GetUtcNow(), cancellationToken);
        if (!completed)
        {
            return RecoveryExecutionResult.LeaseLost;
        }

        var state = await dbContext.RecoveryOperations.AsNoTracking().Where(item => item.Id == operationId)
            .Select(item => item.State).SingleAsync(cancellationToken);
        return state == "planned" ? RecoveryExecutionResult.Progressed : RecoveryExecutionResult.NeedsReview;
    }

    private async Task<RecoveryExecutionResult> FinishAsync(PostgresRecoveryOperationStore store,
        RecoveryOperationLease lease, string state, RecoveryExecutionResult result, CancellationToken cancellationToken) =>
        await store.TryCheckpointAsync(lease, state, timeProvider.GetUtcNow(), cancellationToken: cancellationToken)
            ? result : RecoveryExecutionResult.LeaseLost;
}