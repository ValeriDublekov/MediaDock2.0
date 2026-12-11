using System.Globalization;
using System.Diagnostics;
using System.Text.Json;
using MediaDock.Application.GoldenGlobes;
using MediaDock.Application.Ingestion;
using MediaDock.Application.Metadata;
using MediaDock.Application.OscarAwards;
using MediaDock.Application.PersonalRatings;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.GoldenGlobes;
using MediaDock.Infrastructure.Epg;
using MediaDock.Infrastructure.Metadata;
using MediaDock.Infrastructure.OscarAwards;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace MediaDock.Api.BackgroundJobs;

internal interface IBackgroundJobServiceFactory<out TService> where TService : class
{
    TService GetRequired();
}

internal sealed class BackgroundJobServiceFactory<TService>(IServiceProvider services)
    : IBackgroundJobServiceFactory<TService> where TService : class
{
    public TService GetRequired() => services.GetRequiredService<TService>();
}

internal interface IBackgroundJobHandler
{
    Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken);
}

internal sealed record BackgroundJobExecutionResult(string Status, object? Summary = null, string? ErrorCode = null);

internal sealed class EpgRefreshBackgroundJobHandler(EpgRefreshService refresh, TimeProvider timeProvider,
    ILogger<EpgRefreshBackgroundJobHandler> logger) : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(BackgroundJobExecutionContext context, CancellationToken cancellationToken)
    {
        var traceId = ActivityTraceId.CreateRandom().ToString();
        logger.LogInformation("Starting EPG refresh job {JobId} with trace {TraceId}.", context.Job.Id, traceId);
        context.Job.Events.Add(new BackgroundJobEvent
        {
            OccurredAt = timeProvider.GetUtcNow(),
            Level = "information",
            EventCode = "epg_trace",
            Message = "EPG refresh trace created.",
            DataJson = JsonSerializer.Serialize(new { traceId })
        });
        await context.SetStageAsync("epg_download", "Downloading and validating the EPG snapshot.", cancellationToken);
        try
        {
            var download = await refresh.RefreshAsync(context.Job.Id, timeProvider.GetUtcNow(), cancellationToken,
                token => context.SetStageAsync("epg_apply", "Applying the EPG snapshot.", token));
            var snapshot = download.Snapshot;
            return new BackgroundJobExecutionResult(snapshot.Rejected.Count > 0 || snapshot.MissingChannels.Count > 0 ? "partial" : "succeeded", new
            {
                download.HttpStatus,
                download.CompressedBytes,
                download.Sha256,
                slotCount = snapshot.Slots.Count,
                channels = snapshot.Slots.GroupBy(item => item.ChannelId).ToDictionary(group => group.Key, group => group.Count()),
                missingChannels = snapshot.MissingChannels.OrderBy(value => value).ToArray(),
                rejected = snapshot.Rejected.GroupBy(item => item.Reason).ToDictionary(group => group.Key, group => group.Count())
            });
        }
        catch (HttpRequestException exception)
        {
            return new BackgroundJobExecutionResult("failed", new { stage = "epg_download", httpStatus = (int?)exception.StatusCode, error = "EPG download failed." }, "download_failed");
        }
        catch (InvalidDataException)
        {
            return new BackgroundJobExecutionResult("failed", new { stage = context.Job.CurrentStage, error = "The EPG snapshot could not be applied." }, "invalid_snapshot");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new BackgroundJobExecutionResult("failed", new { stage = "epg_download", error = "EPG download timed out." }, "timeout");
        }
    }
}

