using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Ingestion;

public sealed record GeminiQuotaReservationResult(GeminiQuotaDecision Decision, long? ReservationId);

public sealed class PostgresGeminiQuotaLimiter(MediaDockDbContext dbContext)
{
    public async Task RecordProviderThrottleAsync(
        long reservationId,
        DateTimeOffset blockedUntil,
        CancellationToken cancellationToken = default)
    {
        if (reservationId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(reservationId));
        }

        blockedUntil = blockedUntil.ToUniversalTime();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(5572449038609572177);", cancellationToken);
        var affected = await dbContext.GeminiQuotaReservations
            .Where(item => item.Id == reservationId && (item.ProviderBlockedUntil == null || item.ProviderBlockedUntil < blockedUntil))
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ProviderBlockedUntil, blockedUntil), cancellationToken);
        if (affected == 0 && !await dbContext.GeminiQuotaReservations.AnyAsync(item => item.Id == reservationId, cancellationToken))
        {
            throw new InvalidOperationException("The Gemini quota reservation no longer exists.");
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<bool> ReconcileInputTokensAsync(
        long reservationId,
        int actualInputTokens,
        CancellationToken cancellationToken = default)
    {
        if (reservationId <= 0 || actualInputTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(reservationId <= 0 ? nameof(reservationId) : nameof(actualInputTokens));
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(5572449038609572177);", cancellationToken);
        var affected = await dbContext.GeminiQuotaReservations
            .Where(item => item.Id == reservationId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.InputTokens, actualInputTokens), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return affected == 1;
    }

    public async Task<GeminiQuotaReservationResult> TryReserveAsync(
        GeminiQuotaLimits? limits,
        DateTimeOffset now,
        int estimatedInputTokens,
        CancellationToken cancellationToken = default)
    {
        now = now.ToUniversalTime();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(5572449038609572177);", cancellationToken);
        var blockedUntil = await dbContext.GeminiQuotaReservations.AsNoTracking()
            .Where(item => item.ProviderBlockedUntil > now)
            .MaxAsync(item => item.ProviderBlockedUntil, cancellationToken);
        if (blockedUntil is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(new GeminiQuotaDecision(false, "provider_quota", blockedUntil), null);
        }

        var stored = await dbContext.GeminiQuotaReservations.AsNoTracking()
            .Where(item => item.ReservedAt >= now.AddHours(-26))
            .Select(item => new GeminiQuotaReservation(item.ReservedAt, item.InputTokens))
            .ToListAsync(cancellationToken);
        var decision = GeminiQuotaPolicy.Evaluate(limits, now, estimatedInputTokens, stored);
        if (!decision.Allowed)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(decision, null);
        }

        var reservation = new GeminiQuotaReservationEntity { ReservedAt = now, InputTokens = estimatedInputTokens };
        dbContext.GeminiQuotaReservations.Add(reservation);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(decision, reservation.Id);
    }
}