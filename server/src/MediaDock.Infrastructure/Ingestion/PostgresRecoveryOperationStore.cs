using System.Security.Cryptography;
using System.Text.Json;
using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Ingestion;

public sealed record RecoveryOperationLease(Guid OperationId, Guid LeaseId, long Version, string State);

public sealed class PostgresRecoveryOperationStore(MediaDockDbContext dbContext)
{
    public async Task<RecoveryCandidate?> GetCurrentCandidateAsync(
        RecoveryOperationLease lease, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var operation = await dbContext.RecoveryOperations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == lease.OperationId && item.LeaseId == lease.LeaseId &&
                item.Version == lease.Version && item.State == lease.State && item.LeaseUntil > now.ToUniversalTime(), cancellationToken);
        if (operation is null)
        {
            return null;
        }

        var latestId = await dbContext.ParseLogs.AsNoTracking()
            .Where(item => item.SourceId == operation.SourceId && item.SourceItemKey == operation.SourceItemKey)
            .OrderByDescending(item => item.ProcessedAt).ThenByDescending(item => item.Id)
            .Select(item => (long?)item.Id).FirstOrDefaultAsync(cancellationToken);
        var candidate = latestId is null ? null : await new PostgresRecoveryCandidateSelector(dbContext).GetAsync(latestId.Value, cancellationToken);
        return candidate is not null && Fingerprint(candidate) == operation.EvidenceFingerprint ? candidate : null;
    }

    public async Task<Guid?> GetOrCreateAsync(long logId, DateTimeOffset now, CancellationToken cancellationToken = default)
        => (await GetOrCreateCoreAsync(logId, now, false, cancellationToken))?.OperationId;

    public Task<(Guid OperationId, long JobId)?> GetOrCreateAndEnqueueAsync(
        long logId, DateTimeOffset now, CancellationToken cancellationToken = default)
        => GetOrCreateCoreAsync(logId, now, true, cancellationToken);

    public async Task<bool> RetryUndispatchedAsync(long logId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(5572449038609572179);", cancellationToken);
        var candidate = await new PostgresRecoveryCandidateSelector(dbContext).GetAsync(logId, cancellationToken);
        if (candidate is null) return false;
        var fingerprint = Fingerprint(candidate);
        var operation = await dbContext.RecoveryOperations.SingleOrDefaultAsync(item => item.EvidenceFingerprint == fingerprint, cancellationToken);
        if (operation?.BackgroundJobId is null) return false;
        var job = await dbContext.BackgroundJobs.SingleAsync(item => item.Id == operation.BackgroundJobId, cancellationToken);
        if (job.Status is "queued" or "running") return true;
        if (job.Status != "succeeded" || operation.State != "needs_review" || operation.LeaseId is not null ||
            await dbContext.RecoveryNovelQueries.AnyAsync(item => item.GroupId == operation.Id && item.Outcome != "not_found", cancellationToken)) return false;
        var decision = await dbContext.RecoveryAiDecisions.SingleOrDefaultAsync(item => item.OperationId == operation.Id && item.Stage == "recommend", cancellationToken);
        if (decision?.CompletedAt is null || !IsRetryableUndispatchedDecision(decision.DecisionJson)) return false;
        dbContext.RecoveryAiDecisions.Remove(decision);
        operation.State = "awaiting_selection";
        operation.Version++;
        operation.UpdatedAt = now.ToUniversalTime();
        job.Status = "queued";
        job.EnqueuedAt = now.ToUniversalTime();
        job.StartedAt = null;
        job.FinishedAt = null;
        job.CurrentStage = "queued";
        job.ErrorCode = null;
        job.ResultSummary = null;
        job.Events.Add(new BackgroundJobEvent { OccurredAt = now.ToUniversalTime(), Level = "information",
            EventCode = "recovery_retry", Message = "Retry requested after a locally denied Gemini request." });
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public static bool IsRetryableUndispatchedDecision(string? json)
    {
        if (json is null) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("Error", out var error) && error.ValueKind == JsonValueKind.String &&
                error.GetString() is "input_exceeds_capacity" or "minute_quota" or "daily_quota" or "quota_not_configured";
        }
        catch (JsonException) { return false; }
    }

    private async Task<(Guid OperationId, long JobId)?> GetOrCreateCoreAsync(
        long logId, DateTimeOffset now, bool enqueue, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(5572449038609572179);", cancellationToken);
        var candidate = await new PostgresRecoveryCandidateSelector(dbContext).GetAsync(logId, cancellationToken);
        if (candidate is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        var fingerprint = Fingerprint(candidate);
        var operation = await dbContext.RecoveryOperations
            .Where(item => item.EvidenceFingerprint == fingerprint)
            .SingleOrDefaultAsync(cancellationToken);
        if (operation is null)
        {
            operation = new RecoveryOperation
            {
                Id = Guid.NewGuid(), EvidenceFingerprint = fingerprint, SourceId = candidate.SourceId,
                SourceItemKey = candidate.SourceItemKey, OriginalLogId = candidate.LogId,
                CreatedAt = now.ToUniversalTime(), UpdatedAt = now.ToUniversalTime()
            };
            dbContext.RecoveryOperations.Add(operation);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        if (enqueue && operation.BackgroundJobId is null && operation.State == "pending")
        {
            var job = new BackgroundJob
            {
                JobType = "rss_match_recovery", Trigger = "manual", Status = "queued",
                EnqueuedAt = now.ToUniversalTime(), CurrentStage = "queued"
            };
            dbContext.BackgroundJobs.Add(job);
            await dbContext.SaveChangesAsync(cancellationToken);
            operation.BackgroundJobId = job.Id;
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return (operation.Id, operation.BackgroundJobId ?? 0);
    }

    public async Task<RecoveryOperationLease?> TryClaimAsync(
        Guid operationId, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken = default)
        => await TryClaimCoreAsync(operationId, now, duration, null, cancellationToken);

    public async Task<RecoveryOperationLease?> TryClaimAwaitingSelectionAsync(
        Guid operationId, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken = default)
        => await TryClaimCoreAsync(operationId, now, duration, "awaiting_selection", cancellationToken);

    private async Task<RecoveryOperationLease?> TryClaimCoreAsync(
        Guid operationId, DateTimeOffset now, TimeSpan duration, string? expectedState, CancellationToken cancellationToken)
    {
        if (operationId == Guid.Empty || duration <= TimeSpan.Zero || duration > TimeSpan.FromMinutes(30))
        {
            throw new ArgumentException("Invalid recovery operation or lease duration.");
        }

        now = now.ToUniversalTime();
        var leaseId = Guid.NewGuid();
        var affected = await dbContext.RecoveryOperations
            .Where(item => item.Id == operationId &&
                (expectedState == null || item.State == expectedState) &&
                (item.State == "pending" || item.State == "planned" || item.State == "searching" ||
                 item.State == "awaiting_selection" || item.State == "deferred") &&
                (item.LeaseUntil == null || item.LeaseUntil <= now) &&
                (item.NextAttemptAt == null || item.NextAttemptAt <= now))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.LeaseId, leaseId)
                .SetProperty(item => item.LeaseUntil, now.Add(duration))
                .SetProperty(item => item.Version, item => item.Version + 1)
                .SetProperty(item => item.UpdatedAt, now), cancellationToken);
        if (affected != 1)
        {
            return null;
        }

        return await dbContext.RecoveryOperations.AsNoTracking()
            .Where(item => item.Id == operationId && item.LeaseId == leaseId)
            .Select(item => new RecoveryOperationLease(item.Id, leaseId, item.Version, item.State))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> TryCheckpointAsync(
        RecoveryOperationLease lease, string state, DateTimeOffset now, DateTimeOffset? nextAttemptAt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (state is not ("planned" or "searching" or "awaiting_selection" or "deferred" or "needs_review" or "exhausted" or "superseded") ||
            (state == "deferred") != nextAttemptAt.HasValue)
        {
            throw new ArgumentException("Invalid recovery checkpoint.");
        }

        now = now.ToUniversalTime();
        nextAttemptAt = nextAttemptAt?.ToUniversalTime();
        var affected = await dbContext.RecoveryOperations
            .Where(item => item.Id == lease.OperationId && item.LeaseId == lease.LeaseId &&
                item.Version == lease.Version && item.State == lease.State && item.LeaseUntil > now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.State, state)
                .SetProperty(item => item.NextAttemptAt, nextAttemptAt)
                .SetProperty(item => item.LeaseId, (Guid?)null)
                .SetProperty(item => item.LeaseUntil, (DateTimeOffset?)null)
                .SetProperty(item => item.Version, item => item.Version + 1)
                .SetProperty(item => item.UpdatedAt, now), cancellationToken);
        return affected == 1;
    }

    public static string Fingerprint(RecoveryCandidate candidate) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1, candidate.SourceId, candidate.SourceItemKey, candidate.TorrentUrl,
            candidate.RawTitle, candidate.FeedType, candidate.FailureReason, candidate.ParsedYear, candidate.LookupTitles
        })));
}