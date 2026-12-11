using MediaDock.Api.Common;
using MediaDock.Api.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace MediaDock.Api.BackgroundJobs;

internal static class BackgroundJobEndpoints
{
    public static WebApplication MapBackgroundJobEndpoints(this WebApplication app, int maximumUploadBytes)
    {
        app.MapPost("/api/background-jobs/epg-refresh", async (
            EpgJobQueue queue, TimeProvider timeProvider, IConfiguration configuration, CancellationToken token) =>
        {
            var job = await queue.EnqueueAsync(timeProvider.GetUtcNow(), EpgJobQueue.GetDailyTime(configuration), true, token);
            var statusUrl = $"/api/background-jobs/{job!.Id}";
            return Results.Accepted(statusUrl, new BackgroundJobAcceptedResponse(job.Id, job.Status, statusUrl));
        })
            .WithName("EnqueueEpgRefresh")
            .WithSummary("Queue or reuse an EPG refresh.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobAcceptedResponse>(StatusCodes.Status202Accepted);

        app.MapGet("/api/background-jobs/epg-refresh/latest", async (BackgroundJobApiService service, CancellationToken token) =>
        {
            var job = await service.GetLatestEpgRefreshAsync(token);
            return job is null ? Results.NoContent() : Results.Ok(job);
        })
            .WithName("GetLatestEpgRefresh")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent);

        app.MapGet("/api/background-jobs/epg-refresh/history", async (BackgroundJobApiService service,
            int? page, int? pageSize, CancellationToken token) =>
            await service.GetEpgRefreshHistoryAsync(page ?? 1, pageSize ?? 25, token))
            .WithName("GetEpgRefreshHistory")
            .RequireAuthorization(AccessPolicies.Administrator);

        app.MapGet("/api/background-jobs/active", async (BackgroundJobApiService service, CancellationToken token) =>
        {
            var job = await service.GetActiveAsync(token);
            return job is null ? Results.NoContent() : Results.Ok(job);
        })
            .WithName("GetActiveBackgroundJob")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent);

