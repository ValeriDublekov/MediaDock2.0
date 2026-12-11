using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MediaDock.Api.BackgroundJobs;
using MediaDock.Api.Catalog;
using MediaDock.Api.Sources;
using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Api")]
public sealed class RecoveryPilotApiTests
{
    [Theory]
    [InlineData("success")]
    [InlineData("gemini_error")]
    [InlineData("omdb_error")]
    [InlineData("gemini_quota")]
    public async Task ConfiguredProvidersUseBoundedOfflineTransportsAndRequireConfirmation(string scenario)
    {
        var geminiCalls = 0;
        var omdbCalls = 0;
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_recovery_live_composition_test",
            new Dictionary<string, string?> { ["RecoveryPilot:LiveEnabled"] = "true", ["RecoveryPilot:GeminiModel"] = "gemini-test" },
            configureServices: services =>
            {
                services.RemoveAll<HttpClient>();
                services.AddSingleton(new HttpClient(new RecoveryHandler(async request =>
                {
                    Assert.Equal("www.omdbapi.com", request.RequestUri!.Host);
                    Interlocked.Increment(ref omdbCalls);
                    if (scenario == "omdb_error") return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    return await Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"Response":"True","Title":"Hidden Garden","Year":"2001","imdbID":"tt1234567","Type":"movie"}""")
                    });
                })));
                services.RemoveAll<Func<PostgresGeminiQuotaLimiter, TimeProvider, string, string, GeminiQuotaLimits, GeminiRecoveryRecommendationAdapter>>();
                services.AddSingleton<Func<PostgresGeminiQuotaLimiter, TimeProvider, string, string, GeminiQuotaLimits, GeminiRecoveryRecommendationAdapter>>(
                    _ => (limiter, clock, model, key, limits) => new GeminiRecoveryRecommendationAdapter(limiter, clock,
                        new RecoveryHandler(async request =>
                        {
                            Assert.Equal("generativelanguage.googleapis.com", request.RequestUri!.Host);
                            Interlocked.Increment(ref geminiCalls);
                            var body = await request.Content!.ReadAsStringAsync();
                            Assert.DoesNotContain("example.test", body);
                            using var requestBody = JsonDocument.Parse(body);
                            using var requestData = JsonDocument.Parse(requestBody.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!);
                            var item = requestData.RootElement.GetProperty("items")[0];
                            Assert.Equal("Квазимодо, душа Парижа / Quasimodo, l'âme de Paris (Жан-Франсуа Рише / Jean-François Richet) [2026, Франция, драма, WEB-DL 1080p]", item.GetProperty("releaseContext").GetString());
                            Assert.Equal("Quasimodo, l'âme de Paris", item.GetProperty("aliases")[1].GetString());
                            Assert.Contains(item.GetProperty("tried").EnumerateArray(), query => query.GetProperty("title").GetString() == "Quasimodo, l'âme de Paris");
                            if (scenario == "gemini_error") return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                            var result = """{"items":[{"id":"group","queries":[{"title":"Hidden Garden","year":2001}],"reason":"alias"}]}""";
                            var envelope = JsonSerializer.Serialize(new { candidates = new[] { new { finishReason = "STOP", content = new { parts = new[] { new { text = result } } } } }, diagnostic = "fixture-gemini-key fixture-omdb-key" });
                            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope) };
                        }), true, model, key, limits));
            }, enableDispatcher: true);
        var db = host.Db;
        var source = new Source { StableKey = "live-test", Name = "Movies", FeedType = "movie", Url = "https://example.test/feed", IsEnabled = false };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        var log = new ParseLog { SourceId = source.Id, SourceItemKey = "item", RawTitle = "Квазимодо, душа Парижа / Quasimodo, l'âme de Paris (Жан-Франсуа Рише / Jean-François Richet) [2026, Франция, драма, WEB-DL 1080p] https://example.test/private",
            FeedName = "Movies", TorrentUrl = "https://example.test/torrent", ProcessedAt = DateTimeOffset.UtcNow, ParsedYear = 2026,
            LookupTitles = ["Квазимодо, душа Парижа", "Quasimodo, l'âme de Paris"], RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion" };
        db.ParseLogs.Add(log);
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await host.Client.PostAsync($"/api/parse-logs/{log.Id}/recovery", null)).StatusCode);
        Assert.Empty(await db.BackgroundJobs.AsNoTracking().Where(item => item.JobType == "rss_match_recovery").ToListAsync());
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest
        {
            ApiKey = "fixture-gemini-key", RequestsPerMinute = 10,
            InputTokensPerMinute = scenario == "gemini_quota" ? 10 : 100000, RequestsPerDay = 100
        })).StatusCode);
        await db.Settings.Where(item => item.Id == 1).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.OmdbApiKey, "fixture-omdb-key").SetProperty(item => item.OmdbDailyRequestLimit, 1000));
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync($"/api/parse-logs/{log.Id}/recovery", null)).StatusCode);
        var response = await WaitForCompletionAsync(host.Client, log.Id);
        Assert.Equal(scenario == "success" ? "proposal" : "needs_review", response.Status);
        if (scenario == "gemini_error") Assert.Contains("provider_error", response.Reason);
        if (scenario == "gemini_quota") Assert.Contains("input_exceeds_capacity", response.Reason);
        if (scenario == "omdb_error") Assert.Contains("OMDb recovery error: http_error", response.Reason);
        Assert.Equal(scenario == "gemini_quota", response.CanRetry);
        Assert.Equal(scenario == "gemini_quota" ? 0 : 1, geminiCalls);
        if (scenario == "gemini_quota")
        {
            var retry = await host.Client.PostAsync($"/api/parse-logs/{log.Id}/recovery/retry", null);
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            var retried = await WaitForCompletionAsync(host.Client, log.Id);
            Assert.Equal("needs_review", retried.Status);
            Assert.Equal(0, geminiCalls);
        }
        else if (scenario != "success")
        {
            Assert.Equal(HttpStatusCode.Conflict, (await host.Client.PostAsync($"/api/parse-logs/{log.Id}/recovery/retry", null)).StatusCode);
        }
        Assert.Equal(scenario is "success" or "omdb_error" ? 1 : 0, omdbCalls);
        Assert.Equal(scenario == "gemini_quota" ? 0 : 1, await db.GeminiQuotaReservations.AsNoTracking().CountAsync());
        Assert.Equal("v2", await db.RecoveryAiDecisions.AsNoTracking().Select(item => item.ContractVersion).SingleAsync());
        var diagnostics = await db.BackgroundJobEvents.AsNoTracking().Where(item => item.JobId == response.JobId && item.EventCode == "recovery_diagnostic").ToListAsync();
        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, item => { Assert.DoesNotContain("fixture-gemini-key", item.DataJson); Assert.DoesNotContain("fixture-omdb-key", item.DataJson); });
        if (scenario == "success")
        {
            Assert.Contains(diagnostics, item => item.Message.StartsWith("Gemini request"));
            Assert.Contains(diagnostics, item => item.Message.StartsWith("Gemini response"));
            Assert.Contains(diagnostics, item => item.Message == "OMDb request");
            Assert.Contains(diagnostics, item => item.Message == "Metadata result");
        }
        Assert.Equal(scenario is "success" or "omdb_error" ? 1 : 0, await db.RecoveryOmdbAttemptCounts.AsNoTracking().SumAsync(item => item.Attempts));
        Assert.Empty(await db.TorrentReleases.AsNoTracking().ToListAsync());
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync($"/api/parse-logs/{log.Id}/recovery", null)).StatusCode);
        Assert.Equal(scenario == "gemini_quota" ? 0 : 1, geminiCalls);
        if (scenario == "success")
        {
            Assert.Equal("tt1234567", response.Candidate!.ImdbId);
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync($"/api/parse-logs/{log.Id}/imdb-match",
                new ApplyImdbCandidateRequest(response.Candidate.ImdbId!, response.OperationId))).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await host.Client.PostAsJsonAsync($"/api/parse-logs/{log.Id}/imdb-match",
                new ApplyImdbCandidateRequest(response.Candidate.ImdbId!, response.OperationId))).StatusCode);
        }
    }

    private sealed class RecoveryHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }

    [Fact]
    public async Task FixtureJobProposalSurvivesReloadAndRequiresManualConfirmation()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_recovery_pilot_api_test",
            new Dictionary<string, string?> { ["RecoveryPilot:FixtureEnabled"] = "true" }, enableDispatcher: true);
        var db = host.Db;
        var now = DateTimeOffset.UtcNow;
        var source = new Source { StableKey = "pilot", Name = "Movies", FeedType = "movie", Url = "https://example.test/feed", IsEnabled = false };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        var log = new ParseLog { SourceId = source.Id, SourceItemKey = "pilot-item", RawTitle = "First Name / Second Name [2001]",
            FeedName = "Movies", TorrentUrl = "https://example.test/torrent", ProcessedAt = now, ParsedYear = 2001,
            ParsedTitle = "First Name", ParsedSuccessfully = true, Ignored = true, FeedType = "movie",
            LookupTitles = ["First Name", "Second Name"], RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion" };
        db.ParseLogs.Add(log);
        await db.SaveChangesAsync();

        var initial = await host.Client.GetFromJsonAsync<RecoveryPilotResponse>($"/api/parse-logs/{log.Id}/recovery");
        Assert.Equal("eligible", initial!.Status);
        var first = await host.Client.PostAsync($"/api/parse-logs/{log.Id}/recovery", null);
        var second = await host.Client.PostAsync($"/api/parse-logs/{log.Id}/recovery", null);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var queued = await first.Content.ReadFromJsonAsync<RecoveryPilotResponse>();
        var duplicate = await second.Content.ReadFromJsonAsync<RecoveryPilotResponse>();
        Assert.Equal(queued!.OperationId, duplicate!.OperationId);
        Assert.Equal(queued.JobId, duplicate.JobId);
        var proposal = await WaitForCompletionAsync(host.Client, log.Id);
        Assert.Equal("proposal", proposal.Status);
        Assert.Equal("Hidden Garden", proposal.Query);
        Assert.Equal("tt1234567", proposal.Candidate!.ImdbId);
        Assert.Empty(await db.TorrentReleases.AsNoTracking().ToListAsync());
        var reloaded = await host.Client.GetFromJsonAsync<RecoveryPilotResponse>($"/api/parse-logs/{log.Id}/recovery");
        Assert.Equal(proposal, reloaded);
        var applied = await host.Client.PostAsJsonAsync($"/api/parse-logs/{log.Id}/imdb-match",
            new ApplyImdbCandidateRequest(proposal.Candidate.ImdbId!, proposal.OperationId));
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        Assert.Equal("tt1234567", await db.TorrentMovies.AsNoTracking().Select(item => item.ImdbId).SingleAsync());
        Assert.Equal("resolved", await db.ParseLogs.AsNoTracking().Where(item => item.Id == log.Id).Select(item => item.RetryState).SingleAsync());
        var stale = await host.Client.PostAsJsonAsync($"/api/parse-logs/{log.Id}/imdb-match",
            new ApplyImdbCandidateRequest(proposal.Candidate.ImdbId!, proposal.OperationId));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(1, await db.BackgroundJobs.CountAsync(item => item.JobType == "rss_match_recovery"));
    }

    [Fact]
    public async Task MissingAndStaleFixtureResultsRemainUnresolved()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_recovery_pilot_stale_test",
            new Dictionary<string, string?> { ["RecoveryPilot:FixtureEnabled"] = "true" }, enableDispatcher: true);
        var db = host.Db;
        var now = DateTimeOffset.UtcNow;
        var source = new Source { StableKey = "pilot-stale", Name = "Movies", FeedType = "movie", Url = "https://example.test/feed", IsEnabled = false };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        var staleLog = new ParseLog { SourceId = source.Id, SourceItemKey = "stale", RawTitle = "First Name / Second Name [2001]",
            FeedName = "Movies", TorrentUrl = "https://example.test/stale", ProcessedAt = now, ParsedYear = 2001,
            LookupTitles = ["First Name", "Second Name"], RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion" };
        var missingLog = new ParseLog { SourceId = source.Id, SourceItemKey = "missing", RawTitle = "Unknown Work [2001]",
            FeedName = "Movies", TorrentUrl = "https://example.test/missing", ProcessedAt = now, ParsedYear = 2001,
            LookupTitles = ["Unknown Work"], RetryState = "terminal", IgnoreReason = "metadata_not_found",
            OmdbStatus = "confirmed_not_found", EventKind = "ingestion" };
        db.ParseLogs.AddRange(staleLog, missingLog);
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync($"/api/parse-logs/{staleLog.Id}/recovery", null)).StatusCode);
        var proposal = await WaitForCompletionAsync(host.Client, staleLog.Id);
        Assert.Equal("proposal", proposal.Status);
        db.RssItemStates.Add(new RssItemProcessingState { SourceId = source.Id, SourceItemKey = "stale", Fingerprint = "manual",
            Disposition = "resolved", UpdatedAt = now });
        await db.SaveChangesAsync();
        var staleResponse = await host.Client.GetFromJsonAsync<RecoveryPilotResponse>($"/api/parse-logs/{staleLog.Id}/recovery");
        Assert.Equal("unavailable", staleResponse!.Status);
        Assert.Equal(proposal.JobId, staleResponse.JobId);
        var stale = await host.Client.PostAsJsonAsync($"/api/parse-logs/{staleLog.Id}/imdb-match",
            new ApplyImdbCandidateRequest(proposal.Candidate!.ImdbId!, proposal.OperationId));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync($"/api/parse-logs/{missingLog.Id}/recovery", null)).StatusCode);
        Assert.Equal("needs_review", (await WaitForCompletionAsync(host.Client, missingLog.Id)).Status);
        Assert.Empty(await db.TorrentReleases.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task FixtureModeIsDisabledByDefault()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_recovery_pilot_disabled_test");
        Assert.Equal("unavailable", (await host.Client.GetFromJsonAsync<RecoveryPilotResponse>("/api/parse-logs/1/recovery"))!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await host.Client.PostAsync("/api/parse-logs/1/recovery", null)).StatusCode);
        Assert.Empty(await host.Db.BackgroundJobs.AsNoTracking().Where(item => item.JobType == "rss_match_recovery").ToListAsync());
    }

    [Fact]
    public async Task FixtureModeRejectsNonPilotDatabase()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_recovery_wrong_database_test",
            new Dictionary<string, string?> { ["RecoveryPilot:FixtureEnabled"] = "true" });
        Assert.Equal("unavailable", (await host.Client.GetFromJsonAsync<RecoveryPilotResponse>("/api/parse-logs/1/recovery"))!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await host.Client.PostAsync("/api/parse-logs/1/recovery", null)).StatusCode);
    }

    private static async Task<RecoveryPilotResponse> WaitForCompletionAsync(HttpClient client, long logId)
    {
        RecoveryPilotResponse? response = null;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            response = await client.GetFromJsonAsync<RecoveryPilotResponse>($"/api/parse-logs/{logId}/recovery");
            if (response!.Status is not ("queued" or "running")) return response;
            await Task.Delay(500);
        }
        return response!;
    }
}