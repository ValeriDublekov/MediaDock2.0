using MediaDock.Infrastructure.Ingestion;
using MediaDock.Application.Metadata;
using MediaDock.Infrastructure.Metadata;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Persistence")]
public sealed class RecoveryOperationStoreTests
{
    [Fact]
    public async Task UnsafeExplicitAliasIsNotSentToProvider()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_unsafe_alias_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var source = new Source { StableKey = "unsafe-alias", Name = "Movies", FeedType = "movie", Url = "https://example.test/feed" };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        var log = new ParseLog { SourceId = source.Id, SourceItemKey = "item", RawTitle = "First Name / Second Name / passkey secret [2001]",
            FeedName = "Movies", TorrentUrl = "https://example.test/torrent", ProcessedAt = DateTimeOffset.UtcNow, ParsedYear = 2001,
            LookupTitles = ["First Name", "Second Name"], RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion" };
        db.ParseLogs.Add(log);
        await db.SaveChangesAsync();
        var operation = (await new PostgresRecoveryOperationStore(db).GetOrCreateAsync(log.Id, DateTimeOffset.UtcNow))!.Value;
        var calls = 0;
        var executor = new PostgresRecoveryDeterministicExecutor(db, TimeProvider.System, (_, _, _) =>
        {
            calls++;
            throw new InvalidOperationException("Unsafe query reached the provider.");
        });
        Assert.Equal(RecoveryExecutionResult.NeedsReview, await executor.RunOneAsync(operation));
        Assert.Equal(0, calls);
        Assert.Empty(await db.RecoveryNovelQueries.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task OfflineRecommendationResumesFromCheckpointWithoutRepeatingUnknownCall()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_ai_offline_executor_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        var source = new Source { StableKey = "ai-offline", Name = "Movies", FeedType = "movie", Url = "https://example.test/feed" };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        var log = new ParseLog
        {
            SourceId = source.Id, SourceItemKey = "item", RawTitle = "First Name / Second Name [2001]",
            FeedName = "Movies", TorrentUrl = "https://example.test/torrent", ProcessedAt = now, ParsedYear = 2001,
            LookupTitles = ["First Name", "Second Name"], RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion"
        };
        db.ParseLogs.Add(log);
        await db.SaveChangesAsync();
        var operation = (await new PostgresRecoveryOperationStore(db).GetOrCreateAsync(log.Id, now))!.Value;
        var clock = new TestClock(now);
        var lookups = 0;
        var deterministic = new PostgresRecoveryDeterministicExecutor(db, clock, (query, _, _) =>
        {
            lookups++;
            Assert.Equal("Hidden Garden", query.Title);
            var metadata = new MetadataDetails("Hidden Garden", 2001, "tt1234567", "movie", "movie", "standard",
                null, null, null, null, [], [], null, null, null, null, null, null);
            return Task.FromResult(new MetadataResolution(MetadataLookupStatus.Found, metadata, false, 1));
        });
        Assert.Equal(RecoveryExecutionResult.AwaitingSelection, await deterministic.RunOneAsync(operation));
        var calls = 0;
        var recommendation = new PostgresRecoveryOfflineRecommendationExecutor(db, clock, (_, _) =>
        {
            calls++;
            return Task.FromResult("{\"items\":[{\"id\":\"group\",\"queries\":[{\"title\":\"Hidden Garden\",\"year\":2001}],\"reason\":\"alias\"}]}");
        });
        Assert.Equal(RecoveryExecutionResult.Progressed, await recommendation.RunOneAsync(operation));
        await using (var restarted = new MediaDockDbContext(options))
        {
            var continued = new PostgresRecoveryDeterministicExecutor(restarted, clock, (query, _, _) =>
            {
                lookups++;
                Assert.Equal("Hidden Garden", query.Title);
                return Task.FromResult(new MetadataResolution(MetadataLookupStatus.ConfirmedNotFound, null, false, 1));
            });
            Assert.Equal(RecoveryExecutionResult.Progressed, await continued.RunOneAsync(operation));
            Assert.Equal(RecoveryExecutionResult.AwaitingSelection, await continued.RunOneAsync(operation));
        }
        Assert.Equal(RecoveryExecutionResult.NeedsReview, await recommendation.RunOneAsync(operation));
        Assert.Equal(1, calls);
        Assert.Equal(1, lookups);
        Assert.Empty(await db.TorrentReleases.AsNoTracking().ToListAsync());

        var interruptedLog = new ParseLog
        {
            SourceId = source.Id, SourceItemKey = "interrupted", RawTitle = log.RawTitle, FeedName = log.FeedName,
            TorrentUrl = "https://example.test/other", ProcessedAt = now, ParsedYear = 2001, LookupTitles = log.LookupTitles,
            RetryState = "terminal", IgnoreReason = "metadata_not_found", OmdbStatus = "confirmed_not_found", EventKind = "ingestion"
        };
        db.ParseLogs.Add(interruptedLog);
        await db.SaveChangesAsync();
        var interrupted = (await new PostgresRecoveryOperationStore(db).GetOrCreateAsync(interruptedLog.Id, now))!.Value;
        Assert.Equal(RecoveryExecutionResult.AwaitingSelection, await deterministic.RunOneAsync(interrupted));
        var crashing = new PostgresRecoveryOfflineRecommendationExecutor(db, clock, (_, _) =>
        {
            calls++;
            throw new InvalidOperationException("simulated interruption");
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => crashing.RunOneAsync(interrupted));
        clock.Now = now.AddMinutes(3);
        Assert.Equal(RecoveryExecutionResult.NeedsReview, await crashing.RunOneAsync(interrupted));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task OfflineExecutorUsesRecoveryBudgetIncludingFallbacks()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_executor_budget_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        var source = new Source { StableKey = "budget-test", Name = "Movies", FeedType = "movie", Url = "https://example.test/feed" };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        var log = new ParseLog
        {
            SourceId = source.Id, SourceItemKey = "item", RawTitle = "First Name / Second Name / Third Name / Fourth Name / Fifth Name [2001]",
            FeedName = "Movies", TorrentUrl = "https://example.test/torrent", ProcessedAt = now, ParsedYear = 2001,
            LookupTitles = ["First Name", "Second Name"], RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion"
        };
        db.ParseLogs.Add(log);
        await db.SaveChangesAsync();
        var operationId = (await new PostgresRecoveryOperationStore(db).GetOrCreateAsync(log.Id, now))!.Value;
        var handler = new NotFoundHandler();
        using var httpClient = new HttpClient(handler);
        var logger = new RecordingOmdbLogger();
        var factory = new OmdbClientFactory(httpClient, new PostgresOmdbRequestBudget(db), TimeProvider.System, db, logger);
        var executor = PostgresRecoveryDeterministicExecutor.CreateWithOmdb(db, TimeProvider.System, factory,
            new PostgresMetadataCacheStore(db), new PostgresImdbTitleLookup(db), "fixture-key", 1000, operationId);
        await Assert.ThrowsAsync<ArgumentException>(() => executor.RunOneAsync(Guid.NewGuid()));
        Assert.Equal(0, handler.RequestCount);

        for (var index = 0; index < 3; index++)
        {
            Assert.Equal(RecoveryExecutionResult.Progressed, await executor.RunOneAsync(operationId));
        }

        Assert.Equal(RecoveryExecutionResult.AwaitingSelection, await executor.RunOneAsync(operationId));
        Assert.Equal(6, handler.RequestCount);
        var requests = logger.Messages.Where(message => message.Contains("GET www.omdbapi.com lookup")).ToArray();
        Assert.Equal(6, requests.Length);
        Assert.Contains(requests, message => message.Contains("\"year\":2001"));
        Assert.Contains(requests, message => message.Contains("\"year\":null"));
        Assert.All(logger.Messages, message => Assert.DoesNotContain("fixture-key", message));
        Assert.All(requests, message => Assert.Contains(operationId.ToString(), message));
        Assert.Equal(6, (await db.RecoveryOmdbAttemptCounts.AsNoTracking().SingleAsync()).Attempts);
        Assert.Equal(6, (await db.OmdbDailyUsage.AsNoTracking().SingleAsync()).RecoveryRequests);
        Assert.Equal(3, await db.RecoveryNovelQueries.AsNoTracking().CountAsync(entry => entry.Outcome == "not_found"));
    }

    private sealed class NotFoundHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{\"Response\":\"False\",\"Error\":\"Movie not found!\"}")
            });
        }
    }

    private sealed class RecordingOmdbLogger : ILogger<OmdbClient>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    [Fact]
    public async Task OfflineExecutorPersistsResultsAndDoesNotApplyAnUnverifiedMatch()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_executor_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        var source = new Source { StableKey = "executor-test", Name = "Movies", FeedType = "movie", Url = "https://example.test/feed" };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        var log = new ParseLog
        {
            SourceId = source.Id, SourceItemKey = "item-1", RawTitle = "First Name / Second Name / Hidden Garden [2001]",
            FeedName = "Movies", TorrentUrl = "https://example.test/torrent", ProcessedAt = now, ParsedYear = 2001,
            LookupTitles = ["First Name", "Second Name"], RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion"
        };
        db.ParseLogs.Add(log);
        await db.SaveChangesAsync();
        var operationId = (await new PostgresRecoveryOperationStore(db).GetOrCreateAsync(log.Id, now))!.Value;
        var calls = 0;
        var executor = new PostgresRecoveryDeterministicExecutor(db, TimeProvider.System, (query, sourceType, _) =>
        {
            calls++;
            Assert.Equal("Hidden Garden", query.Title);
            Assert.Equal("movie", sourceType);
            var metadata = new MetadataDetails("Hidden Garden", 2001, "tt1234567", "movie", "movie", "standard",
                null, null, null, null, [], [], null, null, null, null, null, null);
            return Task.FromResult(new MetadataResolution(MetadataLookupStatus.Found, metadata, false, 1));
        });

        Assert.Equal(RecoveryExecutionResult.NeedsReview, await executor.RunOneAsync(operationId));
        Assert.Equal(RecoveryExecutionResult.Busy, await executor.RunOneAsync(operationId));
        Assert.Equal(1, calls);
        var entry = await db.RecoveryNovelQueries.AsNoTracking().SingleAsync();
        Assert.Equal("found", entry.Outcome);
        Assert.Equal("tt1234567", entry.ResultImdbId);
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<MetadataDetails>(entry.ResultMetadataJson!);
        Assert.NotNull(snapshot);
        Assert.Equal("Hidden Garden", snapshot.Title);
        Assert.Equal(2001, snapshot.Year);
        Assert.Equal("movie", snapshot.SourceType);
        await using var reopened = new MediaDockDbContext(options);
        var persistedSnapshot = await reopened.RecoveryNovelQueries.AsNoTracking()
            .Select(item => item.ResultMetadataJson).SingleAsync();
        Assert.Equal(entry.ResultMetadataJson, persistedSnapshot);
        Assert.Empty(await db.TorrentReleases.AsNoTracking().ToListAsync());

        var staleLog = new ParseLog
        {
            SourceId = source.Id, SourceItemKey = "item-2", RawTitle = log.RawTitle, FeedName = log.FeedName,
            TorrentUrl = "https://example.test/other", ProcessedAt = now, ParsedYear = 2001,
            LookupTitles = log.LookupTitles, RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion"
        };
        db.ParseLogs.Add(staleLog);
        await db.SaveChangesAsync();
        var staleId = (await new PostgresRecoveryOperationStore(db).GetOrCreateAsync(staleLog.Id, now))!.Value;
        db.RssItemStates.Add(new RssItemProcessingState
        {
            SourceId = source.Id, SourceItemKey = "item-2", Fingerprint = "manual", Disposition = "resolved", UpdatedAt = now
        });
        await db.SaveChangesAsync();
        Assert.Equal(RecoveryExecutionResult.Superseded, await executor.RunOneAsync(staleId));
        Assert.Equal(1, calls);

        var changedLog = new ParseLog
        {
            SourceId = source.Id, SourceItemKey = "item-3", RawTitle = log.RawTitle, FeedName = log.FeedName,
            TorrentUrl = "https://example.test/changed", ProcessedAt = now, ParsedYear = 2001,
            LookupTitles = log.LookupTitles, RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion"
        };
        db.ParseLogs.Add(changedLog);
        await db.SaveChangesAsync();
        var changedId = (await new PostgresRecoveryOperationStore(db).GetOrCreateAsync(changedLog.Id, now))!.Value;
        db.ParseLogs.Add(new ParseLog
        {
            SourceId = source.Id, SourceItemKey = "item-3", RawTitle = "Different Work [2002]", FeedName = log.FeedName,
            TorrentUrl = changedLog.TorrentUrl, ProcessedAt = now.AddSeconds(1), ParsedYear = 2002,
            RetryState = "terminal", IgnoreReason = "metadata_not_found", OmdbStatus = "confirmed_not_found", EventKind = "ingestion"
        });
        await db.SaveChangesAsync();
        Assert.Equal(RecoveryExecutionResult.Superseded, await executor.RunOneAsync(changedId));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("", "movie")]
    [InlineData("Hidden Garden", "series")]
    public async Task OfflineExecutorRejectsUnusableCandidate(string title, string sourceType)
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_invalid_candidate_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        var source = new Source { StableKey = "invalid-candidate", Name = "Movies", FeedType = "movie", Url = "https://example.test/feed" };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        var log = new ParseLog
        {
            SourceId = source.Id, SourceItemKey = "item", RawTitle = "First Name / Second Name / Hidden Garden [2001]",
            FeedName = "Movies", TorrentUrl = "https://example.test/torrent", ProcessedAt = now, ParsedYear = 2001,
            LookupTitles = ["First Name", "Second Name"], RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion"
        };
        db.ParseLogs.Add(log);
        await db.SaveChangesAsync();
        var operation = (await new PostgresRecoveryOperationStore(db).GetOrCreateAsync(log.Id, now))!.Value;
        var executor = new PostgresRecoveryDeterministicExecutor(db, TimeProvider.System, (_, _, _) =>
            Task.FromResult(new MetadataResolution(MetadataLookupStatus.Found,
                new MetadataDetails(title, 2001, "tt1234567", sourceType, sourceType, "standard",
                    null, null, null, null, [], [], null, null, null, null, null, null), false, 1)));

        Assert.Equal(RecoveryExecutionResult.NeedsReview, await executor.RunOneAsync(operation));
        var entry = await db.RecoveryNovelQueries.AsNoTracking().SingleAsync();
        Assert.Equal("failed", entry.Outcome);
        Assert.Null(entry.ResultImdbId);
        Assert.Empty(await db.TorrentReleases.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task OfflineExecutorDoesNotRepeatUnknownOutcomeAfterCrash()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_executor_crash_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        var source = new Source { StableKey = "crash-test", Name = "Movies", FeedType = "movie", Url = "https://example.test/feed" };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        var log = new ParseLog
        {
            SourceId = source.Id, SourceItemKey = "item", RawTitle = "First Name / Second Name / Hidden Garden [2001]",
            FeedName = "Movies", TorrentUrl = "https://example.test/torrent", ProcessedAt = now, ParsedYear = 2001,
            LookupTitles = ["First Name", "Second Name"], RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion"
        };
        db.ParseLogs.Add(log);
        await db.SaveChangesAsync();
        var operationId = (await new PostgresRecoveryOperationStore(db).GetOrCreateAsync(log.Id, now))!.Value;
        var clock = new TestClock(now);
        var calls = 0;
        var executor = new PostgresRecoveryDeterministicExecutor(db, clock, (_, _, _) =>
        {
            calls++;
            throw new InvalidOperationException("simulated interruption");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.RunOneAsync(operationId));
        Assert.Equal("unknown", (await db.RecoveryNovelQueries.AsNoTracking().SingleAsync()).Outcome);
        clock.Now = now.AddMinutes(3);
        Assert.Equal(RecoveryExecutionResult.NeedsReview, await executor.RunOneAsync(operationId));
        Assert.Equal(1, calls);
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task DuplicateRequestsAndExpiredWorkerAreFencedAcrossContexts()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_operation_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        var now = DateTimeOffset.UtcNow;
        long logId;
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
            var source = new Source { StableKey = "recovery-test", Name = "Movies", FeedType = "movie", Url = "https://example.test/feed" };
            setup.Sources.Add(source);
            await setup.SaveChangesAsync();
            var log = new ParseLog
            {
                SourceId = source.Id, SourceItemKey = "item-1", RawTitle = "Original / Other Title [2001]",
                FeedName = "Movies", TorrentUrl = "https://example.test/torrent", ProcessedAt = now,
                RetryState = "terminal", IgnoreReason = "metadata_not_found", OmdbStatus = "confirmed_not_found", EventKind = "ingestion"
            };
            setup.ParseLogs.Add(log);
            await setup.SaveChangesAsync();
            logId = log.Id;
        }

        var ids = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var context = new MediaDockDbContext(options);
            return await new PostgresRecoveryOperationStore(context).GetOrCreateAsync(logId, now);
        }));
        var operationId = Assert.Single(ids.Distinct())!.Value;
        var claims = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var context = new MediaDockDbContext(options);
            return await new PostgresRecoveryOperationStore(context).TryClaimAsync(operationId, now, TimeSpan.FromMinutes(1));
        }));
        var first = Assert.Single(claims.OfType<RecoveryOperationLease>());
        await using var reopened = new MediaDockDbContext(options);
        var store = new PostgresRecoveryOperationStore(reopened);
        var later = now.AddMinutes(2);
        var second = await store.TryClaimAsync(operationId, later, TimeSpan.FromMinutes(1));
        Assert.NotNull(second);
        Assert.False(await store.TryCheckpointAsync(first, "planned", later));
        Assert.True(await store.TryCheckpointAsync(second, "deferred", later, later.AddMinutes(5)));
        Assert.Null(await store.TryClaimAsync(operationId, later, TimeSpan.FromMinutes(1)));
        var resumed = await store.TryClaimAsync(operationId, later.AddMinutes(5), TimeSpan.FromMinutes(1));
        Assert.NotNull(resumed);
        Assert.True(await store.TryCheckpointAsync(resumed, "needs_review", later.AddMinutes(5)));
        Assert.Null(await store.TryClaimAsync(operationId, later.AddMinutes(6), TimeSpan.FromMinutes(1)));
        Assert.Equal(operationId, await store.GetOrCreateAsync(logId, now));

        var original = await reopened.ParseLogs.AsNoTracking().SingleAsync(item => item.Id == logId);
        var newer = new ParseLog
        {
            SourceId = original.SourceId, SourceItemKey = original.SourceItemKey, RawTitle = original.RawTitle,
            FeedName = original.FeedName, TorrentUrl = original.TorrentUrl, ProcessedAt = now.AddMinutes(10),
            RetryState = original.RetryState, IgnoreReason = original.IgnoreReason, OmdbStatus = original.OmdbStatus,
            EventKind = original.EventKind, ParsedYear = original.ParsedYear, LookupTitles = original.LookupTitles
        };
        reopened.ParseLogs.Add(newer);
        await reopened.SaveChangesAsync();
        Assert.Null(await store.GetOrCreateAsync(logId, now.AddMinutes(10)));
        Assert.Equal(operationId, await store.GetOrCreateAsync(newer.Id, now.AddMinutes(10)));
    }

    [Fact]
    public async Task DuplicateEnqueueRequestsKeepOneDurableJob()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_recovery_enqueue_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        var now = DateTimeOffset.UtcNow;
        long logId;
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
            var source = new Source { StableKey = "enqueue", Name = "Movies", FeedType = "movie", Url = "https://example.test/feed" };
            setup.Sources.Add(source);
            await setup.SaveChangesAsync();
            var log = new ParseLog { SourceId = source.Id, SourceItemKey = "item", RawTitle = "First Name / Second Name [2001]",
                FeedName = "Movies", TorrentUrl = "https://example.test/torrent", ProcessedAt = now,
                RetryState = "terminal", IgnoreReason = "metadata_not_found", OmdbStatus = "confirmed_not_found", EventKind = "ingestion" };
            setup.ParseLogs.Add(log);
            await setup.SaveChangesAsync();
            logId = log.Id;
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            await using var context = new MediaDockDbContext(options);
            return await new PostgresRecoveryOperationStore(context).GetOrCreateAndEnqueueAsync(logId, now);
        }));
        var result = Assert.Single(results.Distinct())!.Value;
        Assert.True(result.JobId > 0);
        await using var reopened = new MediaDockDbContext(options);
        Assert.Equal(1, await reopened.BackgroundJobs.CountAsync());
        Assert.Equal(result.JobId, (await reopened.RecoveryOperations.SingleAsync()).BackgroundJobId);
        Assert.Equal(result, await new PostgresRecoveryOperationStore(reopened).GetOrCreateAndEnqueueAsync(logId, now));
    }
}