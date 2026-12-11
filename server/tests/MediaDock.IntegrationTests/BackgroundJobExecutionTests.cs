using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MediaDock.Api.Catalog;
using MediaDock.Api.BackgroundJobs;
using MediaDock.Api.Common;
using MediaDock.Api.GoldenGlobes;
using MediaDock.Application.GoldenGlobes;
using MediaDock.Application.Epg;
using MediaDock.Application.OscarAwards;
using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using MediaDock.Infrastructure.GoldenGlobes;
using MediaDock.Infrastructure.Epg;
using MediaDock.Infrastructure.Metadata;
using MediaDock.Infrastructure.OscarAwards;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using static MediaDock.IntegrationTests.GoogleAuthenticationApiTestSupport;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Api")]
public sealed class BackgroundJobExecutionTests
{
    [Fact]
    public async Task ApiHostedDispatcherExecutesEpgRefreshFromOfflineSource()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_execution").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connectionString).Options;
        await using (var db = new MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        using var factory = new BackgroundJobsApiFactory(connectionString, epgSource: new EpgOfflineSource());
        using var client = factory.CreateClient();
        BackgroundJob? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            await using var check = new MediaDockDbContext(options);
            completed = await check.BackgroundJobs.AsNoTracking().FirstOrDefaultAsync(job => job.JobType == "epg_refresh");
            if (completed?.Status is "succeeded" or "partial" or "failed") break;
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.Equal("succeeded", completed?.Status);
        Assert.Equal("schedule", completed?.Trigger);
        await using var verify = new MediaDockDbContext(options);
        Assert.Equal(completed!.Id, (await verify.EpgAirings.SingleAsync()).LastImportJobId);
        var trace = await verify.BackgroundJobEvents.SingleAsync(item => item.JobId == completed.Id && item.EventCode == "epg_trace");
        Assert.False(string.IsNullOrWhiteSpace(JsonDocument.Parse(trace.DataJson!).RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task EpgDownloadFailureKeepsExistingDataAndReturnsSafeDiagnostics()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_failure").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connectionString).Options;
        await using (var db = new MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
            var source = new EpgOfflineSource();
            var job = new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "queued", EnqueuedAt = DateTimeOffset.UtcNow };
            db.BackgroundJobs.Add(job);
            await db.SaveChangesAsync();
            await new EpgRefreshService(db, source, new EpgFixtureImporter(db)).RefreshAsync(job.Id, DateTimeOffset.UtcNow);
            job.Status = "succeeded";
            job.StartedAt = job.EnqueuedAt;
            job.FinishedAt = job.EnqueuedAt;
            await db.SaveChangesAsync();
        }
        var afterDailyTime = new DateTimeOffset(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero);
        using var factory = new BackgroundJobsApiFactory(connectionString, timeProvider: new FixedTimeProvider(afterDailyTime), epgSource: new EpgFailingSource());
        using var client = factory.CreateClient();
        BackgroundJob? failed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            await using var check = new MediaDockDbContext(options);
            failed = await check.BackgroundJobs.AsNoTracking().FirstOrDefaultAsync(job => job.JobType == "epg_refresh" && job.Status == "failed");
            if (failed is not null) break;
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
        Assert.NotNull(failed);
        Assert.Equal("download_failed", failed.ErrorCode);
        Assert.Contains("503", failed.ResultSummary);
        Assert.DoesNotContain("private transport detail", failed.ResultSummary);
        await using var verify = new MediaDockDbContext(options);
        Assert.Single(await verify.EpgAirings.ToArrayAsync());
    }

    private sealed class EpgOfflineSource : IEpgSource
    {
        public Task<EpgDownloadResult> DownloadAsync(IReadOnlySet<string> activeChannelIds, CancellationToken cancellationToken = default)
        {
            var start = DateTimeOffset.UtcNow.AddDays(1);
            var slot = new EpgSlot("btv.bg", start, start.AddHours(1), "Film", null, EpgTitleParser.Parse("Film"));
            return Task.FromResult(new EpgDownloadResult(new EpgSnapshot([slot], [], new HashSet<string>()), 200, 1, "fixture"));
        }
    }

    private sealed class EpgFailingSource : IEpgSource
    {
        public Task<EpgDownloadResult> DownloadAsync(IReadOnlySet<string> activeChannelIds, CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("private transport detail", null, HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task ImdbRatingRefreshSchedulerCoalescesMissedSlotsAndWaitsForActiveJob()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_imdb_rating_scheduler_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(postgres.GetConnectionString()).Options;
        var now = new DateTimeOffset(2026, 11, 11, 1, 0, 0, TimeSpan.Zero);
        var previousCheckpoint = now.AddDays(-28);
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
            setup.BackgroundSchedulerStates.Add(new BackgroundSchedulerState
            {
                ScheduleName = "imdb_rating_refresh",
                LastEvaluatedSlotUtc = previousCheckpoint
            });
            setup.BackgroundJobs.Add(new BackgroundJob
            {
                JobType = "imdb_rating_refresh", Trigger = "manual", Status = "queued",
                EnqueuedAt = now.AddMinutes(-1), CurrentStage = "queued"
            });
            setup.BackgroundJobs.Add(new BackgroundJob
            {
                JobType = "rss_scan", Trigger = "manual", Status = "queued",
                EnqueuedAt = now.AddMinutes(-1), CurrentStage = "queued"
            });
            await setup.SaveChangesAsync();
        }

        async Task TickAsync()
        {
            await using var context = new MediaDockDbContext(options);
            var scheduler = new BackgroundJobScheduler(context,
                new PostgresOscarEnrichmentRepository(context),
                new PostgresGoldenGlobeEnrichmentRepository(context),
                new PostgresImdbTitleEnrichmentRepository(context), new FixedTimeProvider(now));
            await scheduler.EnqueueDueSlotAsync(CancellationToken.None);
        }

        await TickAsync();
        await using (var verify = new MediaDockDbContext(options))
        {
            Assert.Equal(previousCheckpoint, (await verify.BackgroundSchedulerStates.SingleAsync(
                state => state.ScheduleName == "imdb_rating_refresh")).LastEvaluatedSlotUtc);
            var manual = await verify.BackgroundJobs.SingleAsync(job => job.JobType == "imdb_rating_refresh");
            manual.Status = "succeeded";
            manual.StartedAt = now;
            manual.FinishedAt = now;
            manual.CurrentStage = "succeeded";
            await verify.SaveChangesAsync();
        }

        await Task.WhenAll(TickAsync(), TickAsync());
        await using var result = new MediaDockDbContext(options);
        var scheduled = await result.BackgroundJobs.AsNoTracking().SingleAsync(job =>
            job.JobType == "imdb_rating_refresh" && job.Trigger == "schedule");
        Assert.Equal(now, scheduled.ScheduledSlotUtc);
        Assert.Equal(now, (await result.BackgroundSchedulerStates.SingleAsync(
            state => state.ScheduleName == "imdb_rating_refresh")).LastEvaluatedSlotUtc);
        Assert.Equal(1, await result.BackgroundJobEvents.CountAsync(item => item.JobId == scheduled.Id));
    }

    [Fact]
    public async Task SchedulerQueuesEligibleEnrichmentsAlongsideTheDailyScan()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_imdb_catalog_schedule_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .Options;
        var now = new DateTimeOffset(2026, 10, 23, 6, 0, 0, TimeSpan.Zero);
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var settings = await db.Settings.SingleAsync(item => item.Id == 1);
        settings.OmdbDailyRequestLimit = 100;
        settings.UpdatedAt = now;
        db.ImdbTitles.Add(new Infrastructure.Persistence.Entities.ImdbTitle
        {
            ImdbId = "tt1111111",
            MetadataStatus = "pending",
            UpdatedAt = now
        });
        db.OscarMovies.Add(new OscarMovie
        {
            StableKey = "scheduled-oscar-title",
            FilmTitle = "Scheduled Oscar Title",
            NormalizedTitle = "scheduled oscar title",
            FilmYear = 2025,
            ImportedAt = now,
            UpdatedAt = now
        });
        var goldenGlobeTitle = new GoldenGlobeTitle
        {
            Title = "Scheduled Golden Globes Title",
            Year = 2025,
            NomineeType = "movie"
        };
        var goldenGlobeAward = new GoldenGlobeAward { Name = "Scheduled Test Award" };
        db.GoldenGlobeNominations.Add(new GoldenGlobeNomination
        {
            ImportKey = "scheduled-golden-globes-nomination",
            Winner = false,
            Award = goldenGlobeAward,
            GoldenGlobeTitle = goldenGlobeTitle
        });
        db.BackgroundSchedulerStates.Add(new Infrastructure.Persistence.Entities.BackgroundSchedulerState
        {
            ScheduleName = "rss_ingestion",
            LastEvaluatedSlotUtc = now.AddDays(-1)
        });
        await db.SaveChangesAsync();

        var scheduler = new BackgroundJobScheduler(
            db,
            new PostgresOscarEnrichmentRepository(db),
            new PostgresGoldenGlobeEnrichmentRepository(db),
            new PostgresImdbTitleEnrichmentRepository(db),
            new FixedTimeProvider(now));
        await scheduler.EnqueueDueSlotAsync(CancellationToken.None);

        var jobs = await db.BackgroundJobs.AsNoTracking().ToListAsync();
        Assert.Contains(jobs, job => job.JobType == "rss_scan" && job.Trigger == "schedule");
        Assert.Contains(jobs, job => job.JobType == "oscar_enrichment" && job.Trigger == "schedule" && job.Status == "queued");
        Assert.Contains(jobs, job => job.JobType == "golden_globe_enrichment" && job.Trigger == "schedule" && job.Status == "queued");
        Assert.Contains(jobs, job => job.JobType == "imdb_catalog_enrichment" && job.Trigger == "schedule" && job.Status == "queued");

        var completedJobs = await db.BackgroundJobs.ToListAsync();
        foreach (var job in completedJobs)
        {
            job.Status = "partial";
            job.StartedAt = now;
            job.FinishedAt = now;
            job.CurrentStage = "partial";
            job.ErrorCode = "daily_budget_exhausted";
        }
        var schedulerState = await db.BackgroundSchedulerStates.SingleAsync(state => state.ScheduleName == "rss_ingestion");
        schedulerState.LastEvaluatedSlotUtc = new DateTimeOffset(2026, 10, 23, 4, 0, 0, TimeSpan.Zero);
        db.OmdbDailyUsage.Add(new OmdbDailyUsage
        {
            UtcDate = DateOnly.FromDateTime(now.UtcDateTime),
            TotalRequests = 100,
            DailyRequestLimitReached = true
        });
        await db.SaveChangesAsync();

        var sameDaySlot = new DateTimeOffset(2026, 10, 23, 16, 0, 0, TimeSpan.Zero);
        var sameDayScheduler = new BackgroundJobScheduler(
            db,
            new PostgresOscarEnrichmentRepository(db),
            new PostgresGoldenGlobeEnrichmentRepository(db),
            new PostgresImdbTitleEnrichmentRepository(db),
            new FixedTimeProvider(sameDaySlot));
        await sameDayScheduler.EnqueueDueSlotAsync(CancellationToken.None);
        var sameDayScheduledEnrichments = await db.BackgroundJobs.AsNoTracking()
            .Where(job => job.Trigger == "schedule"
                && job.JobType != "rss_scan")
            .CountAsync();
        Assert.Equal(3, sameDayScheduledEnrichments);

        var sameDayScan = await db.BackgroundJobs.SingleAsync(job => job.JobType == "rss_scan" && job.Status == "queued");
        sameDayScan.Status = "succeeded";
        sameDayScan.StartedAt = sameDaySlot;
        sameDayScan.FinishedAt = sameDaySlot;
        sameDayScan.CurrentStage = "succeeded";
        await db.SaveChangesAsync();

        var nextDay = new DateTimeOffset(2026, 10, 24, 5, 0, 0, TimeSpan.Zero);
        var nextDayScheduler = new BackgroundJobScheduler(
            db,
            new PostgresOscarEnrichmentRepository(db),
            new PostgresGoldenGlobeEnrichmentRepository(db),
            new PostgresImdbTitleEnrichmentRepository(db),
            new FixedTimeProvider(nextDay));
        await nextDayScheduler.EnqueueDueSlotAsync(CancellationToken.None);

        var scheduledJobs = await db.BackgroundJobs.AsNoTracking()
            .Where(job => job.Trigger == "schedule")
            .ToListAsync();
        Assert.Equal(2, scheduledJobs.Count(job => job.JobType == "oscar_enrichment"));
        Assert.Equal(2, scheduledJobs.Count(job => job.JobType == "golden_globe_enrichment"));
        Assert.Equal(2, scheduledJobs.Count(job => job.JobType == "imdb_catalog_enrichment"));
    }

    [Fact]
    public async Task SchedulerQueuesQuotaRecoveryAtNineSofiaAfterEarlierQuotaFailure()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_omdb_quota_schedule_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .Options;
        var beforeProbeSlot = new DateTimeOffset(2026, 10, 23, 5, 59, 0, TimeSpan.Zero);
        var probeSlot = beforeProbeSlot.AddMinutes(1);
        var quotaAt = new DateTimeOffset(2026, 10, 23, 5, 0, 0, TimeSpan.Zero);
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var settings = await db.Settings.SingleAsync(item => item.Id == 1);
        settings.OmdbDailyRequestLimit = 100;
        db.OmdbDailyUsage.Add(new OmdbDailyUsage
        {
            UtcDate = DateOnly.FromDateTime(quotaAt.UtcDateTime),
            TotalRequests = 10,
            ProviderQuotaExceeded = true,
            ProviderQuotaExceededAt = quotaAt,
            LastProviderErrorAt = quotaAt
        });
        db.BackgroundSchedulerStates.Add(new Infrastructure.Persistence.Entities.BackgroundSchedulerState
        {
            ScheduleName = "rss_ingestion",
            LastEvaluatedSlotUtc = beforeProbeSlot.AddMinutes(-15)
        });
        await db.SaveChangesAsync();

        BackgroundJobScheduler CreateScheduler(DateTimeOffset now) => new(
            db,
            new PostgresOscarEnrichmentRepository(db),
            new PostgresGoldenGlobeEnrichmentRepository(db),
            new PostgresImdbTitleEnrichmentRepository(db),
            new FixedTimeProvider(now));

        await CreateScheduler(beforeProbeSlot).EnqueueDueSlotAsync(CancellationToken.None);
        Assert.Empty(await db.BackgroundJobs.AsNoTracking()
            .Where(job => job.JobType == "omdb_quota_recovery")
            .ToListAsync());

        await CreateScheduler(probeSlot).EnqueueDueSlotAsync(CancellationToken.None);
        var recoveryJob = await db.BackgroundJobs.AsNoTracking()
            .SingleAsync(job => job.JobType == "omdb_quota_recovery");
        Assert.Equal("queued", recoveryJob.Status);
        Assert.Equal("2026-10-23", JsonDocument.Parse(recoveryJob.ResultSummary!).RootElement
            .GetProperty("quotaUtcDate").GetString());
    }