internal sealed class ImdbDatasetImportBackgroundJobHandler(
    ImdbDatasetSnapshotService snapshots,
    ImdbDatasetCatalogImporter importer,
    ILogger<ImdbDatasetImportBackgroundJobHandler> logger) : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        var request = JsonSerializer.Deserialize<ImdbDatasetImportRequest>(context.Job.InputJson!, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("IMDb dataset import request is unavailable.");
        var filters = new ImdbDatasetFilters(request.FromYear!.Value, request.ToYear!.Value,
            request.MinimumRating!.Value, request.MinimumVotes!.Value);
        var dataset = "ratings";
        try
        {
            await using var staged = await snapshots.StageAsync(context.Job.Id, filters, async (stage, token) =>
            {
                dataset = stage;
                await context.SetStageAsync($"imdb_dataset_{stage}", $"Downloading and validating IMDb {stage}.", token);
            }, cancellationToken);
            await context.SetStageAsync(request.DryRun!.Value ? "imdb_dataset_compare" : "imdb_dataset_apply", request.DryRun.Value
                ? "Comparing IMDb candidates with the catalog."
                : "Importing IMDb candidates into the catalog.", cancellationToken);
            var result = await importer.ApplyAsync(staged.Path, request.DryRun.Value, cancellationToken);
            return new BackgroundJobExecutionResult("succeeded", new { staging = staged.Result, catalog = result });
        }
        catch (Exception exception) when (context.Job.CurrentStage is "imdb_dataset_ratings" or "imdb_dataset_basics"
            && exception is InvalidDataException or ImdbDatasetLimitException or HttpRequestException or TimeoutException)
        {
            logger.LogWarning(exception, "IMDb dataset job {JobId} failed while processing {Dataset}.", context.Job.Id, dataset);
            var code = exception switch
            {
                ImdbDatasetLimitException => "dataset_limit",
                InvalidDataException => "invalid_dataset",
                HttpRequestException => "download_failed",
                _ => "timeout"
            };
            var detail = exception.Message.Length > 300 ? exception.Message[..300] : exception.Message;
            return new BackgroundJobExecutionResult("failed", new { error = detail, dataset, stage = context.Job.CurrentStage }, code);
        }
    }
}

internal sealed class RecoveryPilotBackgroundJobHandler(RecoveryPilotService recovery) : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(BackgroundJobExecutionContext context, CancellationToken cancellationToken)
    {
        await context.SetStageAsync("recovery", "Recovery started.", cancellationToken);
        var result = await recovery.RunJobAsync(context.Job.Id, cancellationToken);
        return new BackgroundJobExecutionResult("succeeded", new { recovery = result });
    }
}

internal sealed class BackgroundJobExecutionContext(
    BackgroundJob job,
    Func<CancellationToken, Task> loadProviderSettingsAsync,
    Func<string, string, CancellationToken, Task> setStageAsync,
    Func<string, CancellationToken, Task> updateStageAsync,
    Func<IngestionProgressUpdate, CancellationToken, Task> saveIngestionProgressAsync)
{
    public BackgroundJob Job { get; } = job;

    public Task LoadProviderSettingsAsync(CancellationToken cancellationToken) =>
        loadProviderSettingsAsync(cancellationToken);

    public Task SetStageAsync(string stage, string message, CancellationToken cancellationToken) =>
        setStageAsync(stage, message, cancellationToken);

    public Task UpdateStageAsync(string stage, CancellationToken cancellationToken) =>
        updateStageAsync(stage, cancellationToken);

    public Task SaveIngestionProgressAsync(
        IngestionProgressUpdate progress,
        CancellationToken cancellationToken) =>
        saveIngestionProgressAsync(progress, cancellationToken);
}

internal sealed class RssScanBackgroundJobHandler(
    IBackgroundJobServiceFactory<RssIngestionService> ingestionFactory) : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        await context.LoadProviderSettingsAsync(cancellationToken);
        var ingestion = ingestionFactory.GetRequired();
        if (IsFailedRecheck(context.Job.ResultSummary))
        {
            var recheck = await ingestion.RecheckFailedAsync(
                cancellationToken,
                (progress, token) => context.SaveIngestionProgressAsync(progress, token));
            var status = GetStatus(recheck.Run.Summary.Status);
            return new BackgroundJobExecutionResult(status, new
            {
                scanRunId = recheck.Run.RunId,
                rss = recheck.Run.Summary,
                recheck = new
                {
                    recheck.RetryableEntriesSelected,
                    recheck.EntriesUnavailable
                }
            });
        }

        var result = await ingestion.RunAsync(
            context.Job.Trigger,
            cancellationToken,
            (progress, token) => context.SaveIngestionProgressAsync(progress, token));
        return new BackgroundJobExecutionResult(
            GetStatus(result.Summary.Status),
            new { scanRunId = result.RunId, rss = result.Summary });
    }

    private static bool IsFailedRecheck(string? resultSummary)
    {
        if (resultSummary is null)
        {
            return false;
        }

        using var document = JsonDocument.Parse(resultSummary);
        return document.RootElement.TryGetProperty("operation", out var operation)
            && operation.GetString() == "failed_recheck";
    }

    private static string GetStatus(string status) => status switch
    {
        "failed" => "failed",
        "partial" => "partial",
        _ => "succeeded"
    };
}

