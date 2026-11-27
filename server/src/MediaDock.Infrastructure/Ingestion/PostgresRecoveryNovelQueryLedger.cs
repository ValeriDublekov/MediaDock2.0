using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Ingestion;

public enum RecoveryNovelQueryReservation
{
    Reserved,
    AlreadyReserved,
    LimitReached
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

    public async Task<RecoveryNovelQueryReservation> TryReserveAsync(
        Guid groupId, RecoveryTitleQuery query, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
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
}