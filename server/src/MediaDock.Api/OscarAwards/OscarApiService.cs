using MediaDock.Api.Common;
using MediaDock.Api.Middleware;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Api.OscarAwards;

internal interface IOscarApiService
{
    Task<PageResponse<OscarFilmResponse>> GetOscarFilmsAsync(
        OscarCatalogQuery query,
        long? userId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken cancellationToken);
    Task<OscarFilmResponse> GetOscarFilmAsync(long id, CancellationToken cancellationToken);
    Task<IReadOnlyList<OscarFilmResponse>> GetByTitleAsync(long titleId, CancellationToken cancellationToken);
}

internal sealed class OscarApiService(MediaDockDbContext dbContext) : IOscarApiService
{
    public async Task<PageResponse<OscarFilmResponse>> GetOscarFilmsAsync(
        OscarCatalogQuery query,
        long? userId,
        CancellationToken cancellationToken)
    {
        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? 25;
        if (query.YearFrom is { } yearFrom && query.YearTo is { } yearTo && yearFrom > yearTo)
        {
            throw new ApiValidationException(new Dictionary<string, string[]>
            {
                [nameof(query.YearTo)] = ["YearTo must be greater than or equal to YearFrom."]
            });
        }
        if (query.ImdbRatingFrom is { } ratingFrom && query.ImdbRatingTo is { } ratingTo && ratingFrom > ratingTo)
        {
            throw new ApiValidationException(new Dictionary<string, string[]>
            {
                [nameof(query.ImdbRatingTo)] = ["ImdbRatingTo must be greater than or equal to ImdbRatingFrom."]
            });
        }

        IQueryable<OscarMovie> visibleFilms = dbContext.OscarMovies.AsNoTracking();
        if (userId is { } ownerId)
        {
            visibleFilms = visibleFilms.Where(film => film.ImdbId == null
                || !dbContext.UserIgnoredMovies.Any(ignored => ignored.UserId == ownerId && ignored.ImdbId == film.ImdbId));
        }

        var yearBounds = await visibleFilms
            .GroupBy(_ => 1)
            .Select(group => new YearBounds(
                group.Min(film => film.FilmYear),
                group.Max(film => film.FilmYear)))
            .FirstOrDefaultAsync(cancellationToken);
        var imdbRatingBounds = await visibleFilms
            .Where(film => film.ImdbTitle != null && film.ImdbTitle.ImdbRating.HasValue)
            .GroupBy(_ => 1)
            .Select(group => new ImdbRatingBounds(
                group.Min(film => film.ImdbTitle!.ImdbRating!.Value),
                group.Max(film => film.ImdbTitle!.ImdbRating!.Value)))
            .FirstOrDefaultAsync(cancellationToken);

        IQueryable<OscarMovie> films = visibleFilms;
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{query.Search.Trim()}%";
            films = films.Where(film => EF.Functions.ILike(film.FilmTitle, pattern)
                || EF.Functions.ILike(film.NormalizedTitle, pattern)
                || (film.ImdbTitle != null && film.ImdbTitle.TitleText != null
                    && EF.Functions.ILike(film.ImdbTitle.TitleText, pattern)));
        }

        if (query.YearFrom is { } minimumYear)
        {
            films = films.Where(film => film.FilmYear >= minimumYear);
        }

        if (query.YearTo is { } maximumYear)
        {
            films = films.Where(film => film.FilmYear <= maximumYear);
        }

        if (query.ImdbRatingFrom is { } minimumRating)
        {
            films = films.Where(film => film.ImdbTitle != null && film.ImdbTitle.ImdbRating >= minimumRating);
        }

        if (query.ImdbRatingTo is { } maximumRating)
        {
            films = films.Where(film => film.ImdbTitle != null && film.ImdbTitle.ImdbRating <= maximumRating);
        }

        var categoryValues = query.Categories is { Length: > 0 }
            ? query.Categories
            : query.Category is not null ? [query.Category] : Array.Empty<string>();
        var categoryFilterActive = query.CategoryFilter == true
            || query.Category is not null
            || query.Categories is { Length: > 0 };
        if (categoryValues.Any(category => category.Length > 100))
        {
            throw new ApiValidationException(new Dictionary<string, string[]>
            {
                [nameof(query.Categories)] = ["Each category must be 100 characters or fewer."]
            });
        }

        var categories = categoryFilterActive
            ? categoryValues
            .Select(category => category.Trim().ToUpperInvariant())
            .Where(category => category.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray()
            : null;
        var result = query.Result;
        if (categoryFilterActive || result is not null)
        {
            var archive = LinkedOscars();
            films = films.Where(film => film.Nominations.Any(nomination =>
                (categories == null || (categories.Length > 0 && categories.Contains(nomination.CanonicalCategory.ToUpper())))
                && (result == null
                    || (result == "winner" && nomination.IsWinner)
                    || (result == "nominee" && !nomination.IsWinner))) || archive.Any(row => row.TitleId == film.Id &&
                    (categories == null || categories.Contains(row.Key.ToUpper())) &&
                    (result == null || result == "winner" && row.Winner || result == "nominee" && !row.Winner)));
        }

        if (!string.IsNullOrWhiteSpace(query.EnrichmentStatus))
        {
            films = films.Where(film => film.EnrichmentStatus == query.EnrichmentStatus);
        }

        var totalCount = await films.CountAsync(cancellationToken);
        var items = await films
            .Include(film => film.ImdbTitle)
            .Include(film => film.Nominations)
            .OrderByDescending(film => film.FilmYear)
            .ThenBy(film => film.NormalizedTitle)
            .ThenBy(film => film.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        await IncludeArchiveAsync(items, cancellationToken);
        return CreatePage(items.Select(ToResponse).ToArray(), page, pageSize, totalCount, yearBounds, imdbRatingBounds);
    }

    public async Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken cancellationToken) =>
        await dbContext.OscarNominations
            .AsNoTracking()
            .Select(nomination => nomination.CanonicalCategory)
            .Union(LinkedOscars().Select(row => row.Key))
            .Distinct()
            .OrderBy(category => category)
            .ToArrayAsync(cancellationToken);