internal sealed class OscarImportBackgroundJobHandler(OscarDatasetImporter importer) : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        var job = context.Job;
        if (job.InputBytes is null || job.ResultSummary is null)
        {
            throw new InvalidDataException("The queued import payload is unavailable.");
        }

        using var options = JsonDocument.Parse(job.ResultSummary);
        var yearAfter = options.RootElement.GetProperty("yearAfter").GetInt32();
        await context.SetStageAsync("oscar_import", "Oscar dataset import started.", cancellationToken);
        var summary = await importer.ImportAsync(job.InputBytes, yearAfter, cancellationToken);
        return new BackgroundJobExecutionResult("succeeded", summary);
    }
}

internal sealed class GoldenGlobeImportBackgroundJobHandler(
    GoldenGlobeDatasetImporter importer) : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        var job = context.Job;
        if (job.InputBytes is null || job.ResultSummary is null)
        {
            throw new InvalidDataException("The queued import payload is unavailable.");
        }

        using var options = JsonDocument.Parse(job.ResultSummary);
        var yearAfter = options.RootElement.GetProperty("yearAfter").GetInt32();
        await context.SetStageAsync("golden_globe_import", "Golden Globes dataset import started.", cancellationToken);
        await context.UpdateStageAsync("golden_globe_parsing", cancellationToken);
        var summary = await importer.ImportAsync(job.InputBytes, yearAfter, cancellationToken);
        return new BackgroundJobExecutionResult("succeeded", summary);
    }
}

internal sealed class ImdbTitleImportBackgroundJobHandler(
    ImdbTitleDatasetImporter importer,
    BackgroundJobApiService backgroundJobs) : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (context.Job.InputBytes is null)
        {
            throw new InvalidDataException("The queued IMDb import payload is unavailable.");
        }

        await context.SetStageAsync("imdb_title_import", "IMDb title dataset import started.", cancellationToken);
        var summary = await importer.ImportAsync(context.Job.InputBytes, cancellationToken);
        var enrichmentJob = await backgroundJobs.EnqueueImdbCatalogEnrichmentAsync("manual", cancellationToken);
        return new BackgroundJobExecutionResult("succeeded", new
        {
            import = summary,
            enrichmentJobId = enrichmentJob?.Id
        });
    }
}

internal sealed class ImdbRatingRefreshBackgroundJobHandler(
    ImdbRatingRefreshService refreshService,
    ILogger<ImdbRatingRefreshBackgroundJobHandler> logger) : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        var jobTimer = System.Diagnostics.Stopwatch.StartNew();
        using var logScope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["BackgroundJobId"] = context.Job.Id,
            ["JobType"] = context.Job.JobType,
            ["Trigger"] = context.Job.Trigger
        });
        logger.LogInformation("IMDb ratings refresh background job started.");
        await context.SetStageAsync(
            "imdb_rating_refresh_download",
            "Downloading and validating the official IMDb ratings snapshot.",
            cancellationToken);
        var summary = await refreshService.RefreshAsync(cancellationToken, async token =>
        {
            logger.LogInformation("IMDb ratings snapshot validation completed; database apply is starting.");
            await context.SetStageAsync("imdb_rating_refresh_apply", "Applying validated IMDb rating changes.", token);
        });
        var finalizationTimer = System.Diagnostics.Stopwatch.StartNew();
        await context.SetStageAsync("imdb_rating_refresh_completed", summary.Message, cancellationToken);
        finalizationTimer.Stop();
        jobTimer.Stop();
        var result = summary with
        {
            FinalizationMilliseconds = finalizationTimer.ElapsedMilliseconds,
            JobTotalMilliseconds = jobTimer.ElapsedMilliseconds
        };
        logger.LogInformation(
            "IMDb ratings refresh completed: {UpdatedRows} updated, {UnchangedRows} unchanged, {AbsentFromSnapshot} absent, {ConcurrentConflicts} conflicts; {CompressedBytes} compressed and {DecompressedBytes} decompressed bytes; finalization {FinalizationMilliseconds} ms, job total {JobTotalMilliseconds} ms.",
            result.UpdatedRows,
            result.UnchangedRows,
            result.AbsentFromSnapshot,
            result.ConcurrentConflicts,
            result.CompressedBytes,
            result.DecompressedBytes,
            result.FinalizationMilliseconds,
            result.JobTotalMilliseconds);
        return new BackgroundJobExecutionResult("succeeded", result);
    }
}