    [Fact]
    public async Task QuotaRecoveryProbeResetsDailyUsageAndQueuesFailedRecheck()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_omdb_quota_recovery_test").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        var now = new DateTimeOffset(2026, 6, 15, 6, 0, 0, TimeSpan.Zero);
        var quotaAt = now.AddHours(-1);
        await using (var db = new MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
            await ConfigureSettingsAsync(db, now);
            db.OmdbDailyUsage.Add(new OmdbDailyUsage
            {
                UtcDate = DateOnly.FromDateTime(now.UtcDateTime),
                TotalRequests = 10,
                TorrentRequests = 2,
                OscarRequests = 1,
                ProviderQuotaExceeded = true,
                DailyRequestLimitReached = true,
                LastProviderRequestAt = quotaAt,
                LastProviderErrorAt = quotaAt,
                ProviderQuotaExceededAt = quotaAt
            });
            db.BackgroundSchedulerStates.Add(new Infrastructure.Persistence.Entities.BackgroundSchedulerState
            {
                ScheduleName = "rss_ingestion",
                LastEvaluatedSlotUtc = now.AddMinutes(-30)
            });
            await db.SaveChangesAsync();
        }

        var handler = new OmdbRecoveryHandler();
        using var factory = new BackgroundJobsApiFactory(
            connectionString,
            handler,
            timeProvider: new FixedTimeProvider(now));
        using var client = factory.CreateClient();
        Infrastructure.Persistence.Entities.BackgroundJob? recoveryJob = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            await using var verificationDb = new MediaDockDbContext(options);
            recoveryJob = await verificationDb.BackgroundJobs.AsNoTracking()
                .Where(job => job.JobType == "omdb_quota_recovery")
                .OrderByDescending(job => job.EnqueuedAt)
                .FirstOrDefaultAsync();
            if (recoveryJob?.Status is "succeeded" or "partial" or "failed")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.NotNull(recoveryJob);
        Assert.Equal("succeeded", recoveryJob.Status);
        Assert.Equal(1, handler.RequestCount);
        await using var resultDb = new MediaDockDbContext(options);
        var usage = await resultDb.OmdbDailyUsage.AsNoTracking()
            .SingleAsync(item => item.UtcDate == DateOnly.FromDateTime(now.UtcDateTime));
        Assert.Equal(0, usage.TotalRequests);
        Assert.Equal(0, usage.TorrentRequests);
        Assert.Equal(0, usage.OscarRequests);
        Assert.False(usage.ProviderQuotaExceeded);
        Assert.NotNull(usage.QuotaRecoveryAttemptedAt);
        Assert.NotNull(usage.QuotaRecoverySucceededAt);
        Assert.True(usage.LastProviderSuccessAt >= quotaAt);
        Assert.Contains(await resultDb.BackgroundJobs.AsNoTracking().ToListAsync(), job =>
            job.JobType == "rss_scan" && job.Trigger == "manual");
    }

    [Fact]
    public async Task QuotaRecoveryQueuesEligibleAwardAndCatalogEnrichments()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_omdb_quota_requeue_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .Options;
        var now = new DateTimeOffset(2026, 10, 23, 6, 0, 0, TimeSpan.Zero);
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        await ConfigureSettingsAsync(db, now);
        db.OscarMovies.Add(new OscarMovie
        {
            StableKey = "quota-recovery-oscar-title",
            FilmTitle = "Quota Recovery Oscar Title",
            NormalizedTitle = "quota recovery oscar title",
            FilmYear = 2025,
            ImportedAt = now,
            UpdatedAt = now
        });
        var goldenGlobeTitle = new GoldenGlobeTitle
        {
            Title = "Quota Recovery Golden Globes Title",
            Year = 2025,
            NomineeType = "movie"
        };
        var goldenGlobeAward = new GoldenGlobeAward { Name = "Quota Recovery Award" };
        db.GoldenGlobeNominations.Add(new GoldenGlobeNomination
        {
            ImportKey = "quota-recovery-golden-globes-nomination",
            Winner = false,
            Award = goldenGlobeAward,
            GoldenGlobeTitle = goldenGlobeTitle
        });
        db.ImdbTitles.Add(new Infrastructure.Persistence.Entities.ImdbTitle
        {
            ImdbId = "tt3333333",
            MetadataStatus = "pending",
            UpdatedAt = now
        });
        await db.SaveChangesAsync();

        var scheduler = new BackgroundJobScheduler(
            db,
            new PostgresOscarEnrichmentRepository(db),
            new PostgresGoldenGlobeEnrichmentRepository(db),
            new PostgresImdbTitleEnrichmentRepository(db),
            new FixedTimeProvider(now));
        await scheduler.EnqueueEnrichmentJobsAfterQuotaRecoveryAsync(now, CancellationToken.None);

        var jobs = await db.BackgroundJobs.AsNoTracking().ToListAsync();
        Assert.Contains(jobs, job => job.JobType == "oscar_enrichment" && job.Trigger == "quota_recovery");
        Assert.Contains(jobs, job => job.JobType == "golden_globe_enrichment" && job.Trigger == "quota_recovery");
        Assert.Contains(jobs, job => job.JobType == "imdb_catalog_enrichment" && job.Trigger == "quota_recovery");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImdbDatasetImportAppliesCandidatesOrRejectsInvalidSnapshots(bool invalidBasics)
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_imdb_dataset_placeholder").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connectionString).Options;
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
            setup.ImdbTitles.Add(new ImdbTitle { ImdbId = "tt0000001", TitleText = "Existing", Year = 1999,
                ImdbRating = 2m, ImdbVotes = 5, MetadataStatus = "pending", UpdatedAt = DateTimeOffset.UtcNow });
            await setup.SaveChangesAsync();
        }

        var stagingDirectory = Path.Combine(Path.GetFullPath("../../../../../../.test-tmp", AppContext.BaseDirectory),
            $"imdb-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDirectory);
        var abandoned = Path.Combine(stagingDirectory, "mediadock-imdb-dataset-123-abandoned.jsonl");
        await File.WriteAllTextAsync(abandoned, "abandoned");
        var ratings = CompressSnapshot("tconst\taverageRating\tnumVotes\ntt0000001\t8.0\t100\ntt0000002\t9.0\t200\ntt0000003\t8.0\t100\ntt0000004\t8.0\t100\ntt0000005\t8.0\t100\n");
        var basics = CompressSnapshot(invalidBasics
            ? "tconst\ttitleType\tprimaryTitle\n"
            : "tconst\ttitleType\tprimaryTitle\tstartYear\ntt0000002\ttvSeries\tNew\t2024\ntt0000001\tmovie\tExisting\t2024\ntt0000003\tmovie\tMovie\t2024\ntt0000004\ttvMovie\tTV Movie\t2024\ntt0000005\ttvMiniSeries\tMini\t2024\n");
        using var factory = new BackgroundJobsApiFactory(connectionString, imdbDatasetSnapshots: (ratings, basics), stagingDirectory: stagingDirectory);
        using var client = factory.CreateClient();
        async Task<BackgroundJobResponse> RunAsync(bool dryRun, int minimumVotes = 0)
        {
            using var response = await client.PostAsJsonAsync("/api/background-jobs/imdb-dataset-import",
            new { fromYear = 2024, toYear = 2024, minimumRating = 0, minimumVotes, dryRun });
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var accepted = (await response.Content.ReadFromJsonAsync<BackgroundJobAcceptedResponse>())!;
            BackgroundJobResponse? completed = null;
            for (var attempt = 0; attempt < 60; attempt++)
            {
                completed = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{accepted.Id}");
                if (completed?.Status is "succeeded" or "failed") break;
                await Task.Delay(TimeSpan.FromMilliseconds(250));
            }
            Assert.NotNull(completed);
            return completed;
        }
        var preview = await RunAsync(true);
        if (invalidBasics)
        {
            Assert.Equal("failed", preview.Status);
            Assert.Equal("invalid_dataset", preview.ErrorCode);
            Assert.Contains("missing required column: startYear", preview.ResultSummary!.Value.GetProperty("error").GetString());
            Assert.Equal("basics", preview.ResultSummary.Value.GetProperty("dataset").GetString());
            Assert.Equal("imdb_dataset_basics", preview.ResultSummary.Value.GetProperty("stage").GetString());
        }
        else
        {
            Assert.Equal("succeeded", preview.Status);
            var previewSummary = preview.ResultSummary!.Value;
            Assert.Equal(5, previewSummary.GetProperty("staging").GetProperty("Candidates").GetInt64());
            var catalog = previewSummary.GetProperty("catalog");
            Assert.Equal(1, catalog.GetProperty("ExistingOrSkipped").GetInt64());
            Assert.Equal(4, catalog.GetProperty("WouldInsert").GetInt64());
            foreach (var sourceType in new[] { "movie", "tvMovie", "tvSeries", "tvMiniSeries" })
                Assert.Equal(1, catalog.GetProperty("WouldInsertBySourceType").GetProperty(sourceType).GetInt64());
            await using (var afterPreview = new MediaDockDbContext(options))
                Assert.Equal(1, await afterPreview.ImdbTitles.CountAsync());
            var empty = await RunAsync(true, minimumVotes: 201);
            Assert.Equal("succeeded", empty.Status);
            Assert.Equal(0, empty.ResultSummary!.Value.GetProperty("catalog").GetProperty("WouldInsert").GetInt64());
            Assert.Equal(0, empty.ResultSummary.Value.GetProperty("staging").GetProperty("Candidates").GetInt64());
            var live = await RunAsync(false);
            Assert.Equal("succeeded", live.Status);
            Assert.Equal(4, live.ResultSummary!.Value.GetProperty("catalog").GetProperty("Inserted").GetInt64());
            Assert.Equal(1, live.ResultSummary.Value.GetProperty("catalog").GetProperty("ExistingOrSkipped").GetInt64());
            var repeat = await RunAsync(false);
            Assert.Equal("succeeded", repeat.Status);
            Assert.Equal(0, repeat.ResultSummary!.Value.GetProperty("catalog").GetProperty("Inserted").GetInt64());
            Assert.Equal(5, repeat.ResultSummary.Value.GetProperty("catalog").GetProperty("ExistingOrSkipped").GetInt64());
            var previous = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{preview.Id}");
            Assert.Equal(4, previous!.ResultSummary!.Value.GetProperty("catalog").GetProperty("WouldInsert").GetInt64());
        }
        await using var verify = new MediaDockDbContext(options);
        var titles = await verify.ImdbTitles.ToListAsync();
        Assert.Equal(invalidBasics ? 1 : 5, titles.Count);
        var title = Assert.Single(titles, item => item.ImdbId == "tt0000001");
        Assert.Equal("Existing", title.TitleText);
        Assert.Equal(1999, title.Year);
        Assert.Equal(2m, title.ImdbRating);
        Assert.Equal(5, title.ImdbVotes);
        if (!invalidBasics)
        {
            Assert.All(titles.Where(item => item.ImdbId != "tt0000001"), item => Assert.Equal("pending", item.MetadataStatus));
            Assert.Equal("series", Assert.Single(titles, item => item.ImdbId == "tt0000002").MediaType);
            Assert.Equal("movie", Assert.Single(titles, item => item.ImdbId == "tt0000004").MediaType);
        }
        Assert.Empty(await verify.ScanRuns.ToListAsync());
        Assert.Empty(Directory.GetFiles(stagingDirectory));
        Directory.Delete(stagingDirectory);
    }

    [Fact]
    public async Task ImdbDatasetImportRollsBackEarlierBatchesWhenLaterInsertFails()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_imdb_dataset_rollback").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connectionString).Options;
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
            await setup.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_test_title() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.imdb_id = 'tt0000501' THEN RAISE EXCEPTION 'test insert failure'; END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER reject_test_title BEFORE INSERT ON imdb_titles
                FOR EACH ROW EXECUTE FUNCTION reject_test_title();
                """);
        }
        var ratings = new StringBuilder("tconst\taverageRating\tnumVotes\n");
        var basics = new StringBuilder("tconst\ttitleType\tprimaryTitle\tstartYear\n");
        for (var index = 1; index <= 501; index++)
        {
            ratings.Append($"tt{index:D7}\t8.0\t100\n");
            basics.Append($"tt{index:D7}\tmovie\tTitle\t2024\n");
        }
        var stagingDirectory = Path.Combine(Path.GetFullPath("../../../../../../.test-tmp", AppContext.BaseDirectory),
            $"imdb-stage-{Guid.NewGuid():N}");
        using var factory = new BackgroundJobsApiFactory(connectionString,
            imdbDatasetSnapshots: (CompressSnapshot(ratings.ToString()), CompressSnapshot(basics.ToString())), stagingDirectory: stagingDirectory);
        using var client = factory.CreateClient();
        using (var previewResponse = await client.PostAsJsonAsync("/api/background-jobs/imdb-dataset-import",
            new { fromYear = 2024, toYear = 2024, minimumRating = 0, minimumVotes = 0, dryRun = true }))
        {
            Assert.Equal(HttpStatusCode.Accepted, previewResponse.StatusCode);
            var previewId = (await previewResponse.Content.ReadFromJsonAsync<BackgroundJobAcceptedResponse>())!.Id;
            BackgroundJobResponse? preview = null;
            for (var attempt = 0; attempt < 60; attempt++)
            {
                preview = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{previewId}");
                if (preview?.Status is "succeeded" or "failed") break;
                await Task.Delay(TimeSpan.FromMilliseconds(250));
            }
            Assert.Equal("succeeded", preview?.Status);
            Assert.Equal(501, preview!.ResultSummary!.Value.GetProperty("catalog").GetProperty("WouldInsert").GetInt64());
            Assert.Equal(501, preview.ResultSummary.Value.GetProperty("catalog").GetProperty("WouldInsertBySourceType").GetProperty("movie").GetInt64());
        }
        using var response = await client.PostAsJsonAsync("/api/background-jobs/imdb-dataset-import",
            new { fromYear = 2024, toYear = 2024, minimumRating = 0, minimumVotes = 0, dryRun = false });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = (await response.Content.ReadFromJsonAsync<BackgroundJobAcceptedResponse>())!;
        BackgroundJobResponse? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completed = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{accepted.Id}");
            if (completed?.Status is "succeeded" or "failed") break;
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
        Assert.Equal("failed", completed?.Status);
        Assert.Equal("database_write_failed", completed!.ErrorCode);
        Assert.Contains("no inserts were reported", completed.ResultSummary!.Value.GetProperty("error").GetString());
        Assert.Equal("imdb_dataset_apply", completed.ResultSummary.Value.GetProperty("stage").GetString());
        await using var verify = new MediaDockDbContext(options);
        Assert.Equal(0, await verify.ImdbTitles.CountAsync());
        Assert.Empty(Directory.GetFiles(stagingDirectory));
        Directory.Delete(stagingDirectory);
    }

    [Fact]
    public async Task ImdbDatasetImportCountsAConcurrentInsertAsSkipped()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_imdb_dataset_concurrent").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connectionString).Options;
        await using (var setup = new MediaDockDbContext(options))
            await setup.Database.MigrateAsync();
        var stagingDirectory = Path.Combine(Path.GetFullPath("../../../../../../.test-tmp", AppContext.BaseDirectory),
            $"imdb-stage-{Guid.NewGuid():N}");
        var ratings = CompressSnapshot("tconst\taverageRating\tnumVotes\ntt0000001\t8.0\t100\n");
        var basics = CompressSnapshot("tconst\ttitleType\tprimaryTitle\tstartYear\ntt0000001\tmovie\tSnapshot\t2024\n");
        using var factory = new BackgroundJobsApiFactory(connectionString, imdbDatasetSnapshots: (ratings, basics), stagingDirectory: stagingDirectory);
        using var client = factory.CreateClient();
        await using var competingConnection = new NpgsqlConnection(connectionString);
        await competingConnection.OpenAsync();
        await using var competingTransaction = await competingConnection.BeginTransactionAsync();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO imdb_titles (imdb_id, title, metadata_status, enrichment_attempt_count, updated_at)
            VALUES ('tt0000001', 'Concurrent', 'pending', 0, now())
            """, competingConnection, competingTransaction))
            await insert.ExecuteNonQueryAsync();
        using var response = await client.PostAsJsonAsync("/api/background-jobs/imdb-dataset-import",
            new { fromYear = 2024, toYear = 2024, minimumRating = 0, minimumVotes = 0, dryRun = false });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var jobId = (await response.Content.ReadFromJsonAsync<BackgroundJobAcceptedResponse>())!.Id;
        await using var observer = new NpgsqlConnection(connectionString);
        await observer.OpenAsync();
        var blocked = false;
        for (var attempt = 0; attempt < 120; attempt++)
        {
            await using var check = new NpgsqlCommand("""
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database()
                    AND wait_event_type = 'Lock' AND query LIKE '%INSERT INTO imdb_titles%')
                """, observer);
            blocked = (bool)(await check.ExecuteScalarAsync())!;
            if (blocked) break;
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
        Assert.True(blocked, "The import did not wait for the concurrent insert.");
        await competingTransaction.CommitAsync();
        BackgroundJobResponse? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completed = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{jobId}");
            if (completed?.Status is "succeeded" or "failed") break;
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
        Assert.Equal("succeeded", completed?.Status);
        var result = completed!.ResultSummary!.Value.GetProperty("catalog");
        Assert.Equal(0, result.GetProperty("Inserted").GetInt64());
        Assert.Equal(1, result.GetProperty("ExistingOrSkipped").GetInt64());
        await using var verify = new MediaDockDbContext(options);
        Assert.Equal("Concurrent", (await verify.ImdbTitles.SingleAsync()).TitleText);
        Assert.Empty(Directory.GetFiles(stagingDirectory));
        Directory.Delete(stagingDirectory);
    }

    [Fact]
    public async Task ImdbDatasetImportRecoversInterruptedStage()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_imdb_dataset_interrupted").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connectionString).Options;
        var now = DateTimeOffset.UtcNow;
        long jobId;
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
            var job = new BackgroundJob { JobType = "imdb_dataset_import", Trigger = "manual", Status = "running",
                EnqueuedAt = now, StartedAt = now, CurrentStage = "imdb_dataset_basics",
                InputJson = "{\"fromYear\":1,\"toYear\":9999,\"minimumRating\":0,\"minimumVotes\":0,\"dryRun\":true}" };
            setup.BackgroundJobs.Add(job);
            await setup.SaveChangesAsync();
            jobId = job.Id;
        }
        using var factory = new BackgroundJobsApiFactory(connectionString);
        using var client = factory.CreateClient();
        BackgroundJobResponse? recovered = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            recovered = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{jobId}");
            if (recovered?.Status == "failed") break;
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
        Assert.Equal("interrupted", recovered?.ErrorCode);
        Assert.Equal("imdb_dataset_basics", recovered!.ResultSummary!.Value.GetProperty("stage").GetString());
        Assert.Contains("Start a new job", recovered.ResultSummary.Value.GetProperty("error").GetString());
    }

    [Fact]
    public async Task ImdbRatingRefreshHandlerRecoversInterruptedJobAndReportsSuccessfulStages()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_imdb_refresh_handler").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connectionString).Options;
        var now = DateTimeOffset.UtcNow;
        long interruptedId;
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
            setup.ImdbTitles.Add(new ImdbTitle { ImdbId = "tt0000001", Year = TimeZoneInfo.ConvertTime(now,
                TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia")).Year, ImdbRating = 5m, ImdbVotes = 100, UpdatedAt = now });
            var interrupted = new BackgroundJob { JobType = "imdb_rating_refresh", Trigger = "manual", Status = "running",
                EnqueuedAt = now, StartedAt = now, CurrentStage = "imdb_rating_refresh_download" };
            setup.BackgroundJobs.Add(interrupted);
            await setup.SaveChangesAsync();
            interruptedId = interrupted.Id;
        }

        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionMode.Compress, leaveOpen: true))
        {
            await gzip.WriteAsync(Encoding.UTF8.GetBytes("tconst\taverageRating\tnumVotes\ntt0000001\t8.0\t200\n"));
        }
        using var factory = new BackgroundJobsApiFactory(connectionString, imdbSnapshot: buffer.ToArray());
        using var client = factory.CreateClient();
        BackgroundJobResponse? recovered = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            recovered = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{interruptedId}");
            if (recovered?.Status == "failed") break;
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
        Assert.Equal("interrupted", recovered?.ErrorCode);

        using var response = await client.PostAsync("/api/background-jobs/imdb-rating-refresh", null);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<BackgroundJobAcceptedResponse>();
        BackgroundJobResponse? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completed = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{accepted!.Id}");
            if (completed?.Status is "succeeded" or "failed") break;
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
        Assert.Equal("succeeded", completed?.Status);
        var summary = completed!.ResultSummary!.Value;
        Assert.Equal(1, summary.GetProperty("UpdatedRows").GetInt32());
        Assert.Equal(0, summary.GetProperty("ConcurrentConflicts").GetInt32());
        Assert.True(summary.GetProperty("CompressedBytes").GetInt64() > 0);
        Assert.True(summary.GetProperty("DecompressedBytes").GetInt64() > 0);
        Assert.True(summary.TryGetProperty("RetrievedAt", out _));
        Assert.True(summary.TryGetProperty("FinalizationMilliseconds", out _));
        Assert.True(summary.TryGetProperty("JobTotalMilliseconds", out _));
        await using var verify = new MediaDockDbContext(options);
        var events = await verify.BackgroundJobEvents.Where(item => item.JobId == accepted!.Id).ToListAsync();
        Assert.Contains(events, item => item.Message == "Applying validated IMDb rating changes.");
        Assert.Contains(events, item => item.Message.Contains("1 title updated"));
        Assert.Equal(8m, (await verify.ImdbTitles.AsNoTracking().SingleAsync()).ImdbRating);
    }

    [Fact]
    public async Task ImdbRatingRefreshInvalidSnapshotPersistsSafeFailureType()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_imdb_refresh_invalid_job").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connectionString).Options;
        await using (var setup = new MediaDockDbContext(options))
        {
            await setup.Database.MigrateAsync();
        }

        using var factory = new BackgroundJobsApiFactory(
            connectionString,
            imdbSnapshot: Encoding.UTF8.GetBytes("not a gzip snapshot"));
        using var client = factory.CreateClient();
        using var response = await client.PostAsync("/api/background-jobs/imdb-rating-refresh", null);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<BackgroundJobAcceptedResponse>();
        BackgroundJobResponse? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completed = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{accepted!.Id}");
            if (completed?.Status is "succeeded" or "failed") break;
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.Equal("failed", completed?.Status);
        Assert.Equal("invalid_dataset", completed?.ErrorCode);
        Assert.Equal("invalid_snapshot", completed!.ResultSummary!.Value.GetProperty("failureType").GetString());
        Assert.Contains("gzip", completed.ResultSummary.Value.GetProperty("error").GetString());
    }

    [Fact]
    public async Task ApiHostedDispatcherCompletesManualScanAndAssociatesScanRun()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_background_scan_execution_test").Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using (var db = new MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
            await ConfigureSettingsAsync(db, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        using var factory = new BackgroundJobsApiFactory(connectionString);
        using var client = factory.CreateClient();
        using var acceptedResponse = await client.PostAsync("/api/background-jobs/scans", content: null);
        Assert.Equal(HttpStatusCode.Accepted, acceptedResponse.StatusCode);
        var accepted = await acceptedResponse.Content.ReadFromJsonAsync<BackgroundJobAcceptedResponse>();
        Assert.NotNull(accepted);

        BackgroundJobResponse? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completed = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{accepted.Id}");
            if (completed?.Status is "succeeded" or "partial" or "failed")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.NotNull(completed);
        Assert.Equal("succeeded", completed.Status);
        Assert.NotNull(completed.ScanRunId);
        await using var verificationDb = new MediaDockDbContext(options);
        var scanRun = await verificationDb.ScanRuns.SingleAsync(run => run.Id == completed.ScanRunId);
        Assert.Equal("succeeded", scanRun.Status);
        Assert.Equal("manual", scanRun.Trigger);
    }

    [Fact]
    public async Task ApiHostedDispatcherCachesScheduledRssFeedForCatalogPreview()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_scheduled_rss_preview_test").Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        var feedXml = "<rss version='2.0'><channel /></rss>";
        long jobId;
        await using (var db = new MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
            db.Sources.Add(new Source
            {
                StableKey = "scheduled-preview-movie",
                Name = "Movies",
                FeedType = "movie",
                Url = "https://feed.rutracker.cc/movies.atom",
                IsEnabled = true
            });
            await ConfigureSettingsAsync(db, DateTimeOffset.UtcNow);
            var job = new BackgroundJob
            {
                JobType = "rss_scan",
                Trigger = "schedule",
                Status = "queued",
                EnqueuedAt = DateTimeOffset.UtcNow,
                ScheduledSlotUtc = DateTimeOffset.UtcNow,
                CurrentStage = "queued"
            };
            db.BackgroundJobs.Add(job);
            await db.SaveChangesAsync();
            jobId = job.Id;
        }

        using var factory = new BackgroundJobsApiFactory(
            connectionString,
            rssFeedTransport: new StaticRssFeedTransport(Encoding.UTF8.GetBytes(feedXml)));
        using var client = factory.CreateClient();
        BackgroundJobResponse? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completed = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{jobId}");
            if (completed?.Status is "succeeded" or "partial" or "failed")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.NotNull(completed);
        Assert.Equal("succeeded", completed.Status);
        using var previewResponse = await client.GetAsync("/api/catalog/rss/movie");
        Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
        var preview = await previewResponse.Content.ReadFromJsonAsync<RssFeedPreviewResponse>();
        Assert.NotNull(preview);
        Assert.NotNull(preview.CachedAt);
        var feed = Assert.Single(preview.Feeds);
        Assert.Equal("https://feed.rutracker.cc/movies.atom", feed.SourceUrl);
        Assert.Equal(feedXml, feed.OriginalContent);
        Assert.Empty(feed.Items);
    }

    [Fact]
    public async Task FailedEntryRecheckJobReprocessesStoredParseLogPayload()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_failed_recheck_execution_test").Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using (var db = new MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
            var processedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
            var source = new Infrastructure.Persistence.Entities.Source
            {
                StableKey = "failed-recheck-source",
                Name = "Movies",
                FeedType = "movie",
                Url = "https://feed.rutracker.cc/success.atom"
            };
            db.Sources.Add(source);
            await ConfigureSettingsAsync(db, processedAt);
            await db.SaveChangesAsync();
            db.ParseLogs.Add(new Infrastructure.Persistence.Entities.ParseLog
            {
                SourceId = source.Id,
                SourceItemKey = "entry:stored-recheck-item",
                RawTitle = "The Matrix (1999) [1080p]",
                FeedName = source.Name,
                ParsedSuccessfully = false,
                OmdbStatus = "transport_error",
                Ignored = true,
                ErrorMessage = "transport_error",
                ProcessedAt = processedAt,
                RetryState = "retryable",
                AttemptCount = 1,
                FeedType = source.FeedType,
                SourcePublishedAt = processedAt,
                FeedEntryId = "stored-recheck-item",
                TorrentUrl = "https://rutracker.org/forum/viewtopic.php?t=191"
            });
            await db.SaveChangesAsync();
        }

        using var factory = new BackgroundJobsApiFactory(connectionString, new OmdbSuccessHandler());
        using var client = factory.CreateClient();
        using var acceptedResponse = await client.PostAsync("/api/background-jobs/recheck-failed", content: null);
        Assert.Equal(HttpStatusCode.Accepted, acceptedResponse.StatusCode);
        var accepted = await acceptedResponse.Content.ReadFromJsonAsync<BackgroundJobAcceptedResponse>();
        Assert.NotNull(accepted);

        BackgroundJobResponse? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completed = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{accepted.Id}");
            if (completed?.Status is "succeeded" or "partial" or "failed")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.NotNull(completed);
    Assert.True(completed.Status == "succeeded", $"{completed.ErrorCode}: {completed.ResultSummary?.GetRawText()}");
        Assert.NotNull(completed.ScanRunId);
        await using var verificationDb = new MediaDockDbContext(options);
        var occurrence = await verificationDb.TorrentReleases.SingleAsync();
        Assert.Equal("entry:stored-recheck-item", occurrence.SourceItemKey);
        Assert.Equal("stored-recheck-item", occurrence.FeedEntryId);
        Assert.Equal("https://rutracker.org/forum/viewtopic.php?t=191", occurrence.TorrentUrl);
        Assert.Equal("resolved", (await verificationDb.ParseLogs.OrderByDescending(log => log.Id).FirstAsync()).RetryState);
        Assert.Equal("succeeded", (await verificationDb.ScanRuns.SingleAsync()).Status);
    }

    [Fact]
    public async Task ApiHostedDispatcherExecutesQueuedOscarImportAndCleansUploadBytes()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_background_job_execution_test").Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using (var db = new MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        using var factory = new BackgroundJobsApiFactory(connectionString);
        using var client = factory.CreateClient();
        using var upload = new MultipartFormDataContent();
        var csv = new ByteArrayContent(Encoding.UTF8.GetBytes("""
            Ceremony,Year,Class,CanonicalCategory,Category,Film,FilmId,Name,Nominees,NomineeIds,Winner,Detail
            98,2025,Title,BEST PICTURE,BEST PICTURE,Queued Film,tt12345678,Producers,Producers,,True,
            """));
        csv.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        upload.Add(csv, "File", "queued-film.csv");
        upload.Add(new StringContent("1980"), "YearAfter");

        using var acceptedResponse = await PostMultipartWithAntiforgeryAsync(
            client,
            "/api/background-jobs/oscar-import",
            upload);
        Assert.Equal(HttpStatusCode.Accepted, acceptedResponse.StatusCode);
        var accepted = await acceptedResponse.Content.ReadFromJsonAsync<BackgroundJobAcceptedResponse>();
        Assert.NotNull(accepted);

        BackgroundJobResponse? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completed = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{accepted.Id}");
            if (completed?.Status is "succeeded" or "partial" or "failed")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.NotNull(completed);
        Assert.Equal("succeeded", completed.Status);
        Assert.Equal("queued-film.csv", completed.InputFileName);

        await using var verificationDb = new MediaDockDbContext(options);
        Assert.Equal(1, await verificationDb.OscarMovies.CountAsync());
        var storedJob = await verificationDb.BackgroundJobs.SingleAsync(job => job.Id == accepted.Id);
        Assert.Null(storedJob.InputBytes);
    }

    [Fact]
    public async Task ApiHostedDispatcherExecutesQueuedGoldenGlobeImportAndCleansUploadBytes()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_golden_globe_job_execution_test").Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using (var db = new MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        using var factory = new BackgroundJobsApiFactory(connectionString);
        using var client = factory.CreateClient();
        using var upload = new MultipartFormDataContent();
        var csv = new ByteArrayContent(Encoding.UTF8.GetBytes(
            "nominee_type,year,winner,award,title\nfilm,2025,true,Best Picture,Queued Golden Globe Film\n"));
        csv.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        upload.Add(csv, "File", "golden-globes.csv");
        upload.Add(new StringContent("1980"), "YearAfter");

        using var acceptedResponse = await PostMultipartWithAntiforgeryAsync(
            client,
            "/api/background-jobs/golden-globe-import",
            upload);
        Assert.Equal(HttpStatusCode.Accepted, acceptedResponse.StatusCode);
        var accepted = await acceptedResponse.Content.ReadFromJsonAsync<BackgroundJobAcceptedResponse>();
        Assert.NotNull(accepted);

        BackgroundJobResponse? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completed = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{accepted.Id}");
            if (completed?.Status is "succeeded" or "partial" or "failed")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.NotNull(completed);
        Assert.Equal("succeeded", completed.Status);
        Assert.Equal("golden-globes.csv", completed.InputFileName);

        await using var verificationDb = new MediaDockDbContext(options);
        var nomination = await verificationDb.GoldenGlobeNominations
            .Include(row => row.Award)
            .Include(row => row.GoldenGlobeTitle)
            .SingleAsync();
        Assert.Equal("Queued Golden Globe Film", nomination.GoldenGlobeTitle!.Title);
        Assert.Equal("Best Picture", nomination.Award.Name);
        var storedJob = await verificationDb.BackgroundJobs.SingleAsync(job => job.Id == accepted.Id);
        Assert.Null(storedJob.InputBytes);
    }

    [Fact]
    public async Task ApiHostedDispatcherImportsAndEnrichesAnImdbTsvDataset()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_imdb_title_import_execution_test").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using (var db = new MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
            await ConfigureSettingsAsync(db, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        var handler = new PersonalRatingsOmdbHandler();
        using var factory = new BackgroundJobsApiFactory(connectionString, handler);
        using var client = factory.CreateClient();
        using var upload = new MultipartFormDataContent();
        var tsv = string.Join(
            '\n',
            "tconst\taverageRating\tnumVotes\ttitleType\tprimaryTitle\tstartYear\tgenres",
            "tt1111111\t7.1\t60001\tmovie\tImported Film\t1999\tDrama");
        var tsvContent = new ByteArrayContent(Encoding.UTF8.GetBytes(tsv));
        tsvContent.Headers.ContentType = MediaTypeHeaderValue.Parse("text/tab-separated-values");
        upload.Add(tsvContent, "File", "title-ratings.tsv");

        using var acceptedResponse = await PostMultipartWithAntiforgeryAsync(
            client,
            "/api/background-jobs/imdb-title-import",
            upload);
        Assert.Equal(HttpStatusCode.Accepted, acceptedResponse.StatusCode);
        var accepted = await acceptedResponse.Content.ReadFromJsonAsync<BackgroundJobAcceptedResponse>();
        Assert.NotNull(accepted);

        BackgroundJobResponse? completedImport = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completedImport = await client.GetFromJsonAsync<BackgroundJobResponse>(
                $"/api/background-jobs/{accepted.Id}");
            if (completedImport?.Status is "succeeded" or "partial" or "failed")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.NotNull(completedImport);
        Assert.Equal("succeeded", completedImport.Status);
        Assert.Equal("title-ratings.tsv", completedImport.InputFileName);
        Assert.True(completedImport.ResultSummary.HasValue);
        var importSummary = completedImport.ResultSummary.Value.GetProperty("import");
        Assert.Equal(1, importSummary.GetProperty("RowsInserted").GetInt32());
        var enrichmentJobId = completedImport.ResultSummary.Value.GetProperty("enrichmentJobId").GetInt64();

        BackgroundJobResponse? completedEnrichment = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completedEnrichment = await client.GetFromJsonAsync<BackgroundJobResponse>(
                $"/api/background-jobs/{enrichmentJobId}");
            if (completedEnrichment?.Status is "succeeded" or "partial" or "failed")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.NotNull(completedEnrichment);
        Assert.Equal("succeeded", completedEnrichment.Status);
        Assert.Single(handler.RequestUris);
        Assert.Contains("&i=tt1111111", handler.RequestUris[0].Query);

        await using var verificationDb = new MediaDockDbContext(options);
        var title = await verificationDb.ImdbTitles.AsNoTracking()
            .SingleAsync(item => item.ImdbId == "tt1111111");
        Assert.Equal("enriched", title.MetadataStatus);
        Assert.Equal("Dispatcher Enriched Film", title.TitleText);
        Assert.Equal(8.7m, title.ImdbRating);
        Assert.Empty(await verificationDb.PersonalRatings.ToListAsync());
        Assert.Equal(1, (await verificationDb.OmdbDailyUsage.AsNoTracking().SingleAsync()).TotalRequests);
        var storedImport = await verificationDb.BackgroundJobs.AsNoTracking()
            .SingleAsync(job => job.Id == accepted.Id);
        Assert.Null(storedImport.InputBytes);
    }

    [Fact]
    public async Task ApiHostedDispatcherEnrichesOnlyTheQueuedOwnersRatedImdbTitles()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_personal_ratings_enrichment_execution_test").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        long ownerUserId;
        long otherUserId;
        var enqueuedAt = DateTimeOffset.UtcNow;
        await using (var db = new MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
            var owner = new Infrastructure.Persistence.Entities.User
            {
                NormalizedEmail = "enrichment-owner@example.com",
                GivenName = "Ratings",
                FamilyName = "Owner",
                Status = "active",
                Role = "user",
                CreatedAt = enqueuedAt,
                UpdatedAt = enqueuedAt
            };
            var otherUser = new Infrastructure.Persistence.Entities.User
            {
                NormalizedEmail = "other-enrichment-owner@example.com",
                GivenName = "Other",
                FamilyName = "Owner",
                Status = "active",
                Role = "user",
                CreatedAt = enqueuedAt,
                UpdatedAt = enqueuedAt
            };
            db.Users.AddRange(owner, otherUser);
            await db.SaveChangesAsync();
            ownerUserId = owner.Id;
            otherUserId = otherUser.Id;

            await ConfigureSettingsAsync(db, enqueuedAt);
            db.ImdbTitles.AddRange(
                new Infrastructure.Persistence.Entities.ImdbTitle
                {
                    ImdbId = "tt1111111",
                    MetadataStatus = "pending",
                    UpdatedAt = enqueuedAt
                },
                new Infrastructure.Persistence.Entities.ImdbTitle
                {
                    ImdbId = "tt2222222",
                    MetadataStatus = "pending",
                    UpdatedAt = enqueuedAt
                });
            db.PersonalRatings.Add(new Infrastructure.Persistence.Entities.PersonalRating
            {
                UserId = ownerUserId,
                ImdbId = "tt1111111",
                Rating = 8,
                UpdatedAt = enqueuedAt
            });
            db.PersonalRatings.Add(new Infrastructure.Persistence.Entities.PersonalRating
            {
                UserId = otherUserId,
                ImdbId = "tt2222222",
                Rating = 6,
                UpdatedAt = enqueuedAt
            });
            var job = new Infrastructure.Persistence.Entities.BackgroundJob
            {
                JobType = "imdb_title_enrichment",
                Trigger = "manual",
                Status = "queued",
                EnqueuedAt = enqueuedAt,
                OwnerUserId = ownerUserId,
                CurrentStage = "queued"
            };
            job.Events.Add(new Infrastructure.Persistence.Entities.BackgroundJobEvent
            {
                OccurredAt = enqueuedAt,
                Level = "information",
                EventCode = "job_queued",
                Message = "IMDb metadata enrichment queued."
            });
            db.BackgroundJobs.Add(job);
            await db.SaveChangesAsync();
        }

        var handler = new PersonalRatingsOmdbHandler();
        using var factory = new BackgroundJobsApiFactory(connectionString, handler);
        using var client = factory.CreateClient();
        BackgroundJobResponse? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completed = await client.GetFromJsonAsync<BackgroundJobResponse>("/api/background-jobs/1");
            if (completed?.Status is "succeeded" or "partial" or "failed")
            {
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.NotNull(completed);
        Assert.Equal("succeeded", completed.Status);
        Assert.Null(completed.ResultSummary);
        Assert.Single(handler.RequestUris);
        Assert.Contains("&i=tt1111111", handler.RequestUris[0].Query);
        Assert.DoesNotContain("&t=", handler.RequestUris[0].Query);
        Assert.DoesNotContain("&y=", handler.RequestUris[0].Query);

        await using var verificationDb = new MediaDockDbContext(options);
        var title = await verificationDb.ImdbTitles.AsNoTracking()
            .SingleAsync(item => item.ImdbId == "tt1111111");
        Assert.Equal("enriched", title.MetadataStatus);
        Assert.Equal(1, title.EnrichmentAttemptCount);
        Assert.Equal("Dispatcher Enriched Film", title.TitleText);
        Assert.Equal(8.7m, title.ImdbRating);
        Assert.Null(title.NextEnrichmentAttemptAt);
        Assert.Equal(8, (await verificationDb.PersonalRatings.AsNoTracking()
            .SingleAsync(rating => rating.UserId == ownerUserId)).Rating);
        var usage = await verificationDb.OmdbDailyUsage.AsNoTracking().SingleAsync();
        Assert.Equal(1, usage.TotalRequests);
        Assert.Equal(0, usage.OscarRequests);
        var cached = await verificationDb.MetadataCache.AsNoTracking().SingleAsync();
        Assert.Equal("tt1111111", cached.LookupIdentity);
        Assert.Equal("found", cached.Status);
        var unrelatedTitle = await verificationDb.ImdbTitles.AsNoTracking()
            .SingleAsync(item => item.ImdbId == "tt2222222");
        Assert.Equal("pending", unrelatedTitle.MetadataStatus);
        Assert.Equal(0, unrelatedTitle.EnrichmentAttemptCount);
        var events = await verificationDb.BackgroundJobEvents.AsNoTracking()
            .Where(jobEvent => jobEvent.JobId == 1)
            .ToListAsync();
        Assert.All(events, jobEvent => Assert.DoesNotContain("tt1111111", jobEvent.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ApiHostedDispatcherRefreshesManualGoldenGlobeLinkByExactImdbId()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_golden_globe_manual_refresh_execution_test").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connectionString).Options;
        await using (var db = new MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
            await ConfigureSettingsAsync(db, DateTimeOffset.UtcNow);
            var goldenGlobeTitle = new Infrastructure.Persistence.Entities.GoldenGlobeTitle
            {
                Title = "Manual Refresh Film",
                Year = 2025,
                NomineeType = "movie"
            };
            db.GoldenGlobeNominations.Add(new Infrastructure.Persistence.Entities.GoldenGlobeNomination
            {
                ImportKey = "manual-refresh-film",
                GoldenGlobeTitle = goldenGlobeTitle,
                Award = new Infrastructure.Persistence.Entities.GoldenGlobeAward { Name = "Manual Refresh Award" }
            });
            await db.SaveChangesAsync();
        }

        var handler = new ManualGoldenGlobeOmdbHandler();
        using var factory = new BackgroundJobsApiFactory(connectionString, handler);
        using var client = factory.CreateClient();
        using var acceptedResponse = await client.PutAsJsonAsync("/api/golden-globes/imdb-link", new
        {
            filmId = "2025:movie:Manual Refresh Film",
            imdbId = "TT12345678"
        });
        Assert.Equal(HttpStatusCode.OK, acceptedResponse.StatusCode);
        var accepted = await acceptedResponse.Content.ReadFromJsonAsync<GoldenGlobeImdbLinkResponse>();
        Assert.NotNull(accepted?.RefreshJob);

        BackgroundJobResponse? completed = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            completed = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{accepted.RefreshJob.Id}");
            if (completed?.Status is "succeeded" or "partial" or "failed") break;
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.NotNull(completed);
        Assert.Equal("succeeded", completed.Status);
        Assert.Contains("&i=tt12345678", Assert.Single(handler.RequestUris).Query);
        Assert.DoesNotContain("&t=", handler.RequestUris[0].Query);

        await using var verificationDb = new MediaDockDbContext(options);
        var title = await verificationDb.GoldenGlobeTitles.SingleAsync();
        Assert.Equal("tt12345678", title.ImdbId);
        Assert.True(title.IsImdbIdManual);
        Assert.Equal("enriched", title.EnrichmentStatus);
        var cached = await verificationDb.MetadataCache.SingleAsync();
        Assert.Equal("tt12345678", cached.LookupIdentity);
        Assert.Equal("movie", cached.SourceType);
        var usage = await verificationDb.OmdbDailyUsage.SingleAsync();
        Assert.Equal(1, usage.TotalRequests);
        Assert.Equal(0, usage.OscarRequests);

        var catalog = await client.GetFromJsonAsync<PageResponse<GoldenGlobeFilmResponse>>("/api/golden-globes?pageSize=100");
        var film = Assert.Single(catalog!.Items);
        Assert.True(film.IsImdbIdManual);
        Assert.Equal("tt12345678", film.ImdbId);
        Assert.Equal(8.7m, film.ImdbRating);
    }

    private static async Task ConfigureSettingsAsync(MediaDockDbContext db, DateTimeOffset updatedAt)
    {
        var settings = await db.Settings.SingleAsync();
        settings.OmdbApiKey = "synthetic-test-key";
        settings.OmdbDailyRequestLimit = 10;
        settings.UpdatedAt = updatedAt;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class BackgroundJobsApiFactory(
        string connectionString,
        HttpMessageHandler? messageHandler = null,
        IRssFeedTransport? rssFeedTransport = null,
        TimeProvider? timeProvider = null,
        byte[]? imdbSnapshot = null,
        (byte[] Ratings, byte[] Basics)? imdbDatasetSnapshots = null,
        string? stagingDirectory = null,
        IEpgSource? epgSource = null) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:MediaDock"] = connectionString,
                    ["BackgroundJobs:ImdbDatasetStagingDirectory"] = stagingDirectory
                }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEpgSource>();
                services.AddSingleton<IEpgSource>(epgSource ?? new EpgOfflineSource());
                if (stagingDirectory is not null)
                {
                    services.RemoveAll<ImdbDatasetSnapshotOptions>();
                    services.AddSingleton(new ImdbDatasetSnapshotOptions(stagingDirectory));
                }
                if (imdbSnapshot is not null)
                {
                    services.AddHttpClient<ImdbRatingRefreshService>()
                        .ConfigurePrimaryHttpMessageHandler(() => new ImdbSnapshotHandler(imdbSnapshot));
                }
                if (imdbDatasetSnapshots is { } snapshots)
                {
                    services.AddHttpClient<ImdbDatasetSnapshotService>()
                        .ConfigurePrimaryHttpMessageHandler(() => new ImdbDatasetSnapshotHandler(snapshots.Ratings, snapshots.Basics));
                }
                if (messageHandler is not null)
                {
                    services.RemoveAll<HttpClient>();
                    services.AddSingleton(new HttpClient(messageHandler) { Timeout = Timeout.InfiniteTimeSpan });
                }

                if (rssFeedTransport is not null)
                {
                    services.RemoveAll<IRssFeedTransport>();
                    services.AddScoped(_ => rssFeedTransport);
                }

                if (timeProvider is not null)
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton(timeProvider);
                }
            });
        }
    }

    private sealed class ImdbSnapshotHandler(byte[] snapshot) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(snapshot) });
    }

    private static byte[] CompressSnapshot(string contents)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
        using (var writer = new StreamWriter(gzip, new UTF8Encoding(false)))
            writer.Write(contents);
        return output.ToArray();
    }

    private sealed class ImdbDatasetSnapshotHandler(byte[] ratings, byte[] basics) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(request.RequestUri!.AbsolutePath.EndsWith("title.ratings.tsv.gz", StringComparison.Ordinal) ? ratings : basics)
            });
    }

    private sealed class OmdbRecoveryHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"Response":"True","Title":"Quota Recovery Probe","Year":"2026","imdbID":"tt16311594","Type":"movie","imdbRating":"7.0","imdbVotes":"100","Metascore":"70","Genre":"Drama","Country":"USA"}
                    """, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class StaticRssFeedTransport(byte[] body) : IRssFeedTransport
    {
        public Task<byte[]> FetchAsync(string url, CancellationToken cancellationToken = default) =>
            Task.FromResult(body);
    }

    private sealed class OmdbSuccessHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"Response":"True","Title":"The Matrix","Year":"1999","imdbID":"tt0133093","Type":"movie","imdbRating":"8.7","imdbVotes":"1000","Metascore":"73","Genre":"Action, Sci-Fi","Country":"USA","Director":"Example Director","Plot":"Example plot","Poster":"N/A","Runtime":"136 min","Awards":"None","BoxOffice":"$1"}
                    """, Encoding.UTF8, "application/json")
            });
    }

    private sealed class ManualGoldenGlobeOmdbHandler : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"Response":"True","Title":"Manual Refresh Film","Year":"2024","imdbID":"tt12345678","Type":"movie","imdbRating":"8.7","imdbVotes":"1000","Metascore":"73","Genre":"Drama","Country":"USA","Director":"Example Director","Plot":"Example plot","Poster":"https://example.test/manual.jpg","Runtime":"100 min","Awards":"None","BoxOffice":"$1"}
                    """, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class PersonalRatingsOmdbHandler : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"Response":"True","Title":"Dispatcher Enriched Film","Year":"2024","imdbID":"tt1111111","Type":"movie","imdbRating":"8.7","imdbVotes":"1000","Metascore":"73","Genre":"Drama","Country":"USA","Director":"Example Director","Plot":"Example plot","Poster":"https://example.test/enriched.jpg","Runtime":"100 min","Awards":"None","BoxOffice":"$1"}
                    """, Encoding.UTF8, "application/json")
            });
        }
    }
}