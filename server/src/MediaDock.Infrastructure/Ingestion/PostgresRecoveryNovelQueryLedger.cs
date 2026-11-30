using MediaDock.Application.Ingestion;
using MediaDock.Application.Metadata;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Ingestion;

public enum RecoveryNovelQueryReservation
{
    Reserved,
    AlreadyReserved,
    LimitReached,
    LeaseLost
}

public sealed class PostgresRecoveryNovelQueryLedger(MediaDockDbContext dbContext)
{
    public async Task<IReadOnlyList<RecoveryTitleQuery>> GetReservedQueriesAsync(
        Guid groupId, CancellationToken cancellationToken = default)
    {
        if (groupId == Guid.Empty)
        {
            throw new ArgumentException("A recovery group ID is required.", nameof(groupId));
        }

        return await dbContext.RecoveryNovelQueries.AsNoTracking()
            .Where(entry => entry.GroupId == groupId)
            .OrderBy(entry => entry.Id)
            .Select(entry => new RecoveryTitleQuery(entry.Title, entry.Year))
            .ToListAsync(cancellationToken);
    }

    public async Task<RecoveryNovelQueryReservation> TryReserveForLeaseAsync(
        RecoveryOperationLease lease, RecoveryTitleQuery query, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var groupId = lease.OperationId;
        ArgumentNullException.ThrowIfNull(query);
        if (groupId == Guid.Empty || string.IsNullOrWhiteSpace(query.Title) || query.Title.Length > 160 ||
            query.Title.Any(char.IsControl) ||
            query.Year is < 1888 || query.Year > DateTime.UtcNow.Year + 10)
        {
            throw new ArgumentException("Invalid recovery query or group.");
        }

        var (normalizedTitle, year) = RecoveryQueryPlanner.QueryKey(query);
        if (normalizedTitle.Length > 512)
        {
            throw new ArgumentException("The normalized recovery query is too long.", nameof(query));
        }

        var yearKey = year ?? 0;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockAndCheckLeaseAsync(lease, now, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return RecoveryNovelQueryReservation.LeaseLost;
        }

        await dbContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(5572449038609572178);", cancellationToken);
        var entries = dbContext.RecoveryNovelQueries.AsNoTracking().Where(entry => entry.GroupId == groupId);
        if (await entries.AnyAsync(entry => entry.NormalizedTitle == normalizedTitle && entry.YearKey == yearKey, cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return RecoveryNovelQueryReservation.AlreadyReserved;
        }

        if (await entries.CountAsync(cancellationToken) >= RecoveryQueryPlanner.MaximumNovelQueries)
        {
            await transaction.CommitAsync(cancellationToken);
            return RecoveryNovelQueryReservation.LimitReached;
        }

        dbContext.RecoveryNovelQueries.Add(new RecoveryNovelQuery
        {
            GroupId = groupId,
            Title = query.Title,
            NormalizedTitle = normalizedTitle,
            Year = year,
            YearKey = yearKey,
            ReservedAt = now.ToUniversalTime()
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return RecoveryNovelQueryReservation.Reserved;
    }

    public async Task<bool> TryCompleteAsync(
        RecoveryOperationLease lease, RecoveryTitleQuery query, string outcome, string? imdbId, int httpAttempts,
        DateTimeOffset now, CancellationToken cancellationToken = default, string? resultMetadataJson = null)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(query);
        if (outcome is not ("found" or "not_found" or "failed") || httpAttempts is < 0 or > 6 ||
            (outcome == "found" ? !ImdbIdNormalizer.IsValid(imdbId) : imdbId is not null || resultMetadataJson is not null) ||
            resultMetadataJson?.Length > 32768)
        {
            throw new ArgumentException("Invalid recovery query outcome.");
        }

        var (normalizedTitle, year) = RecoveryQueryPlanner.QueryKey(query);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockAndCheckLeaseAsync(lease, now, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        var affected = await dbContext.RecoveryNovelQueries
            .Where(item => item.GroupId == lease.OperationId && item.NormalizedTitle == normalizedTitle &&
                item.YearKey == (year ?? 0) && item.Outcome == "unknown")
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Outcome, outcome)
                .SetProperty(item => item.ResultImdbId, imdbId)
                .SetProperty(item => item.ResultMetadataJson, resultMetadataJson)
                .SetProperty(item => item.HttpAttempts, httpAttempts)
                .SetProperty(item => item.CompletedAt, now.ToUniversalTime()), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return affected == 1;
    }

    private async Task<bool> LockAndCheckLeaseAsync(
        RecoveryOperationLease lease, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM recovery_operations WHERE id = {lease.OperationId} FOR UPDATE", cancellationToken);
        return await dbContext.RecoveryOperations.AsNoTracking().AnyAsync(item => item.Id == lease.OperationId &&
            item.LeaseId == lease.LeaseId && item.Version == lease.Version && item.State == lease.State &&
            item.LeaseUntil > now.ToUniversalTime(), cancellationToken);
    }
}