internal sealed class OscarEnrichmentBackgroundJobHandler(
    IBackgroundJobServiceFactory<OscarEnrichmentService> enrichmentServiceFactory)
    : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        await context.LoadProviderSettingsAsync(cancellationToken);
        await context.SetStageAsync(
            "oscar_enrichment",
            "Oscar enrichment started.",
            cancellationToken);
        var enrichmentService = enrichmentServiceFactory.GetRequired();
        var enrichment = await enrichmentService.RunAsync(context.Job.Trigger, cancellationToken);
        var status = enrichment.Status == OscarEnrichmentRunStatuses.Succeeded
            ? "succeeded"
            : "partial";
        return new BackgroundJobExecutionResult(
            status,
            new { enrichment.RunId, enrichment.Status, enrichment.Summary });
    }
}

internal sealed class GoldenGlobeEnrichmentBackgroundJobHandler(
    IBackgroundJobServiceFactory<GoldenGlobeEnrichmentService> enrichmentServiceFactory)
    : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        await context.LoadProviderSettingsAsync(cancellationToken);
        await context.SetStageAsync(
            "golden_globe_enrichment",
            "Golden Globes enrichment started.",
            cancellationToken);
        var enrichmentService = enrichmentServiceFactory.GetRequired();
        var result = await enrichmentService.RunAsync(cancellationToken);
        return new BackgroundJobExecutionResult(result.Status, result.Summary);
    }
}

internal sealed class ImdbTitleEnrichmentBackgroundJobHandler(
    IBackgroundJobServiceFactory<ImdbTitleEnrichmentService> enrichmentServiceFactory)
    : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (context.Job.OwnerUserId is not long ownerUserId)
        {
            throw new InvalidDataException("The queued IMDb enrichment owner is unavailable.");
        }

        await context.LoadProviderSettingsAsync(cancellationToken);
        await context.SetStageAsync(
            "imdb_title_enrichment",
            "IMDb metadata enrichment started.",
            cancellationToken);
        var enrichmentService = enrichmentServiceFactory.GetRequired();
        var result = await enrichmentService.RunAsync(ownerUserId, cancellationToken);
        return new BackgroundJobExecutionResult(result.Status);
    }
}

internal sealed class ImdbCatalogEnrichmentBackgroundJobHandler(
    IBackgroundJobServiceFactory<ImdbTitleEnrichmentService> enrichmentServiceFactory)
    : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        await context.LoadProviderSettingsAsync(cancellationToken);
        await context.SetStageAsync(
            "imdb_catalog_enrichment",
            "IMDb catalog enrichment started.",
            cancellationToken);
        var enrichmentService = enrichmentServiceFactory.GetRequired();
        var result = await enrichmentService.RunCatalogAsync(cancellationToken);
        return new BackgroundJobExecutionResult(result.Status, result.Summary);
    }
}

