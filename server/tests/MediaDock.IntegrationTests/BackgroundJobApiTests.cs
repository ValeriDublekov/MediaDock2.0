using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using MediaDock.Api.BackgroundJobs;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using static MediaDock.IntegrationTests.GoogleAuthenticationApiTestSupport;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Api")]
public sealed class BackgroundJobApiTests
{
    [Fact]
    public async Task EpgRefreshRequestsReuseActiveJob()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_job_api").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDock.Infrastructure.Persistence.MediaDockDbContext>().UseNpgsql(connectionString).Options;
        await using (var db = new MediaDock.Infrastructure.Persistence.MediaDockDbContext(options)) { await db.Database.MigrateAsync(); }
        using var factory = new BackgroundJobsApiFactory(connectionString);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync("/api/background-jobs/epg-refresh/latest")).StatusCode);
        var first = await client.PostAsync("/api/background-jobs/epg-refresh", null);
        var second = await client.PostAsync("/api/background-jobs/epg-refresh", null);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        var firstJob = await first.Content.ReadFromJsonAsync<AcceptedJob>();
        var secondJob = await second.Content.ReadFromJsonAsync<AcceptedJob>();
        Assert.Equal(firstJob!.Id, secondJob!.Id);
        var latest = await client.GetFromJsonAsync<BackgroundJobResponse>("/api/background-jobs/epg-refresh/latest");
        Assert.Equal(firstJob.Id, latest!.Id);
        using var history = await client.GetAsync("/api/background-jobs/epg-refresh/history?page=1&pageSize=1");
        using var historyJson = JsonDocument.Parse(await history.Content.ReadAsStringAsync());
        Assert.Equal(1, historyJson.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/background-jobs/epg-refresh/history?page=0")).StatusCode);
    }

    [Fact]
    public async Task FailedEntryRecheckQueuesUnderTheRssScanLock()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_failed_recheck_api_test").Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDock.Infrastructure.Persistence.MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using (var db = new MediaDock.Infrastructure.Persistence.MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        using var factory = new BackgroundJobsApiFactory(connectionString);
        using var client = factory.CreateClient();

        using var response = await client.PostAsync("/api/background-jobs/recheck-failed", content: null);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedJob>();
        Assert.NotNull(accepted);

        using var duplicateResponse = await client.PostAsync("/api/background-jobs/recheck-failed", content: null);
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
        using var scanConflictResponse = await client.PostAsync("/api/background-jobs/scans", content: null);
        Assert.Equal(HttpStatusCode.Conflict, scanConflictResponse.StatusCode);

        await using var verificationDb = new MediaDock.Infrastructure.Persistence.MediaDockDbContext(options);
        var storedJob = await verificationDb.BackgroundJobs.AsNoTracking().SingleAsync(job => job.Id == accepted.Id);
        Assert.Equal("rss_scan", storedJob.JobType);
        Assert.Equal("failed_recheck", JsonDocument.Parse(storedJob.ResultSummary!).RootElement.GetProperty("operation").GetString());
    }

    [Fact]
    public async Task ScanQueueAndGoldenGlobeJobsPersistSafelyAndRejectDuplicates()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_background_jobs_api_test").Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDock.Infrastructure.Persistence.MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using (var db = new MediaDock.Infrastructure.Persistence.MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        using var factory = new BackgroundJobsApiFactory(connectionString);
        using var client = factory.CreateClient();

        using var queuedResponse = await client.PostAsync("/api/background-jobs/scans", content: null);
        Assert.Equal(HttpStatusCode.Accepted, queuedResponse.StatusCode);
        var queuedJob = await queuedResponse.Content.ReadFromJsonAsync<AcceptedJob>();
        Assert.NotNull(queuedJob);

        using var activeResponse = await client.GetAsync("/api/background-jobs/active");
        Assert.Equal(HttpStatusCode.OK, activeResponse.StatusCode);
        using var activeDocument = JsonDocument.Parse(await activeResponse.Content.ReadAsStringAsync());
        Assert.Equal(queuedJob.Id, activeDocument.RootElement.GetProperty("id").GetInt64());

        using var duplicateResponse = await client.PostAsync("/api/background-jobs/scans", content: null);
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
        using var conflictDocument = JsonDocument.Parse(await duplicateResponse.Content.ReadAsStringAsync());
        Assert.Equal(queuedJob.Id, conflictDocument.RootElement.GetProperty("activeJobId").GetInt64());

        using var eventsResponse = await client.GetAsync($"/api/background-jobs/{queuedJob.Id}/events?afterId=0&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, eventsResponse.StatusCode);
        using var eventsDocument = JsonDocument.Parse(await eventsResponse.Content.ReadAsStringAsync());
        Assert.Equal("job_queued", eventsDocument.RootElement.GetProperty("items")[0].GetProperty("eventCode").GetString());

        using var upload = new MultipartFormDataContent();
        var csv = new ByteArrayContent(Encoding.UTF8.GetBytes(
            "Ceremony,Year,Class,CanonicalCategory,Category,Film,FilmId,Name,Nominees,NomineeIds,Winner,Detail\n"));
        csv.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        upload.Add(csv, "File", "../WINNERS.CSV");
        upload.Add(new StringContent("1980"), "YearAfter");

        using var uploadResponse = await PostMultipartWithAntiforgeryAsync(
            client,
            "/api/background-jobs/oscar-import",
            upload);
        Assert.Equal(HttpStatusCode.Accepted, uploadResponse.StatusCode);
        var importJob = await uploadResponse.Content.ReadFromJsonAsync<AcceptedJob>();
        Assert.NotNull(importJob);

        using var goldenGlobeEnrichmentResponse = await client.PostAsync(
            "/api/background-jobs/golden-globe-enrichment",
            content: null);
        Assert.Equal(HttpStatusCode.Accepted, goldenGlobeEnrichmentResponse.StatusCode);
        var goldenGlobeEnrichmentJob = await goldenGlobeEnrichmentResponse.Content.ReadFromJsonAsync<AcceptedJob>();
        Assert.NotNull(goldenGlobeEnrichmentJob);
        using var duplicateGoldenGlobeEnrichmentResponse = await client.PostAsync(
            "/api/background-jobs/golden-globe-enrichment",
            content: null);
        Assert.Equal(HttpStatusCode.Conflict, duplicateGoldenGlobeEnrichmentResponse.StatusCode);

        using var goldenGlobeUpload = new MultipartFormDataContent();
        var goldenGlobeCsv = new ByteArrayContent(Encoding.UTF8.GetBytes(
            "nominee_type,year,winner,award,title\nfilm,2025,true,Best Picture,Queued Film\n"));
        goldenGlobeCsv.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        goldenGlobeUpload.Add(goldenGlobeCsv, "File", "../GLOBES.CSV");
        goldenGlobeUpload.Add(new StringContent("1980"), "YearAfter");
        using var goldenGlobeUploadResponse = await PostMultipartWithAntiforgeryAsync(
            client,
            "/api/background-jobs/golden-globe-import",
            goldenGlobeUpload);
        Assert.Equal(HttpStatusCode.Accepted, goldenGlobeUploadResponse.StatusCode);
        var goldenGlobeImportJob = await goldenGlobeUploadResponse.Content.ReadFromJsonAsync<AcceptedJob>();
        Assert.NotNull(goldenGlobeImportJob);

        await using var verificationDb = new MediaDock.Infrastructure.Persistence.MediaDockDbContext(options);
        var savedImport = await verificationDb.BackgroundJobs.AsNoTracking().SingleAsync(job => job.Id == importJob.Id);
        Assert.Equal("WINNERS.CSV", savedImport.InputFileName);
        Assert.Equal(Encoding.UTF8.GetByteCount(
            "Ceremony,Year,Class,CanonicalCategory,Category,Film,FilmId,Name,Nominees,NomineeIds,Winner,Detail\n"),
            savedImport.InputBytes!.Length);
        var savedGoldenGlobeImport = await verificationDb.BackgroundJobs.AsNoTracking()
            .SingleAsync(job => job.Id == goldenGlobeImportJob.Id);
        Assert.Equal("golden_globe_import", savedGoldenGlobeImport.JobType);
        Assert.Equal("GLOBES.CSV", savedGoldenGlobeImport.InputFileName);
        Assert.NotEmpty(savedGoldenGlobeImport.InputBytes!);
        var savedGoldenGlobeEnrichment = await verificationDb.BackgroundJobs.AsNoTracking()
            .SingleAsync(job => job.Id == goldenGlobeEnrichmentJob.Id);
        Assert.Equal("golden_globe_enrichment", savedGoldenGlobeEnrichment.JobType);
    }

    [Fact]
    public async Task ImdbRatingRefreshQueuesOnceAndReportsItsValidationStage()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_imdb_rating_refresh_api_test").Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDock.Infrastructure.Persistence.MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using (var db = new MediaDock.Infrastructure.Persistence.MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        using var factory = new BackgroundJobsApiFactory(connectionString);
        using var client = factory.CreateClient();

        using var response = await client.PostAsync("/api/background-jobs/imdb-rating-refresh", content: null);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedJob>();
        Assert.NotNull(accepted);

        using var duplicateResponse = await client.PostAsync("/api/background-jobs/imdb-rating-refresh", content: null);
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);

        await using var verificationDb = new MediaDock.Infrastructure.Persistence.MediaDockDbContext(options);
        var queuedJob = await verificationDb.BackgroundJobs.AsNoTracking().SingleAsync(job => job.Id == accepted.Id);
        Assert.Equal("imdb_rating_refresh", queuedJob.JobType);
        Assert.Null(queuedJob.InputBytes);
        var queuedEvent = await verificationDb.BackgroundJobEvents.AsNoTracking()
            .SingleAsync(jobEvent => jobEvent.JobId == accepted.Id);
        Assert.Contains("validated before any title is updated", queuedEvent.Message);

        using var latestResponse = await client.GetAsync("/api/background-jobs/imdb-rating-refresh/latest");
        Assert.Equal(accepted.Id, (await latestResponse.Content.ReadFromJsonAsync<BackgroundJobResponse>())!.Id);
        var completed = await verificationDb.BackgroundJobs.SingleAsync(job => job.Id == accepted.Id);
        completed.Status = "succeeded";
        completed.StartedAt = DateTimeOffset.UtcNow;
        completed.FinishedAt = completed.StartedAt;
        completed.CurrentStage = "succeeded";
        await verificationDb.SaveChangesAsync();
        using var completedResponse = await client.GetAsync("/api/background-jobs/imdb-rating-refresh/latest");
        Assert.Equal(accepted.Id, (await completedResponse.Content.ReadFromJsonAsync<BackgroundJobResponse>())!.Id);
        using var nextResponse = await client.PostAsync("/api/background-jobs/imdb-rating-refresh", content: null);
        Assert.Equal(HttpStatusCode.Accepted, nextResponse.StatusCode);
    }

    [Fact]
    public async Task ImdbDatasetImportValidatesAndPersistsRequestsAcrossModes()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_imdb_dataset_job_api").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDock.Infrastructure.Persistence.MediaDockDbContext>()
            .UseNpgsql(connectionString).Options;
        await using (var db = new MediaDock.Infrastructure.Persistence.MediaDockDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        using var factory = new BackgroundJobsApiFactory(connectionString);
        using var client = factory.CreateClient();
        const string route = "/api/background-jobs/imdb-dataset-import";
        using var emptyLatest = await client.GetAsync($"{route}/latest");
        Assert.Equal(HttpStatusCode.NoContent, emptyLatest.StatusCode);

        using var unprotected = new HttpRequestMessage(HttpMethod.Post, route)
        {
            Content = JsonContent.Create(new { fromYear = 1, toYear = 9999, minimumRating = 0, minimumVotes = 0, dryRun = true })
        };
        unprotected.Headers.Add("Cookie", "__Host-MediaDock.Session=invalid");
        using var unprotectedResponse = await client.SendAsync(unprotected);
        Assert.Equal(HttpStatusCode.BadRequest, unprotectedResponse.StatusCode);

        string[] invalidRequests =
        [
            "{}",
            """{"fromYear":0,"toYear":9999,"minimumRating":0,"minimumVotes":0,"dryRun":true}""",
            """{"fromYear":1,"toYear":10000,"minimumRating":0,"minimumVotes":0,"dryRun":true}""",
            """{"fromYear":2025,"toYear":2024,"minimumRating":0,"minimumVotes":0,"dryRun":true}""",
            """{"fromYear":1,"toYear":9999,"minimumRating":-0.1,"minimumVotes":0,"dryRun":true}""",
            """{"fromYear":1,"toYear":9999,"minimumRating":10.1,"minimumVotes":0,"dryRun":true}""",
            """{"fromYear":1,"toYear":9999,"minimumRating":0,"minimumVotes":-1,"dryRun":true}""",
            """{"fromYear":1,"toYear":9999,"minimumRating":0,"minimumVotes":1.5,"dryRun":true}""",
            """{"fromYear":1,"toYear":9999,"minimumRating":0,"minimumVotes":0}""",
            """{"fromYear":1.5,"toYear":9999,"minimumRating":0,"minimumVotes":0,"dryRun":true}"""
        ];
        foreach (var invalid in invalidRequests)
        {
            using var invalidResponse = await client.PostAsync(route, new StringContent(invalid, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        }

        var dryRun = new { fromYear = 1, toYear = 9999, minimumRating = 0m, minimumVotes = 0, dryRun = true };
        using var response = await client.PostAsJsonAsync(route, dryRun);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = (await response.Content.ReadFromJsonAsync<AcceptedJob>())!;
        using var duplicate = await client.PostAsJsonAsync(route,
            new { fromYear = 2024, toYear = 2024, minimumRating = 10m, minimumVotes = 20, dryRun = false });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var conflict = JsonDocument.Parse(await duplicate.Content.ReadAsStringAsync());
        Assert.Equal(accepted.Id, conflict.RootElement.GetProperty("activeJobId").GetInt64());

        var latest = await client.GetFromJsonAsync<BackgroundJobResponse>($"{route}/latest");
        Assert.Equal(accepted.Id, latest!.Id);
        Assert.True(latest.Input!.Value.GetProperty("dryRun").GetBoolean());
        Assert.Equal(1, latest.Input.Value.GetProperty("fromYear").GetInt32());
        Assert.Equal(9999, latest.Input.Value.GetProperty("toYear").GetInt32());
        Assert.Equal(0m, latest.Input.Value.GetProperty("minimumRating").GetDecimal());
        Assert.Equal(0, latest.Input.Value.GetProperty("minimumVotes").GetInt32());
        var events = await client.GetFromJsonAsync<BackgroundJobEventsResponse>($"/api/background-jobs/{accepted.Id}/events?afterId=0&pageSize=10");
        Assert.Contains(events!.Items, item => item.EventCode == "job_queued");

        await using (var db = new MediaDock.Infrastructure.Persistence.MediaDockDbContext(options))
        {
            var job = await db.BackgroundJobs.SingleAsync(item => item.Id == accepted.Id);
            job.Status = "succeeded";
            job.StartedAt = DateTimeOffset.UtcNow;
            job.FinishedAt = job.StartedAt;
            job.ResultSummary = """{"inserted":0}""";
            await db.SaveChangesAsync();
        }
        using var live = await client.PostAsJsonAsync(route,
            new { fromYear = 2024, toYear = 2024, minimumRating = 10m, minimumVotes = 20, dryRun = false });
        Assert.Equal(HttpStatusCode.Accepted, live.StatusCode);
        var liveJob = (await live.Content.ReadFromJsonAsync<AcceptedJob>())!;
        var history = await client.GetFromJsonAsync<BackgroundJobResponse>($"/api/background-jobs/{accepted.Id}");
        Assert.True(history!.Input!.Value.GetProperty("dryRun").GetBoolean());
        Assert.Equal(0, history.ResultSummary!.Value.GetProperty("inserted").GetInt32());
        latest = await client.GetFromJsonAsync<BackgroundJobResponse>($"{route}/latest");
        Assert.Equal(liveJob.Id, latest!.Id);
        Assert.False(latest.Input!.Value.GetProperty("dryRun").GetBoolean());

        await using var verification = new MediaDock.Infrastructure.Persistence.MediaDockDbContext(options);
        verification.BackgroundJobs.Add(new MediaDock.Infrastructure.Persistence.Entities.BackgroundJob
        {
            JobType = "imdb_dataset_import", Trigger = "manual", Status = "queued",
            EnqueuedAt = DateTimeOffset.UtcNow, InputJson = "{}"
        });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => verification.SaveChangesAsync());
        Assert.Equal("ux_background_jobs_active_imdb_dataset_import", Assert.IsType<PostgresException>(error.InnerException).ConstraintName);

        verification.ChangeTracker.Clear();
        var completedLive = await verification.BackgroundJobs.SingleAsync(item => item.Id == liveJob.Id);
        completedLive.Status = "succeeded";
        completedLive.StartedAt = DateTimeOffset.UtcNow;
        completedLive.FinishedAt = completedLive.StartedAt;
        await verification.SaveChangesAsync();

        var concurrent = await Task.WhenAll(Enumerable.Range(0, 4).Select(index => client.PostAsJsonAsync(route,
            new { fromYear = 2024, toYear = 2024, minimumRating = 10m, minimumVotes = 20, dryRun = index % 2 == 0 })));
        try
        {
            Assert.Single(concurrent, item => item.StatusCode == HttpStatusCode.Accepted);
            Assert.Equal(3, concurrent.Count(item => item.StatusCode == HttpStatusCode.Conflict));
            Assert.Equal(1, await verification.BackgroundJobs.CountAsync(item => item.JobType == "imdb_dataset_import"
                && (item.Status == "queued" || item.Status == "running")));
        }
        finally
        {
            foreach (var item in concurrent) item.Dispose();
        }
    }

    private sealed record AcceptedJob(long Id, string Status, string StatusUrl);

    private sealed class BackgroundJobsApiFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:MediaDock"] = connectionString
                }));
            builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
        }
    }
}
