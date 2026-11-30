using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Infrastructure")]
public sealed class GeminiQuotaLimiterTests
{
    [Fact]
    public async Task ProviderThrottleSurvivesContextsAndCannotBeShortened()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_gemini_throttle_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var firstContext = new MediaDockDbContext(options);
        await firstContext.Database.MigrateAsync();
        var firstLimiter = new PostgresGeminiQuotaLimiter(firstContext);
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var limits = new GeminiQuotaLimits(60, 1000, 100, 0);
        var reservation = await firstLimiter.TryReserveAsync(limits, now, 100);

        await using var secondContext = new MediaDockDbContext(options);
        var secondLimiter = new PostgresGeminiQuotaLimiter(secondContext);
        await secondLimiter.RecordProviderThrottleAsync(reservation.ReservationId!.Value, now.AddMinutes(5));
        await firstLimiter.RecordProviderThrottleAsync(reservation.ReservationId.Value, now.AddMinutes(2));
        var blocked = await secondLimiter.TryReserveAsync(limits, now.AddMinutes(3), 100);
        Assert.Equal("provider_quota", blocked.Decision.Reason);
        Assert.Equal(now.AddMinutes(5), blocked.Decision.NextAttemptAt);
        Assert.True((await secondLimiter.TryReserveAsync(limits, now.AddMinutes(5), 100)).Decision.Allowed);
    }

    [Fact]
    public async Task ReconciledUsageChangesCapacityAcrossContexts()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_gemini_reconcile_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var firstContext = new MediaDockDbContext(options);
        await firstContext.Database.MigrateAsync();
        var limiter = new PostgresGeminiQuotaLimiter(firstContext);
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var limits = new GeminiQuotaLimits(60, 200, 100, 0);

        var first = await limiter.TryReserveAsync(limits, now, 80);
        Assert.True(await limiter.ReconcileInputTokensAsync(first.ReservationId!.Value, 150));

        await using var secondContext = new MediaDockDbContext(options);
        var secondLimiter = new PostgresGeminiQuotaLimiter(secondContext);
        var blocked = await secondLimiter.TryReserveAsync(limits, now.AddSeconds(1), 60);
        Assert.Equal("minute_quota", blocked.Decision.Reason);
        Assert.True(await secondLimiter.ReconcileInputTokensAsync(first.ReservationId.Value, 100));
        var allowed = await secondLimiter.TryReserveAsync(limits, now.AddSeconds(1), 60);
        Assert.True(allowed.Decision.Allowed);
        Assert.False(await secondLimiter.ReconcileInputTokensAsync(long.MaxValue, 100));
    }

    [Fact]
    public async Task ConcurrentReservationsAreAtomicAndSurviveNewContexts()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_gemini_quota_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
        }

        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var limits = new GeminiQuotaLimits(10, 1000, 10, 0);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(async index =>
        {
            await using var context = new MediaDockDbContext(options);
            return await new PostgresGeminiQuotaLimiter(context).TryReserveAsync(limits, now, 100);
        }));

        Assert.Single(results.Where(result => result.Decision.Allowed));
        Assert.Equal(4, results.Count(result => result.Decision.Reason == "minute_quota"));
        await using var reopened = new MediaDockDbContext(options);
        Assert.Equal(1, await reopened.GeminiQuotaReservations.CountAsync());
        var later = await new PostgresGeminiQuotaLimiter(reopened).TryReserveAsync(limits, now.AddSeconds(6), 100);
        Assert.True(later.Decision.Allowed);
        Assert.NotNull(later.ReservationId);
    }

    [Fact]
    public async Task MissingConfigurationNeverReservesQuota()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_gemini_unconfigured_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();

        var result = await new PostgresGeminiQuotaLimiter(db).TryReserveAsync(null, DateTimeOffset.UtcNow, 100);

        Assert.Equal("quota_not_configured", result.Decision.Reason);
        Assert.Null(result.ReservationId);
        Assert.Equal(0, await db.GeminiQuotaReservations.CountAsync());
    }
}