internal sealed class OmdbQuotaRecoveryBackgroundJobHandler(
    IOmdbClientFactory omdbClientFactory,
    IOmdbRequestBudget omdbRequestBudget,
    IngestionProviderSettings providerSettings,
    BackgroundJobApiService backgroundJobApiService,
    BackgroundJobScheduler scheduler,
    TimeProvider timeProvider) : IBackgroundJobHandler
{
    private const string DiagnosticImdbId = "tt16311594";

    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        var quotaDate = GetQuotaDate(context.Job.ResultSummary);
        var attemptedAt = timeProvider.GetUtcNow();
        await omdbRequestBudget.MarkQuotaRecoveryAttemptedAsync(quotaDate, attemptedAt, cancellationToken);
        await context.LoadProviderSettingsAsync(cancellationToken);
        await context.SetStageAsync(
            "omdb_quota_recovery",
            "OMDb quota recovery probe started.",
            cancellationToken);

        var client = omdbClientFactory.Create(
            providerSettings.ApiKey ?? throw new InvalidOperationException("OMDb settings were not loaded."),
            providerSettings.DailyRequestLimit);
        var result = await client.LookupAsync(
            string.Empty,
            null,
            "movie",
            cancellationToken,
            OmdbRequestPurpose.InteractiveDiagnostic,
            DiagnosticImdbId);
        var recovered = result.Status is MetadataLookupStatus.Found or MetadataLookupStatus.ConfirmedNotFound;
        if (!recovered)
        {
            return new BackgroundJobExecutionResult("partial", new
            {
                recovered = false,
                errorCode = result.ErrorCode,
                httpAttempts = result.HttpAttempts,
                quotaDate
            });
        }

        var succeededAt = timeProvider.GetUtcNow();
        await omdbRequestBudget.MarkQuotaRecoverySucceededAsync(quotaDate, succeededAt, cancellationToken);
        await omdbRequestBudget.ResetDailyUsageAsync(
            DateOnly.FromDateTime(succeededAt.UtcDateTime),
            cancellationToken);
        await backgroundJobApiService.EnqueueFailedRecheckAsync(cancellationToken);
        await scheduler.EnqueueEnrichmentJobsAfterQuotaRecoveryAsync(succeededAt, cancellationToken);
        return new BackgroundJobExecutionResult("succeeded", new
        {
            recovered = true,
            httpAttempts = result.HttpAttempts,
            quotaDate
        });
    }

    private static DateOnly GetQuotaDate(string? resultSummary)
    {
        if (resultSummary is null)
        {
            throw new InvalidDataException("The queued OMDb quota recovery payload is unavailable.");
        }

        using var payload = JsonDocument.Parse(resultSummary);
        if (!payload.RootElement.TryGetProperty("quotaUtcDate", out var date)
            || !DateOnly.TryParseExact(
                date.GetString(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var quotaDate))
        {
            throw new InvalidDataException("The queued OMDb quota recovery date is invalid.");
        }

        return quotaDate;
    }
}

internal sealed class GoldenGlobeManualRefreshBackgroundJobHandler(
    IBackgroundJobServiceFactory<GoldenGlobeEnrichmentService> enrichmentServiceFactory)
    : IBackgroundJobHandler
{
    public async Task<BackgroundJobExecutionResult> ExecuteAsync(
        BackgroundJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (context.Job.ResultSummary is null)
        {
            throw new InvalidDataException("The queued refresh payload is unavailable.");
        }

        using var payload = JsonDocument.Parse(context.Job.ResultSummary);
        var root = payload.RootElement;
        var candidate = new GoldenGlobeManualRefreshCandidate(
            root.GetProperty("title").GetString()
                ?? throw new InvalidDataException("The queued refresh title is unavailable."),
            root.GetProperty("ceremonyYear").GetInt32(),
            root.GetProperty("sourceType").GetString()
                ?? throw new InvalidDataException("The queued refresh type is unavailable."),
            root.GetProperty("imdbId").GetString()
                ?? throw new InvalidDataException("The queued refresh IMDb ID is unavailable."),
            root.GetProperty("linkVersion").GetInt32(),
            root.GetProperty("attemptCount").GetInt32());
        await context.LoadProviderSettingsAsync(cancellationToken);
        await context.SetStageAsync(
            "golden_globe_manual_refresh",
            "Manual Golden Globes metadata refresh started.",
            cancellationToken);
        var enrichmentService = enrichmentServiceFactory.GetRequired();
        var result = await enrichmentService.RefreshManualAsync(candidate, cancellationToken);
        var status = !result.Applied || result.Status == GoldenGlobeEnrichmentStatuses.Enriched
            ? "succeeded"
            : "partial";
        return new BackgroundJobExecutionResult(status, new
        {
            result.ImdbId,
            outcome = result.Applied ? result.Status : "superseded",
            errorCode = result.ErrorCode,
            result.HttpAttempts,
            result.CacheHit
        });
    }
}