using MediaDock.Application.Metadata;
using MediaDock.Infrastructure.Metadata;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Ingestion;

public sealed class PostgresRecoveryOmdbAttemptBudget(MediaDockDbContext dbContext, Guid groupId) : IOmdbAttemptBudget
{
    public async Task<OmdbRecoveryReservation> TryReserveRequestAsync(
        DateOnly utcDate, int dailyRequestLimit, DateTimeOffset requestAt, CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        if (!await TryReserveGroupAsync(cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return OmdbRecoveryReservation.AttemptBudgetExhausted;
        }

        var dailyBudget = new PostgresOmdbRequestBudget(dbContext);
        if (!await dailyBudget.TryReserveAsync(utcDate, OmdbRequestPurpose.RssMatchRecovery, dailyRequestLimit,
                cancellationToken, requestAt))
        {
            await transaction.RollbackAsync(cancellationToken);
            return OmdbRecoveryReservation.DailyBudgetExhausted;
        }

        await transaction.CommitAsync(cancellationToken);
        return OmdbRecoveryReservation.Allowed;
    }

    private async Task<bool> TryReserveGroupAsync(CancellationToken cancellationToken)
    {
        if (groupId == Guid.Empty)
        {
            throw new ArgumentException("A recovery group ID is required.", nameof(groupId));
        }

        var affected = await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO recovery_omdb_attempt_counts (group_id, attempts)
            VALUES ({groupId}, 1)
            ON CONFLICT (group_id) DO UPDATE
            SET attempts = recovery_omdb_attempt_counts.attempts + 1
            WHERE recovery_omdb_attempt_counts.attempts < 6;
            """, cancellationToken);
        return affected == 1;
    }
}