        app.MapPost("/api/background-jobs/scans", async (BackgroundJobApiService service, CancellationToken token) =>
        {
            var result = await service.EnqueueScanAsync(token);
            if (!result.Accepted)
            {
                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict,
                    Title = "An RSS scan is already queued or running.",
                    Detail = "Wait for the active scan to finish before requesting another scan."
                };
                problem.Extensions["activeJobId"] = result.Job.Id;
                problem.Extensions["activeJobStatusUrl"] = $"/api/background-jobs/{result.Job.Id}";
                return Results.Conflict(problem);
            }

            var statusUrl = $"/api/background-jobs/{result.Job.Id}";
            return Results.Accepted(statusUrl, new BackgroundJobAcceptedResponse(result.Job.Id, result.Job.Status, statusUrl));
        })
            .WithName("EnqueueBackgroundScan")
            .WithSummary("Queue a manual RSS scan.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapPost("/api/background-jobs/recheck-failed", async (BackgroundJobApiService service, CancellationToken token) =>
        {
            var result = await service.EnqueueFailedRecheckAsync(token);
            if (!result.Accepted)
            {
                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict,
                    Title = "An RSS job is already queued or running.",
                    Detail = "Wait for the active RSS job to finish before requesting a failed-entry recheck."
                };
                problem.Extensions["activeJobId"] = result.Job.Id;
                problem.Extensions["activeJobStatusUrl"] = $"/api/background-jobs/{result.Job.Id}";
                return Results.Conflict(problem);
            }

            var statusUrl = $"/api/background-jobs/{result.Job.Id}";
            return Results.Accepted(statusUrl, new BackgroundJobAcceptedResponse(result.Job.Id, result.Job.Status, statusUrl));
        })
            .WithName("EnqueueFailedEntryRecheck")
            .WithSummary("Queue a recheck of retryable torrent entries, including legacy failures uniquely matched to current feeds.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapPost("/api/background-jobs/oscar-enrichment", async (BackgroundJobApiService service, CancellationToken token) =>
        {
            var result = await service.EnqueueOscarEnrichmentAsync(token);
            if (!result.Accepted)
            {
                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict,
                    Title = "Oscar enrichment is already queued or running.",
                    Detail = "Wait for the active Oscar enrichment job to finish before requesting another."
                };
                problem.Extensions["activeJobId"] = result.Job.Id;
                problem.Extensions["activeJobStatusUrl"] = $"/api/background-jobs/{result.Job.Id}";
                return Results.Conflict(problem);
            }

            var statusUrl = $"/api/background-jobs/{result.Job.Id}";
            return Results.Accepted(statusUrl, new BackgroundJobAcceptedResponse(result.Job.Id, result.Job.Status, statusUrl));
        })
            .WithName("EnqueueOscarEnrichment")
            .WithSummary("Queue a manual Oscar film metadata enrichment run.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapPost("/api/background-jobs/golden-globe-enrichment", async (BackgroundJobApiService service, CancellationToken token) =>
        {
            var result = await service.EnqueueGoldenGlobeEnrichmentAsync(token);
            if (!result.Accepted)
            {
                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict,
                    Title = "Golden Globes enrichment is already queued or running.",
                    Detail = "Wait for the active Golden Globes enrichment job to finish before requesting another."
                };
                problem.Extensions["activeJobId"] = result.Job.Id;
                problem.Extensions["activeJobStatusUrl"] = $"/api/background-jobs/{result.Job.Id}";
                return Results.Conflict(problem);
            }
            var statusUrl = $"/api/background-jobs/{result.Job.Id}";
            return Results.Accepted(statusUrl, new BackgroundJobAcceptedResponse(result.Job.Id, result.Job.Status, statusUrl));
        }).WithName("EnqueueGoldenGlobeEnrichment").WithSummary("Queue a manual Golden Globes metadata enrichment run.")
            .RequireAuthorization(AccessPolicies.Administrator);

        app.MapPost("/api/background-jobs/oscar-import", async (
            [FromForm] OscarImportForm form,
            HttpContext context,
            IAntiforgery antiforgery,
            BackgroundJobApiService service,
            CancellationToken token) =>
        {
            if (await ValidateAntiforgeryAsync(context, antiforgery) is { } problem)
            {
                return problem;
            }

            var job = await service.EnqueueOscarImportAsync(form, token);
            var statusUrl = $"/api/background-jobs/{job.Id}";
            return Results.Accepted(statusUrl, new BackgroundJobAcceptedResponse(job.Id, job.Status, statusUrl));
        })
            .WithName("EnqueueOscarImport")
            .WithSummary("Queue a CSV or TSV Oscar dataset import.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .WithMetadata(new RequestSizeLimitAttribute(maximumUploadBytes + 1024 * 1024))
            .DisableAntiforgery()
            .Produces<BackgroundJobAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        app.MapPost("/api/background-jobs/golden-globe-import", async (
            [FromForm] GoldenGlobeImportForm form,
            HttpContext context,
            IAntiforgery antiforgery,
            BackgroundJobApiService service,
            CancellationToken token) =>
        {
            if (await ValidateAntiforgeryAsync(context, antiforgery) is { } problem)
            {
                return problem;
            }

            var job = await service.EnqueueGoldenGlobeImportAsync(form, token);
            var statusUrl = $"/api/background-jobs/{job.Id}";
            return Results.Accepted(statusUrl, new BackgroundJobAcceptedResponse(job.Id, job.Status, statusUrl));
        })
            .WithName("EnqueueGoldenGlobeImport")
            .WithSummary("Queue a CSV or TSV Golden Globes dataset import.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .WithMetadata(new RequestSizeLimitAttribute(maximumUploadBytes + 1024 * 1024))
            .DisableAntiforgery()
            .Produces<BackgroundJobAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        app.MapPost("/api/background-jobs/imdb-title-import", async (
            [FromForm] ImdbTitleImportForm form,
            HttpContext context,
            IAntiforgery antiforgery,
            BackgroundJobApiService service,
            CancellationToken token) =>
        {
            if (await ValidateAntiforgeryAsync(context, antiforgery) is { } problem)
            {
                return problem;
            }

            var job = await service.EnqueueImdbTitleImportAsync(form, token);
            var statusUrl = $"/api/background-jobs/{job.Id}";
            return Results.Accepted(statusUrl, new BackgroundJobAcceptedResponse(job.Id, job.Status, statusUrl));
        })
            .WithName("EnqueueImdbTitleImport")
            .WithSummary("Queue a TSV IMDb title dataset import and begin shared metadata enrichment.")
            .WithDescription("Uploads an IMDb title TSV, preserves existing canonical rows, and schedules shared OMDb enrichment for eligible titles.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .WithMetadata(new RequestSizeLimitAttribute(maximumUploadBytes + 1024 * 1024))
            .DisableAntiforgery()
            .Produces<BackgroundJobAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        app.MapPost("/api/background-jobs/imdb-rating-refresh", async (
            BackgroundJobApiService service,
            CancellationToken token) =>
        {
            var result = await service.EnqueueImdbRatingRefreshAsync(token);
            if (!result.Accepted)
            {
                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict,
                    Title = "An IMDb ratings refresh is already queued or running.",
                    Detail = "Wait for the active IMDb ratings refresh to finish before requesting another."
                };
                problem.Extensions["activeJobId"] = result.Job.Id;
                problem.Extensions["activeJobStatusUrl"] = $"/api/background-jobs/{result.Job.Id}";
                return Results.Conflict(problem);
            }

            var statusUrl = $"/api/background-jobs/{result.Job.Id}";
            return Results.Accepted(statusUrl, new BackgroundJobAcceptedResponse(result.Job.Id, result.Job.Status, statusUrl));
        })
            .WithName("EnqueueImdbRatingRefresh")
            .WithSummary("Queue a manual update-only refresh of IMDb ratings and vote counts.")
            .WithDescription("Downloads and validates IMDb's official ratings snapshot before applying rating/vote changes to existing canonical titles from the current and previous Europe/Sofia calendar years.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapGet("/api/background-jobs/imdb-rating-refresh/latest", async (
            BackgroundJobApiService service, CancellationToken token) =>
        {
            var job = await service.GetLatestImdbRatingRefreshAsync(token);
            return job is null ? Results.NoContent() : Results.Ok(job);
        })
            .WithName("GetLatestImdbRatingRefresh")
            .WithSummary("Get the active or most recent IMDb ratings refresh.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent);

        app.MapPost("/api/background-jobs/imdb-dataset-import", async (
            ImdbDatasetImportRequest request,
            BackgroundJobApiService service,
            CancellationToken token) =>
        {
            var result = await service.EnqueueImdbDatasetImportAsync(request, token);
            if (!result.Accepted)
            {
                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict,
                    Title = "An IMDb dataset import is already queued or running.",
                    Detail = "Wait for the active IMDb dataset import to finish before requesting another."
                };
                problem.Extensions["activeJobId"] = result.Job.Id;
                problem.Extensions["activeJobStatusUrl"] = $"/api/background-jobs/{result.Job.Id}";
                return Results.Conflict(problem);
            }

            var statusUrl = $"/api/background-jobs/{result.Job.Id}";
            return Results.Accepted(statusUrl, new BackgroundJobAcceptedResponse(result.Job.Id, result.Job.Status, statusUrl));
        })
            .WithName("EnqueueImdbDatasetImport")
            .WithSummary("Queue a manual IMDb dataset import or dry run.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapGet("/api/background-jobs/imdb-dataset-import/latest", async (
            BackgroundJobApiService service, CancellationToken token) =>
        {
            var job = await service.GetLatestImdbDatasetImportAsync(token);
            return job is null ? Results.NoContent() : Results.Ok(job);
        })
            .WithName("GetLatestImdbDatasetImport")
            .WithSummary("Get the active or most recent IMDb dataset import.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent);

        app.MapGet("/api/background-jobs/{id:long}", async (
            long id,
            BackgroundJobApiService service,
            CancellationToken token) => Results.Ok(await service.GetAsync(id, token)))
            .WithName("GetBackgroundJob")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/background-jobs/{id:long}/events", async (
            long id,
            [AsParameters] BackgroundJobEventQuery query,
            BackgroundJobApiService service,
            CancellationToken token) => Results.Ok(await service.GetEventsAsync(id, query, token)))
            .WithName("GetBackgroundJobEvents")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<BackgroundJobEventsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<IResult?> ValidateAntiforgeryAsync(HttpContext context, IAntiforgery antiforgery) =>
        await antiforgery.IsRequestValidAsync(context)
            ? null
            : TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "A valid anti-forgery token is required.");
}
