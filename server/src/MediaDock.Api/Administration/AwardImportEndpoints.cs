using System.Text.Json;
using MediaDock.Api.Authentication;
using MediaDock.Api.BackgroundJobs;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Api.Administration;

internal static class AwardImportEndpoints
{
    public static void MapAwardImportEndpoints(this WebApplication app)
    {
        var routes = app.MapGroup("/api/admin/award-imports").RequireAuthorization(AccessPolicies.Administrator)
            .AddEndpointFilter(async (context, next) =>
            {
                var http = context.HttpContext;
                var actor = await UserAdministrationEndpoints.TryResolveAdministratorAsync(http,
                    http.RequestServices.GetRequiredService<UserAdministrationApiService>(), http.RequestAborted);
                if (actor == null) return TypedResults.Problem(statusCode: 403, title: "Active administrator access is required.");
                http.Items[typeof(AdministratorActor)] = actor;
                return await next(context);
            });
        routes.MapPost("/preview", (AwardReviewRequest request, HttpContext http, MediaDockDbContext db) =>
            ReviewAsync(request, http, db, null)).WithName("PreviewAwardImport").Produces<AwardReview>().ProducesProblem(400);
        routes.MapPost("/apply", (AwardReviewRequest request, HttpContext http, MediaDockDbContext db) =>
            ReviewAsync(request, http, db, http.Request.Headers["X-Award-Approval"].ToString()))
            .WithName("ApplyAwardImport").Produces<AwardReview>().ProducesProblem(400).ProducesProblem(409);
        routes.MapGet("/history", async (MediaDockDbContext db, CancellationToken token) =>
        {
            var history = await db.AwardEditions.OrderByDescending(edition => edition.Id).Select(edition => new
            {
                edition.Source, edition.EventId, edition.EditionId, edition.CeremonyNumber,
                Facts = db.AwardNominations.Count(row => row.EditionId == edition.Id),
                Pending = db.AwardNominations.Count(row => row.EditionId == edition.Id && (row.Outcome == "pending" || row.Outcome == "unknown")),
                Captures = db.AwardCaptures.Where(row => row.EditionId == edition.Id).OrderByDescending(row => row.Id).Select(row => new
                {
                    row.InputSha256, row.CapturedAt, row.Completeness, row.Diagnostics,
                    Cards = db.AwardSectionObservations.Where(section => section.CaptureId == row.Id).Sum(section => section.RawCardCount),
                    Unresolved = db.AwardCardObservations.Count(card => card.NominationId == null &&
                        db.AwardSectionObservations.Any(section => section.Id == card.SectionId && section.CaptureId == row.Id))
                }).ToList()
            }).ToListAsync(token);
            var coverage = await AwardCoverage.LoadAsync(db, token);
            return TypedResults.Ok(history.Select(edition => new { edition.Source, edition.EventId, edition.EditionId,
                edition.CeremonyNumber, edition.Facts, edition.Pending, edition.Captures,
                Coverage = coverage.GetValueOrDefault((edition.Source, edition.EventId, edition.EditionId)) }));
        }).WithName("GetAwardImportHistory");
    }

    private static async Task<IResult> ReviewAsync(AwardReviewRequest request, HttpContext http, MediaDockDbContext db, string? approval)
    {
        var actor = (AdministratorActor)http.Items[typeof(AdministratorActor)]!;
        try
        {
            var review = await new AwardImportReview(db).RunAsync(request, $"user:{actor.UserId}", approval, http.RequestAborted);
            if (approval != null)
                await DispatchAsync(db, review, http.RequestServices.GetRequiredService<BackgroundJobApiService>(), $"user:{actor.UserId}", http.RequestAborted);
            return TypedResults.Ok(review);
        }
        catch (JsonException)
        {
            return TypedResults.Problem(statusCode: 400, title: "Invalid award capture, edition or selection.");
        }
        catch (AwardReviewConflictException)
        {
            return TypedResults.Problem(statusCode: 409, title: "Review the conflicts or refresh the preview before applying.");
        }
    }

    internal static async Task DispatchAsync(MediaDockDbContext db, AwardReview review, BackgroundJobApiService queue, string actor, CancellationToken token)
    {
        var source = review.Source;
        var selected = review.Sections.Where(section => section.Selected).SelectMany(section => section.Changes)
            .Where(change => change.TitleId.HasValue).Select(change => change.TitleId!.Value).Distinct().ToArray();
        if (selected.Length == 0) return;
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext('award-dispatch'), hashtext({source}))", token);
        var marker = $"award-dispatch:{review.Hash}";
        var capture = await db.AwardCaptures.SingleAsync(row => row.Source == source && row.InputSha256 == review.Hash, token);
        var candidates = await (from fact in db.AwardNominations
            join work in db.AwardNominationWorks on fact.Id equals work.NominationId
            where fact.EditionId == capture.EditionId && fact.Outcome != null &&
                db.AwardNominationRevisions.Any(revision => revision.NominationId == fact.Id && revision.Before == null && revision.Evidence.Contains(review.Hash)) &&
                !db.AwardNominationRevisions.Any(revision => revision.NominationId == fact.Id && revision.Evidence == marker) &&
                (source == "oscar" ? db.OscarMovies.Any(movie => movie.Id == work.OscarMovieId && selected.Contains(movie.Id) && movie.EnrichmentStatus == "pending") :
                    db.GoldenGlobeTitles.Any(title => title.Id == work.GoldenGlobeTitleId && selected.Contains(title.Id) && !title.IsImdbIdManual && title.EnrichmentStatus == "pending"))
            select fact.Id).Distinct().ToArrayAsync(token);
        if (candidates.Length == 0) return;
        var job = source == "oscar" ? await queue.EnqueueOscarEnrichmentAsync(token) : await queue.EnqueueGoldenGlobeEnrichmentAsync(token);
        foreach (var id in candidates)
            db.AwardNominationRevisions.Add(new() { NominationId = id, Actor = actor, Evidence = marker,
                RecordedAt = DateTimeOffset.UtcNow, After = JsonSerializer.Serialize(new { job.Job.Id, job.Accepted }) });
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }
}