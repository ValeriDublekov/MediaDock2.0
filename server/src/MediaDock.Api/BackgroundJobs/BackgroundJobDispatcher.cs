using System.Data.Common;
using System.Text.Json;
using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Metadata;
using MediaDock.Infrastructure.Epg;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace MediaDock.Api.BackgroundJobs;

internal sealed class BackgroundJobDispatcher(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<BackgroundJobDispatcher> logger,
    IConfiguration configuration,
    IHostEnvironment environment) : BackgroundService
{
    private readonly PeriodicTimer _timer = new(TimeSpan.FromSeconds(2), timeProvider);
    private bool _recoveredInterruptedJobs;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            do
            {
                try
                {
                    await ProcessNextAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogError(
                        "Background job dispatcher iteration failed ({ErrorType}).",
                        exception.GetType().Name);
                }
            }
            while (await _timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override void Dispose()
    {
        _timer.Dispose();
        base.Dispose();
    }

    private async Task ProcessNextAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var dbContext = services.GetRequiredService<MediaDockDbContext>();
        var scanLock = services.GetRequiredService<PostgresAdvisoryScanLock>();
        var lockLease = await scanLock.TryAcquireAsync(stoppingToken);
        if (lockLease is null)
        {
            return;
        }

        await using (lockLease)
        {
            if (!_recoveredInterruptedJobs)
            {
                services.GetRequiredService<ImdbDatasetSnapshotService>().RemoveAbandonedFiles();
                await RecoverInterruptedJobsAsync(dbContext, stoppingToken);
                _recoveredInterruptedJobs = true;
            }

            if (!(environment.IsDevelopment() && configuration.GetValue<bool>("RecoveryPilot:FixtureEnabled")))
            {
                try
                {
                    await services.GetRequiredService<EpgMaintenanceService>().CleanupIfDueAsync(timeProvider.GetUtcNow(), stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "EPG retention cleanup failed.");
                    dbContext.ChangeTracker.Clear();
                }
                await services.GetRequiredService<EpgJobQueue>().EnqueueAsync(timeProvider.GetUtcNow(),
                    EpgJobQueue.GetDailyTime(configuration), false, stoppingToken);
                await services.GetRequiredService<BackgroundJobScheduler>().EnqueueDueSlotAsync(stoppingToken);
            }
            var job = await ClaimNextAsync(dbContext, timeProvider.GetUtcNow(), stoppingToken);
            if (job is not null)
            {
                await ExecuteJobAsync(services, dbContext, job, stoppingToken);
            }
        }
    }

    private async Task RecoverInterruptedJobsAsync(
        MediaDockDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var interruptedJobs = await dbContext.BackgroundJobs
            .Where(job => job.Status == "running")
            .ToListAsync(cancellationToken);
        if (interruptedJobs.Count == 0)
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        foreach (var job in interruptedJobs)
        {
            if (job.JobType == "imdb_dataset_import")
                job.ResultSummary = JsonSerializer.Serialize(new { stage = job.CurrentStage, error = "The previous API process stopped before the IMDb dataset import completed. Start a new job to retry." });
            job.Status = "failed";
            job.FinishedAt = now;
            job.ErrorCode = "interrupted";
            job.CurrentStage = "interrupted";
            job.CurrentSource = null;
            job.ProgressUpdatedAt = now;
            job.InputBytes = null;
            job.Events.Add(new BackgroundJobEvent
            {
                OccurredAt = now,
                Level = "warning",
                EventCode = "job_interrupted",
                Message = "The previous API process stopped before this job completed."
            });
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task<BackgroundJob?> ClaimNextAsync(
        MediaDockDbContext dbContext,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var connection = dbContext.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = dbContext.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = """
            UPDATE background_jobs
            SET status = 'running', started_at = @started_at, current_stage = 'starting',
                progress_updated_at = @started_at
            WHERE id = (
                SELECT id FROM background_jobs
                WHERE status = 'queued'
                ORDER BY enqueued_at, id
                FOR UPDATE SKIP LOCKED
                LIMIT 1
            )
            RETURNING id;
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "started_at";
        parameter.Value = now;
        command.Parameters.Add(parameter);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (result is null or DBNull)
        {
            return null;
        }

        var jobId = Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
        dbContext.ChangeTracker.Clear();
        var job = await dbContext.BackgroundJobs.SingleAsync(item => item.Id == jobId, cancellationToken);
        job.Events.Add(new BackgroundJobEvent
        {
            OccurredAt = now,
            Level = "information",
            EventCode = "job_started",
            Message = "Background job started."
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        return job;
    }

    private async Task ExecuteJobAsync(
        IServiceProvider services,
        MediaDockDbContext dbContext,
        BackgroundJob job,
        CancellationToken stoppingToken)
    {
        try
        {
            var handler = services.GetKeyedService<IBackgroundJobHandler>(job.JobType)
                ?? services.GetRequiredKeyedService<IBackgroundJobHandler>("rss_scan");
            var context = new BackgroundJobExecutionContext(
                job,
                cancellationToken => LoadProviderSettingsAsync(services, dbContext, cancellationToken),
                (stage, message, cancellationToken) =>
                    SetStageAsync(dbContext, job, stage, message, cancellationToken),
                (stage, cancellationToken) =>
                    UpdateStageAsync(dbContext, job, stage, cancellationToken),
                (progress, cancellationToken) =>
                    SaveIngestionProgressAsync(dbContext, job, progress, cancellationToken));
            var result = await handler.ExecuteAsync(context, stoppingToken);
            await CompleteJobAsync(
                dbContext,
                job,
                result.Status,
                result.Summary,
                result.ErrorCode,
                CancellationToken.None);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Background job {JobId} was interrupted during API shutdown.", job.Id);
            await CompleteJobAsync(
                dbContext,
                job,
                "failed",
                job.JobType == "imdb_dataset_import"
                    ? new { stage = job.CurrentStage, error = "The IMDb dataset import was interrupted during API shutdown. Start a new job to retry." }
                    : null,
                "interrupted",
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            var errorCode = job.JobType == "imdb_dataset_import" && job.CurrentStage is "imdb_dataset_apply" or "imdb_dataset_compare"
                && exception is DbException or DbUpdateException
                ? job.CurrentStage == "imdb_dataset_compare" ? "database_read_failed" : "database_write_failed"
                : exception is InvalidDataException ? "invalid_dataset" : "operation_failed";
            var failureType = job.JobType == "imdb_rating_refresh"
                ? GetImdbRatingRefreshFailureType(exception)
                : null;
            logger.LogError(
                exception,
                "Background job {JobId} failed ({ErrorType}); safe code {ErrorCode}.",
                job.Id,
                exception.GetType().Name,
                errorCode);
            // The import may have left the request-scoped DbContext with failed tracked
            // entities or a broken transaction. Persist the failure through a fresh context
            // so the original exception is not replaced by a generic fallback message.
            await MarkJobFailedWithFreshContextAsync(
                job.Id,
                errorCode,
                job.JobType == "imdb_rating_refresh" && exception is TimeoutException
                    ? "IMDb ratings refresh exceeded its time limit."
                    : job.JobType == "imdb_rating_refresh" && exception is HttpRequestException httpException
                        ? httpException.StatusCode is { } statusCode
                            ? $"IMDb ratings download failed with HTTP {(int)statusCode}."
                            : "IMDb ratings download failed due to a network error."
                        : exception.Message,
                exception.GetType().FullName,
                exception.InnerException?.Message,
                failureType);
        }
    }

    private static string GetImdbRatingRefreshFailureType(Exception exception) => exception switch
    {
        InvalidDataException => "invalid_snapshot",
        TimeoutException => "timeout",
        HttpRequestException => "network",
        DbException or DbUpdateException => "database",
        _ => "operation"
    };

    private async Task MarkJobFailedWithFreshContextAsync(
        long jobId,
        string errorCode,
        string? errorMessage = null,
        string? exceptionType = null,
        string? innerError = null,
        string? failureType = null)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<MediaDockDbContext>();
            var job = await dbContext.BackgroundJobs.SingleOrDefaultAsync(item => item.Id == jobId);
            if (job is null || job.Status is not ("queued" or "running")) return;
            var now = timeProvider.GetUtcNow();
            var failedStage = job.CurrentStage;
            job.Status = "failed";
            job.FinishedAt = now;
            job.CurrentStage = "failed";
            job.ErrorCode = errorCode;
            job.ProgressUpdatedAt = now;
            job.ResultSummary = job.JobType == "imdb_title_enrichment"
                ? null
                : job.JobType == "epg_refresh"
                ? JsonSerializer.Serialize(new { stage = failedStage, error = "EPG refresh failed. Check the server logs for details." })
                : job.JobType == "imdb_dataset_import"
                ? JsonSerializer.Serialize(new { stage = failedStage, error = errorCode switch
                    {
                        "database_write_failed" => "IMDb dataset catalog application failed; no inserts were reported. Check the server logs for details.",
                        "database_read_failed" => "IMDb dataset catalog comparison failed. Check the server logs for details.",
                        _ => "IMDb dataset import failed. Check the server logs for details."
                    } })
                : job.JobType == "imdb_rating_refresh"
                ? JsonSerializer.Serialize(new
                {
                    failureType,
                    error = errorCode == "invalid_dataset" || exceptionType == typeof(TimeoutException).FullName
                        || exceptionType == typeof(HttpRequestException).FullName
                        ? (errorMessage is { Length: > 300 } ? errorMessage[..300] : errorMessage)
                        : "IMDb ratings refresh failed. Check the server logs for details."
                })
                : JsonSerializer.Serialize(new
                {
                    error = errorMessage ?? "The job failed before its error details could be persisted.",
                    exceptionType,
                    innerError
                });
            job.InputBytes = null;
            if (job.JobType == "rss_match_recovery")
            {
                job.Events.Add(new BackgroundJobEvent { OccurredAt = now, Level = "error", EventCode = "recovery_failed",
                    Message = $"Recovery failed: {errorCode}." });
            }
            await dbContext.SaveChangesAsync();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not recover failed state for background job {JobId}.", jobId);
        }
    }

    private async Task LoadProviderSettingsAsync(
        IServiceProvider services,
        MediaDockDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var settings = await dbContext.Settings.AsNoTracking()
            .Where(item => item.Id == 1)
            .Select(item => new
            {
                item.OmdbApiKey,
                item.OmdbDailyRequestLimit
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (settings is null || string.IsNullOrWhiteSpace(settings.OmdbApiKey)
            || settings.OmdbDailyRequestLimit <= 0)
        {
            throw new InvalidOperationException("Provider settings are missing or invalid.");
        }

        services.GetRequiredService<IngestionProviderSettings>().Configure(
            settings.OmdbApiKey,
            settings.OmdbDailyRequestLimit);
    }

    private async Task SaveIngestionProgressAsync(
        MediaDockDbContext dbContext,
        BackgroundJob job,
        IngestionProgressUpdate progress,
        CancellationToken cancellationToken)
    {
        job.ScanRunId = progress.ScanRunId;
        job.CurrentStage = progress.Stage;
        job.CurrentSource = progress.Source;
        job.ProgressUpdatedAt = timeProvider.GetUtcNow();
        job.ResultSummary = JsonSerializer.Serialize(new
        {
            feedsProcessed = progress.FeedsProcessed,
            entriesSeen = progress.EntriesSeen,
            knownEntriesSkipped = progress.KnownEntriesSkipped,
            titlesCreated = progress.TitlesCreated,
            occurrencesCreated = progress.OccurrencesCreated,
            cacheHits = progress.CacheHits,
            omdbRequests = progress.OmdbRequests,
            ignoredEntries = progress.IgnoredEntries,
            errorCount = progress.ErrorCount
        });
        var eventData = new
        {
            progress.Source,
            progress.FeedsProcessed,
            progress.EntriesSeen,
            progress.KnownEntriesSkipped,
            progress.TitlesCreated,
            progress.OccurrencesCreated,
            progress.CacheHits,
            progress.OmdbRequests,
            progress.IgnoredEntries,
            progress.ErrorCount
        };
        var message = progress.Stage switch
        {
            "started" => "RSS scan started.",
            "source_started" => "Configured feed started.",
            "source_completed" => "Configured feed completed.",
            "completed" => "RSS scan completed.",
            _ => "RSS scan progress updated."
        };
        job.Events.Add(new BackgroundJobEvent
        {
            OccurredAt = job.ProgressUpdatedAt.Value,
            Level = progress.ErrorCount > 0 ? "warning" : "information",
            EventCode = progress.Stage,
            Message = message,
            DataJson = JsonSerializer.Serialize(eventData)
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task SetStageAsync(
        MediaDockDbContext dbContext,
        BackgroundJob job,
        string stage,
        string message,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        job.CurrentStage = stage;
        job.CurrentSource = null;
        job.ProgressUpdatedAt = now;
        job.Events.Add(new BackgroundJobEvent
        {
            OccurredAt = now,
            Level = "information",
            EventCode = "stage_started",
            Message = message
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task UpdateStageAsync(
        MediaDockDbContext dbContext,
        BackgroundJob job,
        string stage,
        CancellationToken cancellationToken)
    {
        job.CurrentStage = stage;
        job.ProgressUpdatedAt = timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task CompleteJobAsync(
        MediaDockDbContext dbContext,
        BackgroundJob job,
        string status,
        object? summary,
        string? errorCode,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        job.Status = status;
        job.FinishedAt = now;
        job.CurrentStage = status;
        job.CurrentSource = null;
        job.ProgressUpdatedAt = now;
        job.ErrorCode = errorCode;
        job.ResultSummary = summary is null ? null : JsonSerializer.Serialize(summary);
        job.InputBytes = null;
        job.Events.Add(new BackgroundJobEvent
        {
            OccurredAt = now,
            Level = status == "failed" ? "error" : status == "partial" ? "warning" : "information",
            EventCode = status == "failed" ? errorCode ?? "operation_failed" : $"job_{status}",
            Message = status switch
            {
                "succeeded" => "Background job completed.",
                "partial" => "Background job completed with partial results.",
                _ => "Background job failed or was interrupted."
            }
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