    public async Task<OscarFilmResponse> GetOscarFilmAsync(long id, CancellationToken cancellationToken)
    {
        var film = await dbContext.OscarMovies
            .AsNoTracking()
            .Include(candidate => candidate.ImdbTitle)
            .Include(candidate => candidate.Nominations)
            .FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);

        if (film == null) throw new ApiNotFoundException("Oscar film not found.");
        await IncludeArchiveAsync([film], cancellationToken);
        return ToResponse(film);
    }

    public async Task<IReadOnlyList<OscarFilmResponse>> GetByTitleAsync(long titleId, CancellationToken cancellationToken)
    {
        var torrentMovie = await dbContext.TorrentMovies.AsNoTracking()
            .Where(movie => movie.Id == titleId)
            .Select(movie => new { movie.Id, movie.ImdbId })
            .FirstOrDefaultAsync(cancellationToken);
        if (torrentMovie is null)
            throw new ApiNotFoundException("Title not found.");
        if (string.IsNullOrWhiteSpace(torrentMovie.ImdbId)) return [];

        var imdbId = torrentMovie.ImdbId.Trim().ToLowerInvariant();
        var films = await dbContext.OscarMovies.AsNoTracking()
            .Where(film => film.ImdbId == imdbId)
            .Include(film => film.ImdbTitle)
            .Include(film => film.Nominations)
            .OrderBy(film => film.Id)
            .ToListAsync(cancellationToken);
        await IncludeArchiveAsync(films, cancellationToken);
        return films.Select(ToResponse).ToArray();
    }

    private IQueryable<MediaDock.Api.Awards.ArchivedAwardQuery> LinkedOscars() =>
        MediaDock.Api.Awards.ArchivedAwardQuery.Linked(dbContext).Where(row => row.Source == "oscar");

    private async Task IncludeArchiveAsync(IReadOnlyList<OscarMovie> films, CancellationToken token)
    {
        var ids = films.Select(film => film.Id).ToArray();
        var rows = await LinkedOscars().Where(row => ids.Contains(row.TitleId)).ToListAsync(token);
        if (rows.Count == 0) return;
        var factIds = rows.Select(row => row.Id).ToArray();
        var credits = (await dbContext.AwardCredits.AsNoTracking().Where(row => factIds.Contains(row.NominationId))
            .OrderBy(row => row.Ordinal).ToListAsync(token)).ToLookup(row => row.NominationId);
        foreach (var row in rows)
        {
            var film = films.Single(item => item.Id == row.TitleId);
            film.Nominations.Add(new() { Id = -row.Id, Ceremony = row.Edition, CanonicalCategory = row.Key,
                Category = row.Category, Name = row.Title, Detail = row.Detail ?? "", IsWinner = row.Winner,
                Nominees = string.Join(", ", credits[row.Id].Select(credit => credit.Name)),
                NomineeIds = string.Join(", ", credits[row.Id].Select(credit => credit.SourceId)) });
        }
    }

    private static OscarFilmResponse ToResponse(OscarMovie film)
    {
        var imdbTitle = film.ImdbTitle;
        return new OscarFilmResponse(
            film.Id,
            film.FilmTitle,
            imdbTitle?.TitleText ?? film.FilmTitle,
            imdbTitle?.Year,
            film.FilmYear,
            film.ImdbId,
            film.EnrichmentStatus,
            film.EnrichmentAttemptCount,
            film.LastEnrichmentAttemptAt,
            film.NextEnrichmentAttemptAt,
            film.LastEnrichmentError,
            imdbTitle?.MediaType ?? "movie",
            imdbTitle?.ImdbRating,
            imdbTitle?.ImdbVotes,
            imdbTitle?.Metascore,
            imdbTitle?.Genres ?? Array.Empty<string>(),
            imdbTitle?.Countries ?? Array.Empty<string>(),
            imdbTitle?.Director,
            imdbTitle?.Plot,
            imdbTitle?.PosterUrl,
            imdbTitle?.Runtime,
            imdbTitle?.Awards,
            imdbTitle?.BoxOffice,
            film.Nominations
                .OrderBy(nomination => nomination.Ceremony)
                .ThenBy(nomination => nomination.CanonicalCategory)
                .ThenBy(nomination => nomination.Id)
                .Select(nomination => new OscarNominationResponse(
                    nomination.Id,
                    nomination.Ceremony,
                    nomination.Class,
                    nomination.CanonicalCategory,
                    nomination.Category,
                    nomination.Name,
                    nomination.Nominees,
                    nomination.NomineeIds,
                    nomination.Detail,
                    nomination.IsWinner))
                .ToArray(),
            imdbTitle?.MetadataStatus);
    }

    private static PageResponse<T> CreatePage<T>(
        IReadOnlyList<T> items,
        int page,
        int pageSize,
        int totalCount,
        YearBounds? yearBounds = null,
        ImdbRatingBounds? imdbRatingBounds = null) =>
        new(items, page, pageSize, totalCount, totalCount == 0 ? 0 : (totalCount + pageSize - 1) / pageSize, yearBounds, imdbRatingBounds);
}