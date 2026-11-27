using System.Security.Claims;
using MediaDock.Api.Authentication;
using MediaDock.Api.Middleware;
using MediaDock.Application.Metadata;
using MediaDock.Infrastructure.Metadata;
using MediaDock.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Api.ImdbTitles;

internal static class ImdbTitlesEndpoints
{
    public static WebApplication MapImdbTitlesEndpoints(this WebApplication app)
    {
        app.MapPost("/api/imdb-titles/{imdbId}/refresh", async Task<Ok<ImdbTitleRefreshResponse>> (
            string imdbId,
            MediaDockDbContext dbContext,
            IOmdbClientFactory clientFactory,
            IMetadataCacheStore metadataCache,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            var normalizedId = ImdbIdNormalizer.Normalize(imdbId);
            if (!ImdbIdNormalizer.IsValid(normalizedId))
                throw new ApiValidationException(new Dictionary<string, string[]> { ["imdbId"] = ["A valid IMDb ID is required."] });

            var title = await dbContext.ImdbTitles.SingleOrDefaultAsync(value => value.ImdbId == normalizedId, cancellationToken)
                ?? throw new ApiNotFoundException("IMDb title not found.");
            var settings = await dbContext.Settings.AsNoTracking().SingleOrDefaultAsync(value => value.Id == 1, cancellationToken);
            if (string.IsNullOrWhiteSpace(settings?.OmdbApiKey) || settings.OmdbDailyRequestLimit <= 0)
                throw new ApiConflictException("Configure valid OMDb provider settings before refreshing metadata.");

            var client = clientFactory.Create(settings.OmdbApiKey, settings.OmdbDailyRequestLimit);
            var result = await new MetadataResolver(client, metadataCache).ResolveByImdbIdAsync(
                normalizedId, timeProvider.GetUtcNow(), cancellationToken, OmdbRequestPurpose.InteractiveLookup, forceRefresh: true);
            if (result.Status != MetadataLookupStatus.Found || result.Metadata is null
                || ImdbIdNormalizer.Normalize(result.Metadata.ImdbId) != normalizedId)
                throw new ApiConflictException($"OMDb refresh failed: {result.ErrorCode ?? result.Status.ToString()}.");

            ImdbTitleMetadataMapper.Apply(title, result.Metadata, timeProvider.GetUtcNow());
            await dbContext.SaveChangesAsync(cancellationToken);
            return TypedResults.Ok(new ImdbTitleRefreshResponse(title.ImdbId, title.TitleText, title.Year, title.MediaType,
                title.ImdbRating, title.ImdbVotes, title.Metascore, title.Genres, title.Countries, title.Director,
                title.Plot, title.PosterUrl, title.Runtime, title.Awards, title.BoxOffice));
        })
            .WithName("RefreshImdbTitle")
            .WithSummary("Refresh canonical IMDb metadata directly from OMDb.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapGet("/api/imdb-titles", async Task<Ok<ImdbTitlesPageResponse>> (
            [AsParameters] ImdbTitlesQuery query,
            ClaimsPrincipal principal,
            CurrentUserContext currentUserContext,
            ImdbTitlesApiService service,
            CancellationToken cancellationToken) =>
        {
            var currentUser = await currentUserContext.ResolveAsync(principal, cancellationToken);
            return TypedResults.Ok(await service.GetAsync(query, currentUser?.Id, cancellationToken));
        })
            .WithName("GetImdbTitles")
            .WithSummary("Search and filter the canonical IMDb titles catalog.")
            .WithDescription("Returns every shared IMDb title row, including unknown types and all metadata states, with only the active user's personal state.")
            .Produces<ImdbTitlesPageResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        app.MapDelete("/api/imdb-titles/{imdbId}", async Task<Ok<DeleteImdbTitleResponse>> (
            string imdbId,
            ImdbTitlesApiService service,
            CancellationToken cancellationToken) =>
        {
            return TypedResults.Ok(await service.DeleteAsync(imdbId, cancellationToken));
        })
            .WithName("DeleteImdbTitle")
            .WithSummary("Delete canonical IMDb metadata.")
            .WithDescription("Unlinks torrent catalog titles before deleting IMDb metadata. Records still referenced by awards or personal data cannot be deleted.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<DeleteImdbTitleResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return app;
    }
}