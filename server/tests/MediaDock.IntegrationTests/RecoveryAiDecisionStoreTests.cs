using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Persistence")]
public sealed class RecoveryAiDecisionStoreTests
{
    [Fact]
    public async Task DecisionAndCheckpointSurviveRestartAndFenceExpiredWorkers()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_ai_decision_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        var now = DateTimeOffset.UtcNow;
        var operationId = Guid.NewGuid();
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
            setup.RecoveryOperations.Add(new RecoveryOperation
            {
                Id = operationId, EvidenceFingerprint = new string('A', 64), SourceId = 1,
                SourceItemKey = "item", OriginalLogId = 1, CreatedAt = now, UpdatedAt = now
            });
            await setup.SaveChangesAsync();
        }

        await using var first = new MediaDockDbContext(options);
        var firstLease = (await new PostgresRecoveryOperationStore(first).TryClaimAsync(operationId, now, TimeSpan.FromMinutes(1)))!;
        var firstStore = new PostgresRecoveryAiDecisionStore(first);
        Assert.Equal(RecoveryAiReservation.Reserved, await firstStore.TryReserveAsync(firstLease, "recommend", "fixture-model", "v1", now));
        Assert.Equal(RecoveryAiReservation.Unknown, await firstStore.TryReserveAsync(firstLease, "recommend", "fixture-model", "v1", now));

        var later = now.AddMinutes(2);
        await using var resumed = new MediaDockDbContext(options);
        var operations = new PostgresRecoveryOperationStore(resumed);
        var lease = (await operations.TryClaimAsync(operationId, later, TimeSpan.FromMinutes(1)))!;
        var decisions = new PostgresRecoveryAiDecisionStore(resumed);
        Assert.Equal(RecoveryAiReservation.Unknown, await decisions.TryReserveAsync(lease, "recommend", "fixture-model", "v1", later));
        var input = new RecoveryRecommendationInput("group", [], 0);
        const string response = "{\"items\":[{\"id\":\"group\",\"queries\":[{\"title\":\"Hidden Garden\",\"year\":2001}],\"reason\":\"alias\"}]}";
        Assert.False(await firstStore.CompleteRecommendationAsync(firstLease, response, input, later));
        Assert.False(await decisions.CompleteRecommendationAsync(lease, response, input, later));
        Assert.True(await operations.TryCheckpointAsync(lease, "needs_review", later));

        await using var reopened = new MediaDockDbContext(options);
        var saved = await reopened.RecoveryAiDecisions.AsNoTracking().SingleAsync();
        Assert.Null(saved.DecisionJson);
        Assert.Null(saved.CompletedAt);
        Assert.Equal("needs_review", (await reopened.RecoveryOperations.AsNoTracking().SingleAsync()).State);
    }

    [Fact]
    public async Task CompletedRecommendationIsCheckpointedAndNeverReservedAgain()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_ai_completed_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        db.RecoveryOperations.Add(new RecoveryOperation
        {
            Id = id, EvidenceFingerprint = new string('C', 64), SourceId = 1, SourceItemKey = "item",
            OriginalLogId = 1, CreatedAt = now, UpdatedAt = now
        });
        await db.SaveChangesAsync();
        var operations = new PostgresRecoveryOperationStore(db);
        var lease = (await operations.TryClaimAsync(id, now, TimeSpan.FromMinutes(1)))!;
        var store = new PostgresRecoveryAiDecisionStore(db);
        Assert.Equal(RecoveryAiReservation.Reserved, await store.TryReserveAsync(lease, "recommend", "fixture-model", "v1", now));
        var input = new RecoveryRecommendationInput("group", [], 0);
        const string response = "{\"items\":[{\"id\":\"group\",\"queries\":[{\"title\":\"Hidden Garden\",\"year\":2001}],\"reason\":\"alias\"}]}";
        Assert.True(await store.CompleteRecommendationAsync(lease, response, input, now));
        await using var reopened = new MediaDockDbContext(options);
        var saved = await reopened.RecoveryAiDecisions.AsNoTracking().SingleAsync();
        Assert.Contains("Hidden Garden", saved.DecisionJson);
        Assert.Equal("planned", (await reopened.RecoveryOperations.AsNoTracking().SingleAsync()).State);
        var next = (await new PostgresRecoveryOperationStore(reopened).TryClaimAsync(id, now, TimeSpan.FromMinutes(1)))!;
        Assert.Equal(RecoveryAiReservation.Completed, await new PostgresRecoveryAiDecisionStore(reopened)
            .TryReserveAsync(next, "recommend", "fixture-model", "v1", now));
    }

    [Fact]
    public async Task InvalidAndUnknownSelectionsAreNeverPersistedAsCandidates()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_ai_invalid_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        db.RecoveryOperations.Add(new RecoveryOperation
        {
            Id = id, EvidenceFingerprint = new string('B', 64), SourceId = 1, SourceItemKey = "item",
            OriginalLogId = 1, CreatedAt = now, UpdatedAt = now
        });
        await db.SaveChangesAsync();
        var lease = (await new PostgresRecoveryOperationStore(db).TryClaimAsync(id, now, TimeSpan.FromMinutes(1)))!;
        var store = new PostgresRecoveryAiDecisionStore(db);
        Assert.Equal(RecoveryAiReservation.Reserved, await store.TryReserveAsync(lease, "select", "fixture-model", "v1", now));
        var input = new RecoverySelectionInput("group", ["candidate1"], [], 0);
        const string response = "{\"items\":[{\"id\":\"group\",\"candidateId\":\"unknown\",\"query\":null,\"reason\":\"alias_year\"}]}";
        Assert.True(await store.CompleteSelectionAsync(lease, "select", response, input, now));
        var saved = await db.RecoveryAiDecisions.AsNoTracking().SingleAsync();
        Assert.Contains("invalid_response", saved.DecisionJson);
        Assert.DoesNotContain("unknown", saved.DecisionJson);
        Assert.Equal("needs_review", (await db.RecoveryOperations.AsNoTracking().SingleAsync()).State);
    }
}