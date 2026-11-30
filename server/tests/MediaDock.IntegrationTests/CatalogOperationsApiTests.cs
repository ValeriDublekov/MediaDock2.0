using System.Net;
using System.Net.Http.Json;
using MediaDock.Api.Administration;
using MediaDock.Api.Common;
using MediaDock.Api.Operations;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Api")]
public sealed class CatalogOperationsApiTests
{
    [Fact]
    public async Task RecoverySelectionRejectsSupersededResolvedAndNonSemanticFailures()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_recovery_selection_test");
        var db = host.Db;
        var source = new Source { StableKey = "selection-movie", Name = "Movies", FeedType = "movie", Url = "https://feed.rutracker.cc/test" };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        var now = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        ParseLog Failure(string key, string reason) => new()
        {
            SourceId = source.Id, SourceItemKey = key, RawTitle = "Example / Other (2001)", FeedName = "Movies",
            IgnoreReason = reason, ParsedSuccessfully = true, RetryState = "terminal", ProcessedAt = now, OmdbStatus = "confirmed_not_found",
            TorrentUrl = $"https://example.test/torrent/{key}", EventKind = "ingestion"
        };
        var eligible = Failure("eligible", "metadata_not_found");
        var eligibleAmbiguous = Failure("eligible-ambiguous", "ambiguous_title_match");
        var eligibleYear = Failure("eligible-year", "movie_release_year_mismatch");
        var superseded = Failure("superseded", "ambiguous_title_match");
        var resolved = Failure("resolved", "movie_release_year_mismatch");
        var linked = Failure("linked", "metadata_not_found");
        var linkedByUrl = Failure("linked-by-url", "metadata_not_found");
        linkedByUrl.TorrentUrl = "https://rutracker.org/forum/viewtopic.php?t=123";
        var excluded = Failure("excluded", "excluded_country");
        var feed = Failure("feed", "metadata_not_found");
        feed.EventKind = "feed";
        var badUrl = Failure("bad-url", "metadata_not_found");
        badUrl.TorrentUrl = "https://user:secret@example.com/";
        db.ParseLogs.AddRange(eligible, eligibleAmbiguous, eligibleYear, superseded, resolved, linked, linkedByUrl, excluded, feed, badUrl);
        await db.SaveChangesAsync();
        db.ParseLogs.Add(new ParseLog { SourceId = source.Id, SourceItemKey = "superseded", RawTitle = "Example", FeedName = "Movies", OmdbStatus = "found", RetryState = "resolved", ProcessedAt = now });
        db.RssItemStates.Add(new RssItemProcessingState { SourceId = source.Id, SourceItemKey = "resolved", Fingerprint = "fingerprint", Disposition = "resolved", UpdatedAt = now });
        db.ImdbTitles.Add(new ImdbTitle { ImdbId = "tt1234567", TitleText = "Example", MediaType = "movie", MetadataStatus = "enriched", UpdatedAt = now });
        db.TorrentReleases.Add(new TorrentRelease
        {
            SourceId = source.Id, SourceItemKey = "linked", TorrentUrl = "https://rutracker.org/forum/viewtopic.php?t=123",
            RawTitle = "Example", SourceFeedName = "Movies", FirstSeenAt = now, LastSeenAt = now,
            TorrentMovie = new TorrentMovie { TitleText = "Example", NormalizedTitle = "example", MediaType = "movie", ImdbId = "tt1234567", UpdatedAt = now }
        });
        await db.SaveChangesAsync();

