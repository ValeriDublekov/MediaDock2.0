using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Persistence")]
public sealed class RecoveryNovelQueryLedgerTests
{
    [Fact]
    public async Task ReservationsAreBoundedAtomicAndSurviveRestart()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_query_ledger_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        var groupId = Guid.NewGuid();
        var otherGroup = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        RecoveryOperationLease lease;
        RecoveryOperationLease otherLease;
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
            setup.RecoveryOperations.AddRange(
                new RecoveryOperation { Id = groupId, EvidenceFingerprint = "first", SourceId = 1, SourceItemKey = "first", OriginalLogId = 1, CreatedAt = now, UpdatedAt = now },
                new RecoveryOperation { Id = otherGroup, EvidenceFingerprint = "second", SourceId = 1, SourceItemKey = "second", OriginalLogId = 2, CreatedAt = now, UpdatedAt = now });
            await setup.SaveChangesAsync();
            var store = new PostgresRecoveryOperationStore(setup);
            lease = (await store.TryClaimAsync(groupId, now, TimeSpan.FromMinutes(10)))!;
            otherLease = (await store.TryClaimAsync(otherGroup, now, TimeSpan.FromMinutes(10)))!;
        }

        var duplicates = await Task.WhenAll(Enumerable.Range(0, 12).Select(async index =>
        {
            await using var context = new MediaDockDbContext(options);
            var title = index % 2 == 0 ? "Café Azul" : "  CAFE\u0301  AZUL  ";
            return await new PostgresRecoveryNovelQueryLedger(context).TryReserveForLeaseAsync(lease, new(title, 2001), now);
        }));
        Assert.Equal(1, duplicates.Count(result => result == RecoveryNovelQueryReservation.Reserved));
        Assert.Equal(11, duplicates.Count(result => result == RecoveryNovelQueryReservation.AlreadyReserved));

        var remaining = await Task.WhenAll(Enumerable.Range(0, 8).Select(async index =>
        {
            await using var context = new MediaDockDbContext(options);
            return await new PostgresRecoveryNovelQueryLedger(context).TryReserveForLeaseAsync(lease, new($"Other Title {index}", null), now);
        }));
        Assert.Equal(2, remaining.Count(result => result == RecoveryNovelQueryReservation.Reserved));
        Assert.Equal(6, remaining.Count(result => result == RecoveryNovelQueryReservation.LimitReached));

        await using var reopened = new MediaDockDbContext(options);
        Assert.Equal(3, await reopened.RecoveryNovelQueries.CountAsync(entry => entry.GroupId == groupId));
        var ledger = new PostgresRecoveryNovelQueryLedger(reopened);
        var stored = await ledger.GetReservedQueriesAsync(groupId);
        Assert.Equal(3, stored.Count);
        Assert.Equal(2001, stored[0].Year);
        Assert.Equal(RecoveryQueryPlanner.QueryKey(new("Café Azul", 2001)), RecoveryQueryPlanner.QueryKey(stored[0]));
        Assert.Equal(RecoveryNovelQueryReservation.AlreadyReserved, await ledger.TryReserveForLeaseAsync(lease, new("café azul", 2001), now));
        Assert.Equal(RecoveryNovelQueryReservation.LimitReached, await ledger.TryReserveForLeaseAsync(lease, new("Café Azul", null), now));
        Assert.Equal(RecoveryNovelQueryReservation.Reserved, await ledger.TryReserveForLeaseAsync(otherLease, new("Café Azul", null), now));
        Assert.Equal(RecoveryNovelQueryReservation.AlreadyReserved, await ledger.TryReserveForLeaseAsync(otherLease, new("CAFE\u0301 AZUL", null), now));
        Assert.Equal(RecoveryNovelQueryReservation.Reserved, await ledger.TryReserveForLeaseAsync(otherLease, new("Café Azul", 2001), now));
        await Assert.ThrowsAsync<ArgumentException>(() => ledger.TryReserveForLeaseAsync(otherLease, new("Title\0", 2001), now));
        await Assert.ThrowsAsync<ArgumentException>(() => ledger.TryReserveForLeaseAsync(otherLease, new(new string('\ufdfa', 160), 2001), now));
        Assert.Equal(2, await reopened.RecoveryNovelQueries.CountAsync(entry => entry.GroupId == otherGroup));
    }
}