using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Persistence")]
public sealed class RecoveryFencedQueryLedgerTests
{
    [Fact]
    public async Task QueryOutcomeCannotBeWrittenByExpiredLease()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_fenced_query_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        var now = DateTimeOffset.UtcNow;
        var operationId = Guid.NewGuid();
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
            setup.RecoveryOperations.Add(new RecoveryOperation
            {
                Id = operationId, EvidenceFingerprint = "test-fingerprint", SourceId = 1,
                SourceItemKey = "item", OriginalLogId = 1, CreatedAt = now, UpdatedAt = now
            });
            await setup.SaveChangesAsync();
        }

        await using var db = new MediaDockDbContext(options);
        var store = new PostgresRecoveryOperationStore(db);
        var ledger = new PostgresRecoveryNovelQueryLedger(db);
        var first = await store.TryClaimAsync(operationId, now, TimeSpan.FromMinutes(1));
        Assert.NotNull(first);
        var query = new RecoveryTitleQuery("Example Title", 2001);
        Assert.Equal(RecoveryNovelQueryReservation.Reserved, await ledger.TryReserveForLeaseAsync(first, query, now));
        var later = now.AddMinutes(2);
        var second = await store.TryClaimAsync(operationId, later, TimeSpan.FromMinutes(1));
        Assert.NotNull(second);
        Assert.False(await ledger.TryCompleteAsync(first, query, "found", "tt1234567", 1, later));
        Assert.Equal(RecoveryNovelQueryReservation.LeaseLost, await ledger.TryReserveForLeaseAsync(first, new("Other Title", 2001), later));
        Assert.Equal("unknown", (await db.RecoveryNovelQueries.AsNoTracking().SingleAsync()).Outcome);
        Assert.True(await ledger.TryCompleteAsync(second, query, "not_found", null, 2, later));
        Assert.False(await ledger.TryCompleteAsync(second, query, "not_found", null, 2, later));
        var stored = await db.RecoveryNovelQueries.AsNoTracking().SingleAsync();
        Assert.Equal("not_found", stored.Outcome);
        Assert.Equal(2, stored.HttpAttempts);
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE recovery_novel_queries SET http_attempts = NULL WHERE id = {stored.Id}"));
    }
}