        var selector = new PostgresRecoveryCandidateSelector(db);
        Assert.NotNull(await selector.GetAsync(eligible.Id));
        Assert.NotNull(await selector.GetAsync(eligibleAmbiguous.Id));
        Assert.NotNull(await selector.GetAsync(eligibleYear.Id));
        Assert.Null(await selector.GetAsync(superseded.Id));
        Assert.Null(await selector.GetAsync(resolved.Id));
        Assert.Null(await selector.GetAsync(linked.Id));
        Assert.Null(await selector.GetAsync(linkedByUrl.Id));
        Assert.Null(await selector.GetAsync(excluded.Id));
        Assert.Null(await selector.GetAsync(feed.Id));
        Assert.Null(await selector.GetAsync(badUrl.Id));
    }

    [Fact]
    public async Task ParseLogsAndScanRunsCanBeQueried()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_catalog_operations_api_test");
        var db = host.Db;
        var client = host.Client;
        var source = new Source
        {
            StableKey = "movies-main",
            Name = "Movies",
            FeedType = "movie",
            Url = "https://feed.rutracker.cc/movies.atom",
            IsEnabled = true
        };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        var seriesSource = new Source
        {
            StableKey = "series-main",
            Name = "Series",
            FeedType = "series_complete",
            Url = "https://feed.rutracker.cc/series.atom",
            IsEnabled = true
        };
        db.Sources.Add(seriesSource);
        await db.SaveChangesAsync();

        var firstSeen = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        db.ParseLogs.AddRange(
            new ParseLog
            {
                SourceId = source.Id,
                SourceItemKey = "matrix-1999",
                RawTitle = "The Matrix (1999)",
                FeedName = "Movies",
                ParsedSuccessfully = true,
                ParsedTitle = "The Matrix",
                ParsedYear = 1999,
                LookupTitles = ["The Matrix"],
                OmdbStatus = "found",
                Ignored = false,
                ProcessedAt = firstSeen,
                RetryState = "resolved"
            },
            new ParseLog
            {
                SourceId = source.Id,
                SourceItemKey = "bad-entry",
                TorrentUrl = "https://rutracker.org/forum/viewtopic.php?t=99",
                RawTitle = "Malformed entry",
                FeedName = "Movies",
                ParsedSuccessfully = false,
                OmdbStatus = "not_requested",
                Ignored = true,
                IgnoreReason = "malformed_entry",
                ProcessedAt = firstSeen.AddMinutes(1),
                RetryState = "terminal"
            },
            new ParseLog
            {
                SourceId = source.Id,
                SourceItemKey = "matchable-entry",
                RawTitle = "Example Film (2024)",
                FeedName = "Movies",
                ParsedSuccessfully = true,
                ParsedTitle = "Example Film",
                ParsedYear = 2024,
                LookupTitles = ["Example Film"],
                OmdbStatus = "confirmed_not_found",
                Ignored = false,
                ProcessedAt = firstSeen.AddMinutes(2),
                RetryState = "terminal",
                FeedType = source.FeedType,
                EventKind = "ingestion",
                TorrentUrl = "https://rutracker.org/forum/viewtopic.php?t=100"
            },
            new ParseLog
            {
                SourceId = source.Id,
                SourceItemKey = "superseded-entry",
                RawTitle = "Resolved Film (2024)",
                FeedName = "Movies",
                ParsedSuccessfully = true,
                ParsedTitle = "Resolved Film",
                ParsedYear = 2024,
                OmdbStatus = "confirmed_not_found",
                Ignored = true,
                IgnoreReason = "metadata_not_found",
                ProcessedAt = firstSeen.AddMinutes(5),
                RetryState = "terminal",
                AttemptCount = 1,
                FeedType = source.FeedType,
                EventKind = "ingestion",
                TorrentUrl = "https://rutracker.org/forum/viewtopic.php?t=101"
            },
            new ParseLog
            {
                SourceId = source.Id,
                SourceItemKey = "superseded-entry",
                RawTitle = "Resolved Film (2024)",
                FeedName = "Movies",
                ParsedSuccessfully = true,
                ParsedTitle = "Resolved Film",
                ParsedYear = 2024,
                LookupTitles = ["Resolved Film"],
                OmdbStatus = "found",
                Ignored = false,
                Decision = "manual_imdb_match",
                ProcessedAt = firstSeen.AddMinutes(6),
                RetryState = "resolved",
                AttemptCount = 2,
                FeedType = source.FeedType,
                EventKind = "manual_retry",
                TorrentUrl = "https://rutracker.org/forum/viewtopic.php?t=101"
            },
            new ParseLog
            {
                SourceId = source.Id,
                RawTitle = string.Empty,
                FeedName = "Movies",
                ParsedSuccessfully = false,
                OmdbStatus = "feed_error",
                Ignored = true,
                IgnoreReason = "feed_error",
                ProcessedAt = firstSeen.AddMinutes(3),
                RetryState = "retryable",
                FeedType = source.FeedType,
                EventKind = "feed"
            },
            new ParseLog
            {
                SourceId = seriesSource.Id,
                SourceItemKey = "series-entry",
                RawTitle = "Example Series",
                FeedName = "Series",
                ParsedSuccessfully = true,
                ParsedTitle = "Example Series",
                LookupTitles = ["Example Series"],
                OmdbStatus = "confirmed_not_found",
                Ignored = false,
                ProcessedAt = firstSeen.AddMinutes(4),
                RetryState = "terminal",
                FeedType = seriesSource.FeedType,
                EventKind = "ingestion"
            });
        db.ScanRuns.Add(new ScanRun
        {
            StartedAt = firstSeen,
            FinishedAt = firstSeen.AddMinutes(1),
            Status = "succeeded",
            Trigger = "local",
            FeedsProcessed = 1,
            EntriesSeen = 2
        });
        await db.SaveChangesAsync();

        using var logsResponse = await client.GetAsync("/api/parse-logs?page=1&pageSize=1&ignored=true");
        var logs = await logsResponse.Content.ReadFromJsonAsync<PageResponse<ParseLogResponse>>();
        Assert.NotNull(logs);
        Assert.Equal(1, logs.TotalCount);
        var failedLog = Assert.Single(logs.Items);
        Assert.Equal("bad-entry", failedLog.SourceItemKey);
        Assert.Equal("https://rutracker.org/forum/viewtopic.php?t=99", failedLog.TorrentUrl);

        using var resolvedLogsResponse = await client.GetAsync(
            "/api/parse-logs?page=1&pageSize=1&ignored=false&search=The%20Matrix");
        var resolvedLogs = await resolvedLogsResponse.Content.ReadFromJsonAsync<PageResponse<ParseLogResponse>>();
        Assert.NotNull(resolvedLogs);
        Assert.Equal(new[] { "The Matrix" }, Assert.Single(resolvedLogs.Items).LookupTitles);

        using var allLogsResponse = await client.GetAsync("/api/parse-logs?page=1&pageSize=10");
        var allLogs = await allLogsResponse.Content.ReadFromJsonAsync<PageResponse<ParseLogResponse>>();
        Assert.NotNull(allLogs);
        Assert.True(allLogs.Items.Single(log => log.SourceItemKey == "matchable-entry").CanRetryMatch);
        Assert.False(allLogs.Items.Single(log => log.SourceItemKey == "superseded-entry"
            && log.RetryState == "terminal").CanRetryMatch);
        Assert.False(allLogs.Items.Single(log => log.EventKind == "feed").CanRetryMatch);

        using var unresolvedMoviesResponse = await client.GetAsync(
            "/api/parse-logs?page=1&pageSize=10&unresolvedMoviesOnly=true");
        var unresolvedMovies = await unresolvedMoviesResponse.Content.ReadFromJsonAsync<PageResponse<ParseLogResponse>>();
        Assert.NotNull(unresolvedMovies);
        Assert.Equal(2, unresolvedMovies.TotalCount);
        Assert.Equal(
            new[] { "matchable-entry", "bad-entry" },
            unresolvedMovies.Items.Select(log => log.SourceItemKey));

        using var runsResponse = await client.GetAsync("/api/scan-runs?page=1&pageSize=10&status=succeeded");
        var runs = await runsResponse.Content.ReadFromJsonAsync<PageResponse<ScanRunResponse>>();
        Assert.NotNull(runs);
        Assert.Equal("succeeded", Assert.Single(runs.Items).Status);
    }

    [Fact]
    public async Task OldOperationalHistoryCanBeDeletedWithoutRemovingRecentOrActiveRecords()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_history_cleanup_api_test");
        var now = DateTimeOffset.UtcNow;
        var oldRun = new ScanRun
        {
            StartedAt = now.AddDays(-40),
            FinishedAt = now.AddDays(-40).AddMinutes(1),
            Status = "succeeded",
            Trigger = "manual"
        };
        var recentRun = new ScanRun
        {
            StartedAt = now.AddDays(-20),
            FinishedAt = now.AddDays(-20).AddMinutes(1),
            Status = "succeeded",
            Trigger = "manual"
        };
        var activeRun = new ScanRun
        {
            StartedAt = now.AddDays(-40),
            Status = "running",
            Trigger = "manual"
        };
        host.Db.ScanRuns.AddRange(oldRun, recentRun, activeRun);
        await host.Db.SaveChangesAsync();

        host.Db.ParseLogs.AddRange(
            new ParseLog
            {
                ScanRunId = oldRun.Id,
                RawTitle = "Old entry",
                FeedName = "Movies",
                OmdbStatus = "not_requested",
                ProcessedAt = now.AddDays(-40),
                RetryState = "terminal"
            },
            new ParseLog
            {
                ScanRunId = recentRun.Id,
                RawTitle = "Recent entry",
                FeedName = "Movies",
                OmdbStatus = "not_requested",
                ProcessedAt = now.AddDays(-20),
                RetryState = "terminal"
            },
            new ParseLog
            {
                ScanRunId = activeRun.Id,
                RawTitle = "Active scan entry",
                FeedName = "Movies",
                OmdbStatus = "not_requested",
                ProcessedAt = now.AddDays(-40),
                RetryState = "terminal"
            });
        var oldJob = new BackgroundJob
        {
            JobType = "rss_scan",
            Trigger = "manual",
            Status = "succeeded",
            EnqueuedAt = now.AddDays(-40),
            StartedAt = now.AddDays(-40),
            FinishedAt = now.AddDays(-40).AddMinutes(1),
            ScanRunId = oldRun.Id
        };
        host.Db.BackgroundJobs.Add(oldJob);
        await host.Db.SaveChangesAsync();

        using var response = await host.Client.DeleteAsync("/api/operation-history?olderThanDays=30");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<OperationalHistoryCleanupResponse>();
        Assert.NotNull(result);
        Assert.Equal(30, result.OlderThanDays);
        Assert.Equal(1, result.DeletedScanRuns);
        Assert.Equal(1, result.DeletedParseLogs);
        Assert.False(await host.Db.ScanRuns.AnyAsync(run => run.Id == oldRun.Id));
        Assert.True(await host.Db.ScanRuns.AnyAsync(run => run.Id == recentRun.Id));
        Assert.True(await host.Db.ScanRuns.AnyAsync(run => run.Id == activeRun.Id));
        Assert.Equal(
            new[] { "Active scan entry", "Recent entry" },
            await host.Db.ParseLogs.OrderBy(log => log.RawTitle).Select(log => log.RawTitle).ToArrayAsync());
        Assert.Null(await host.Db.BackgroundJobs.AsNoTracking()
            .Where(job => job.Id == oldJob.Id)
            .Select(job => job.ScanRunId)
            .SingleAsync());
    }

    [Fact]
    public async Task OperationalHistoryCleanupRejectsInvalidRetentionPeriods()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_history_cleanup_validation_api_test");

        using var response = await host.Client.DeleteAsync("/api/operation-history?olderThanDays=0");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MovieTablesDashboardReturnsAggregateCountsAndValidMetadataStatuses()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_movie_tables_dashboard_api_test");
        var now = new DateTimeOffset(2026, 10, 26, 0, 0, 0, TimeSpan.Zero);
        host.Db.ImdbTitles.AddRange(
            new ImdbTitle
            {
                ImdbId = "tt70000001",
                MediaType = "movie",
                MetadataStatus = "temporary_error",
                UpdatedAt = now
            },
            new ImdbTitle
            {
                ImdbId = "tt70000002",
                MediaType = "series",
                MetadataStatus = "enriched",
                UpdatedAt = now
            },
            new ImdbTitle
            {
                ImdbId = "tt70000003",
                MediaType = "movie",
                MetadataStatus = "not_found",
                UpdatedAt = now
            });

        var goldenGlobeTitle = new GoldenGlobeTitle
        {
            Title = "Dashboard Golden Globe Film",
            Year = 2025,
            NomineeType = "movie",
            ImdbId = "tt70000002",
            EnrichmentStatus = "enriched"
        };
        var goldenGlobeAward = new GoldenGlobeAward { Name = "Dashboard Test Award" };
        host.Db.GoldenGlobeTitles.Add(goldenGlobeTitle);
        host.Db.GoldenGlobeAwards.Add(goldenGlobeAward);
        host.Db.GoldenGlobeNominations.Add(new GoldenGlobeNomination
        {
            ImportKey = "dashboard-golden-globe-nomination",
            Winner = true,
            Award = goldenGlobeAward,
            GoldenGlobeTitle = goldenGlobeTitle
        });

        var oscarMovie = new OscarMovie
        {
            StableKey = "dashboard-oscar-film",
            FilmTitle = "Dashboard Oscar Film",
            NormalizedTitle = "dashboard oscar film",
            FilmYear = 2025,
            ImdbId = "tt70000002",
            EnrichmentStatus = "not_found",
            ImportedAt = now,
            UpdatedAt = now
        };
        host.Db.OscarMovies.Add(oscarMovie);
        host.Db.OscarNominations.Add(new OscarNomination
        {
            ImportKey = "dashboard-oscar-nomination",
            OscarMovie = oscarMovie,
            Ceremony = 97,
            Class = "feature film",
            CanonicalCategory = "BEST PICTURE",
            Category = "Best Picture",
            Name = "Dashboard Oscar Film",
            Nominees = "Dashboard Oscar Film",
            NomineeIds = string.Empty,
            Detail = string.Empty,
            IsWinner = true,
            ImportedAt = now,
            UpdatedAt = now
        });
        await host.Db.SaveChangesAsync();

        using var response = await host.Client.GetAsync("/api/admin/movie-tables-dashboard");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dashboard = await response.Content.ReadFromJsonAsync<MovieTablesDashboardResponse>();
        Assert.NotNull(dashboard);
        Assert.Equal(3, dashboard.Imdb.TotalCount);
        Assert.Equal(2, dashboard.Imdb.ByMediaType["movie"]);
        Assert.Equal(1, dashboard.Imdb.ByMediaType["series"]);
        Assert.Equal(1, dashboard.Imdb.EnrichedCount);
        Assert.Equal(1, dashboard.Imdb.NotFoundCount);
        Assert.Equal(1, dashboard.Imdb.TemporaryErrorCount);
        Assert.Equal(2, dashboard.Imdb.FailedCount);
        Assert.Equal(1, dashboard.Imdb.ByMetadataStatus["not_found"]);
        Assert.Equal(1, dashboard.Imdb.ByMetadataStatus["temporary_error"]);
        Assert.Equal(1, dashboard.GoldenGlobes.TotalCount);
        Assert.Equal(1, dashboard.GoldenGlobes.WithImdbLinkCount);
        Assert.Equal(1, dashboard.GoldenGlobes.TotalNominationsCount);
        Assert.Equal(1, dashboard.Oscar.TotalCount);
        Assert.Equal(1, dashboard.Oscar.ByEnrichmentStatus["not_found"]);
        Assert.Equal(1, dashboard.Oscar.WithImdbLinkCount);
        Assert.Equal(1, dashboard.Oscar.TotalNominationsCount);
    }
}