using System.Text.Json;
using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Ingestion;

public enum RecoveryAiReservation
{
    Reserved,
    Unknown,
    Completed,
    LeaseLost
}

public sealed class PostgresRecoveryAiDecisionStore(MediaDockDbContext dbContext)
{
    public async Task<RecoveryAiReservation> TryReserveAsync(RecoveryOperationLease lease, string stage,
        string model, string contractVersion, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (stage is not ("recommend" or "select" or "final_select") || !IsToken(model) || !IsToken(contractVersion))
        {
            throw new ArgumentException("Invalid AI recovery stage or contract.");
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockAndCheckLeaseAsync(lease, now, cancellationToken))
        {
            return RecoveryAiReservation.LeaseLost;
        }

        var existing = await dbContext.RecoveryAiDecisions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OperationId == lease.OperationId && item.Stage == stage, cancellationToken);
        if (existing is not null)
        {
            return existing.CompletedAt is null ? RecoveryAiReservation.Unknown : RecoveryAiReservation.Completed;
        }

        dbContext.RecoveryAiDecisions.Add(new RecoveryAiDecision
        {
            OperationId = lease.OperationId, Stage = stage, Model = model, ContractVersion = contractVersion,
            ReservationLeaseId = lease.LeaseId, ReservationVersion = lease.Version,
            ReservedAt = now.ToUniversalTime()
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return RecoveryAiReservation.Reserved;
    }

    public Task<bool> CompleteRecommendationAsync(RecoveryOperationLease lease, string json,
        RecoveryRecommendationInput input, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var validation = RecoveryRecommendations.Validate(json, [input]);
        var result = validation.EnvelopeValid ? validation.Items[input.Id] : null;
        if (result?.Error is not null || result?.Queries.Any(query => !IsSafeTitle(query.Title)) == true)
        {
            result = null;
        }

        return CompleteAsync(lease, "recommend", result is null ? new { Error = "invalid_response" } : result,
            result is { Queries.Count: > 0 } ? "planned" : "needs_review", now, cancellationToken);
    }

    public Task<bool> CompleteRecommendationErrorAsync(RecoveryOperationLease lease, string error,
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (!IsToken(error)) throw new ArgumentException("Invalid recovery error.", nameof(error));
        return CompleteAsync(lease, "recommend", new { Error = error }, "needs_review", now, cancellationToken);
    }

    public Task<bool> CompleteSelectionAsync(RecoveryOperationLease lease, string stage, string json,
        RecoverySelectionInput input, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (stage is not ("select" or "final_select"))
        {
            throw new ArgumentException("Invalid selection stage.", nameof(stage));
        }

        var validation = RecoveryRecommendations.ValidateSelections(json, [input]);
        var result = validation.EnvelopeValid ? validation.Items[input.Id] : null;
        if (result?.Error is not null || result?.Query is { } query && !IsSafeTitle(query.Title) ||
            result?.CandidateId is { } candidateId && !IsToken(candidateId))
        {
            result = null;
        }

        return CompleteAsync(lease, stage, result is null ? new { Error = "invalid_response" } : result,
            result?.Query is not null ? "planned" : "needs_review", now, cancellationToken);
    }

    private async Task<bool> CompleteAsync(RecoveryOperationLease lease, string stage, object decision, string state,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var json = JsonSerializer.Serialize(decision);
        if (json.Length > 8192)
        {
            throw new ArgumentException("Recovery decision exceeds its storage limit.");
        }

        now = now.ToUniversalTime();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockAndCheckLeaseAsync(lease, now, cancellationToken))
        {
            return false;
        }

        var affected = await dbContext.RecoveryAiDecisions
            .Where(item => item.OperationId == lease.OperationId && item.Stage == stage && item.CompletedAt == null &&
                item.ReservationLeaseId == lease.LeaseId && item.ReservationVersion == lease.Version)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.DecisionJson, json)
                .SetProperty(item => item.CompletedAt, now), cancellationToken);
        if (affected != 1)
        {
            return false;
        }

        await dbContext.RecoveryOperations.Where(item => item.Id == lease.OperationId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.State, state)
                .SetProperty(item => item.NextAttemptAt, (DateTimeOffset?)null)
                .SetProperty(item => item.LeaseId, (Guid?)null)
                .SetProperty(item => item.LeaseUntil, (DateTimeOffset?)null)
                .SetProperty(item => item.Version, item => item.Version + 1)
                .SetProperty(item => item.UpdatedAt, now), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task<bool> LockAndCheckLeaseAsync(RecoveryOperationLease lease, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM recovery_operations WHERE id = {lease.OperationId} FOR UPDATE", cancellationToken);
        return await dbContext.RecoveryOperations.AsNoTracking().AnyAsync(item => item.Id == lease.OperationId &&
            item.LeaseId == lease.LeaseId && item.Version == lease.Version && item.State == lease.State &&
            item.LeaseUntil > now.ToUniversalTime(), cancellationToken);
    }

    private static bool IsToken(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 80 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    private static bool IsSafeTitle(string value) => !value.Any(char.IsControl) &&
        !value.Contains('@') && !value.Contains("://", StringComparison.OrdinalIgnoreCase) &&
        !value.Contains("www.", StringComparison.OrdinalIgnoreCase) &&
        !value.Contains("passkey", StringComparison.OrdinalIgnoreCase) &&
        !value.Contains("tracker", StringComparison.OrdinalIgnoreCase);
}