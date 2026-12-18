using System.Data;
using System.Diagnostics;
using MediaDock.Api.Common;
using MediaDock.Api.Middleware;
using MediaDock.Application.PersonalRatings;
using MediaDock.Application.Recommendations;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Api.Recommendations;

internal sealed class MovieRecommendationsApiService(
    MediaDockDbContext dbContext,
    ILogger<MovieRecommendationsApiService> logger)
{
    public async Task<PageResponse<RecommendationResponse>> GetAsync(
        long userId,
        RecommendationsQuery query,
        string traceId,
        CancellationToken cancellationToken)
    {
        var requestTimer = Stopwatch.StartNew();
        try
        {
            return await GetCoreAsync(userId, query, traceId, cancellationToken);
        }
        finally
        {
            var mediaType = query.MediaType == RecommendationMediaTypes.Series
                ? RecommendationMediaTypes.Series
                : query.MediaType is null || query.MediaType == RecommendationMediaTypes.Movie
                    ? RecommendationMediaTypes.Movie
                    : "invalid";
            logger.LogInformation(
                "Recommendation request completed. TraceId={TraceId} MediaType={MediaType} ElapsedMilliseconds={ElapsedMilliseconds}",
                traceId,
                mediaType,
                requestTimer.ElapsedMilliseconds);
        }
    }

    private async Task<PageResponse<RecommendationResponse>> GetCoreAsync(
        long userId,
        RecommendationsQuery query,
        string traceId,
        CancellationToken cancellationToken)
    {
        var mediaType = query.MediaType ?? RecommendationMediaTypes.Movie;
        if (!RecommendationMediaTypes.IsSupported(mediaType))
        {
            throw ValidationError("mediaType", "MediaType must be movie or series.");
        }

        if (query.RatingWeight is not decimal ratingWeight
            || query.VotesWeight is not decimal votesWeight
            || query.AwardsWeight is not decimal awardsWeight)
        {
            throw ValidationError("weights", "All three recommendation coefficients are required.");
        }

        var coefficients = new MovieRecommendationCoefficients(ratingWeight, votesWeight, awardsWeight);
        try
        {
            MovieRecommendationScorer.ValidateCoefficients(coefficients);
        }
        catch (ArgumentException exception)
        {
            throw ValidationError("weights", exception.Message);
        }

        if (query.YearFrom is { } yearFrom
            && query.YearTo is { } yearTo
            && yearFrom > yearTo)
        {
            throw ValidationError(nameof(query.YearTo), "YearTo must be greater than or equal to YearFrom.");
        }

        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? 25;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead,
            cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync("SET LOCAL jit = off", cancellationToken);

        var phaseTimer = Stopwatch.StartNew();
        var allCandidates = await GetEligibleCandidatesQuery(userId, mediaType, query.ExcludeWatched ?? true)
            .Select(title => new CandidateTitle(
                title.ImdbId,
                title.TitleText!.Trim(),
                title.Year,
                title.MediaType!,
                title.ImdbRating!.Value,
                title.ImdbVotes,
                title.NormalizedVoteWeight,
                title.PosterUrl,
                title.Genres,
                title.Metascore,
                title.Countries,
                title.Director,
                title.Plot,
                title.Runtime,
                title.Awards,
                title.BoxOffice))
            .ToListAsync(cancellationToken);
        LogStage(traceId, mediaType, "candidate-query", phaseTimer, candidateCount: allCandidates.Count);

        phaseTimer.Restart();
        var candidateYears = allCandidates
            .Where(candidate => candidate.Year.HasValue)
            .Select(candidate => candidate.Year!.Value)
            .ToArray();
        var yearBounds = candidateYears.Length == 0
            ? null
            : new YearBounds(candidateYears.Min(), candidateYears.Max());
        var selectedGenres = (query.Genres ?? [])
            .Where(genre => !string.IsNullOrWhiteSpace(genre))
            .Select(genre => genre.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = allCandidates
            .Where(candidate =>
                (query.YearFrom is null || (candidate.Year.HasValue && candidate.Year.Value >= query.YearFrom.Value))
                && (query.YearTo is null || (candidate.Year.HasValue && candidate.Year.Value <= query.YearTo.Value))
                && (selectedGenres.Count == 0 || candidate.Genres.Any(selectedGenres.Contains)))
            .ToList();
        LogStage(traceId, mediaType, "candidate-filter", phaseTimer, candidateCount: candidates.Count);

        if (candidates.Count == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return CreatePage([], page, pageSize, 0, yearBounds);
        }

        phaseTimer.Restart();
        var ratingRows = await dbContext.PersonalRatings
            .AsNoTracking()
            .Where(rating => rating.UserId == userId)
            .Select(rating => new UserRating(rating.ImdbId, rating.Rating))
            .ToListAsync(cancellationToken);
        var ratingsByImdbId = ratingRows.ToDictionary(rating => rating.ImdbId);
        var archived = MediaDock.Api.Awards.ArchivedAwardQuery.Linked(dbContext, mediaType);
        var ratedOscarMovies = await ParticipatingOscars()
            .Where(nomination => mediaType == RecommendationMediaTypes.Movie
                && nomination.OscarMovie != null
                && nomination.OscarMovie.ImdbId != null
                && nomination.OscarMovie.ImdbTitle != null
                && nomination.OscarMovie.ImdbTitle.MediaType == mediaType
                && dbContext.PersonalRatings.Any(rating =>
                    rating.UserId == userId && rating.ImdbId == nomination.OscarMovie.ImdbId))
            .Select(nomination => new RatedWinnerReference(
                nomination.OscarMovie!.ImdbId!,
                "oscar",
                nomination.CanonicalCategory))
            .ToListAsync(cancellationToken);
        ratedOscarMovies.AddRange(await archived.Where(row => dbContext.PersonalRatings.Any(rating =>
            rating.UserId == userId && rating.ImdbId == row.ImdbId)).Select(row => new RatedWinnerReference(row.ImdbId, row.Source, row.Key)).ToListAsync(cancellationToken));
        var ratedGoldenGlobeMovies = await ParticipatingGlobes()
            .Where(nomination => nomination.GoldenGlobeTitle != null
                && nomination.GoldenGlobeTitle.NomineeType == mediaType
                && nomination.GoldenGlobeTitle.ImdbId != null
                && nomination.GoldenGlobeTitle.ImdbTitle != null
                && nomination.GoldenGlobeTitle.ImdbTitle.MediaType == mediaType
                && dbContext.PersonalRatings.Any(rating =>
                    rating.UserId == userId && rating.ImdbId == nomination.GoldenGlobeTitle.ImdbId))
            .Select(nomination => new RatedWinnerReference(
                nomination.GoldenGlobeTitle!.ImdbId!,
                "golden_globes",
                nomination.Award.CategoryKey))
            .ToListAsync(cancellationToken);
        LogStage(
            traceId,
            mediaType,
            "ratings-and-taste-queries",
            phaseTimer,
            candidateCount: candidates.Count,
            ratingCount: ratingRows.Count,
            ratedAwardCount: ratedOscarMovies.Count + ratedGoldenGlobeMovies.Count);

        phaseTimer.Restart();
        var tasteProfile = MovieRecommendationScorer.BuildTasteProfile(
            ratingRows.Select(rating => rating.Rating).ToArray(),
            ratedOscarMovies.Concat(ratedGoldenGlobeMovies)
                .Select(awardMovie => new MovieRecommendationRatedAwardMovie(
                    awardMovie.ImdbId,
                    awardMovie.AwardSource,
                    awardMovie.CategoryKey,
                    ratingsByImdbId[awardMovie.ImdbId].Rating))
                .ToArray());
        LogStage(
            traceId,
            mediaType,
            "taste-profile",
            phaseTimer,
            candidateCount: candidates.Count,
            ratingCount: ratingRows.Count,
            ratedAwardCount: ratedOscarMovies.Count + ratedGoldenGlobeMovies.Count);

        phaseTimer.Restart();
        var recommendationSettings = await dbContext.GeneralRecommendationSettings
            .AsNoTracking()
            .SingleAsync(settings => settings.Id == 1, cancellationToken);
        var voteInputs = await dbContext.ImdbTitles
            .AsNoTracking()
            .Where(title => title.MediaType == mediaType)
            .Select(title => new MovieVoteNormalizationInput(title.ImdbId, title.Year, title.ImdbVotes))
            .ToListAsync(cancellationToken);
        LogStage(traceId, mediaType, "settings-and-vote-input-queries", phaseTimer, voteInputCount: voteInputs.Count);

        phaseTimer.Restart();
        var periodDataByImdbId = MovieVoteNormalizer.Normalize(voteInputs, recommendationSettings.MedianPeriodYears)
            .ToDictionary(result => result.ImdbId, StringComparer.Ordinal);
        LogStage(
            traceId,
            mediaType,
            "vote-normalization",
            phaseTimer,
            voteInputCount: voteInputs.Count,
            normalizedTitleCount: periodDataByImdbId.Count);
        var scoringSettings = new MovieRecommendationScoringSettings(
            recommendationSettings.BayesianDefaultC,
            recommendationSettings.BayesianMRatio,
            recommendationSettings.OscarWinPoints,
            recommendationSettings.OscarNomPoints,
            recommendationSettings.GgWinPoints,
            recommendationSettings.GgNomPoints);

        var candidateIds = candidates.Select(candidate => candidate.ImdbId).ToArray();
        phaseTimer.Restart();
        var oscarEvents = await ParticipatingOscars()
            .Where(nomination => mediaType == RecommendationMediaTypes.Movie
                && nomination.OscarMovie != null
                && nomination.OscarMovie.ImdbId != null
                && candidateIds.Contains(nomination.OscarMovie.ImdbId))
            .Select(nomination => new AwardEventReference(
                nomination.OscarMovie!.ImdbId!,
                "oscar",
                nomination.CanonicalCategory,
                nomination.Category,
                nomination.Ceremony,
                nomination.IsWinner))
            .ToListAsync(cancellationToken);
        oscarEvents.AddRange(await archived.Where(row => candidateIds.Contains(row.ImdbId))
            .Select(row => new AwardEventReference(row.ImdbId, row.Source, row.Key, row.Category, row.Edition, row.Winner)).ToListAsync(cancellationToken));
        var goldenGlobeEvents = await ParticipatingGlobes()
            .Where(nomination => nomination.GoldenGlobeTitle != null
                && nomination.GoldenGlobeTitle.NomineeType == mediaType
                && nomination.GoldenGlobeTitle.ImdbId != null
                && nomination.GoldenGlobeTitle.ImdbTitle != null
                && nomination.GoldenGlobeTitle.ImdbTitle.MediaType == mediaType
                && candidateIds.Contains(nomination.GoldenGlobeTitle.ImdbId))
            .Select(nomination => new AwardEventReference(
                nomination.GoldenGlobeTitle!.ImdbId!,
                "golden_globes",
                nomination.Award.CategoryKey,
                nomination.Award.Name,
                nomination.GoldenGlobeTitle.Year,
                nomination.Winner))
            .ToListAsync(cancellationToken);
        LogStage(
            traceId,
            mediaType,
            "award-event-queries",
            phaseTimer,
            candidateCount: candidates.Count,
            oscarEventCount: oscarEvents.Count,
            goldenGlobeEventCount: goldenGlobeEvents.Count);

        phaseTimer.Restart();
        var awardEventsByImdbId = oscarEvents.Concat(goldenGlobeEvents)
            .GroupBy(awardEvent => awardEvent.ImdbId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<MovieRecommendationAwardEvent>)group
                    .Select(awardEvent => new MovieRecommendationAwardEvent(
                        awardEvent.AwardSource,
                        awardEvent.CategoryKey,
                        awardEvent.CategoryName,
                        awardEvent.EventId,
                        awardEvent.IsWinner))
                    .ToArray());
        LogStage(
            traceId,
            mediaType,
            "award-event-grouping",
            phaseTimer,
            candidateCount: candidates.Count,
            oscarEventCount: oscarEvents.Count,
            goldenGlobeEventCount: goldenGlobeEvents.Count);

        phaseTimer.Restart();
        var awardWeights = await (await dbContext.AwardCategories.AnyAsync(cancellationToken)
            ? from binding in dbContext.AwardCategoryWeightBindings
              join category in dbContext.AwardCategories on binding.CategoryId equals category.Id
              join weight in dbContext.RecommendationAwardWeights on binding.WeightId equals weight.Id
              select new MovieRecommendationAwardWeight(category.Source, category.StableKey, weight.WinPoints,
                  weight.NominationPoints, weight.IsOverride)
            : dbContext.RecommendationAwardWeights.Select(weight => new MovieRecommendationAwardWeight(weight.AwardSource,
                weight.CategoryKey, weight.WinPoints, weight.NominationPoints, weight.IsOverride)))
            .ToListAsync(cancellationToken);
        LogStage(traceId, mediaType, "award-weight-query", phaseTimer, awardWeightCount: awardWeights.Count);

        phaseTimer.Restart();
        var scoredCandidates = candidates
            .Select(candidate =>
            {
                var awardEvents = awardEventsByImdbId.GetValueOrDefault(candidate.ImdbId)
                    ?? Array.Empty<MovieRecommendationAwardEvent>();
                var periodMedianVotes = periodDataByImdbId.TryGetValue(candidate.ImdbId, out var periodData)
                    ? periodData.PeriodMedianVotes
                    : MovieRecommendationScorer.FallbackPeriodMedianVotes;
                var normalizedVoteWeight = mediaType == RecommendationMediaTypes.Movie
                    ? candidate.NormalizedVoteWeight
                    : periodData?.NormalizedVoteWeight ?? candidate.NormalizedVoteWeight;
                var scoringCandidate = new MovieRecommendationCandidate(
                    candidate.ImdbId,
                    candidate.Title,
                    candidate.Year,
                    candidate.ImdbRating,
                    candidate.ImdbVotes,
                    normalizedVoteWeight,
                    candidate.PosterUrl,
                    candidate.Genres,
                    awardEvents,
                    periodMedianVotes);
                var score = MovieRecommendationScorer.Score(
                    scoringCandidate,
                    scoringSettings,
                    tasteProfile,
                    awardWeights,
                    coefficients);
                return new RecommendationResponse(
                    candidate.ImdbId,
                    candidate.Title,
                    candidate.Year,
                    candidate.MediaType,
                    ratingsByImdbId.ContainsKey(candidate.ImdbId),
                    candidate.ImdbRating,
                    candidate.ImdbVotes,
                    candidate.PosterUrl,
                    candidate.Genres,
                    candidate.Metascore,
                    candidate.Countries,
                    candidate.Director,
                    candidate.Plot,
                    candidate.Runtime,
                    candidate.Awards,
                    candidate.BoxOffice,
                    score.RatingComponent,
                    score.PopularityComponent,
                    score.AwardComponent,
                    score.RatingWeight,
                    score.VotesWeight,
                    score.AwardsWeight,
                    score.FinalScore,
                    score.AwardEvents
                        .Select(awardEvent => new RecommendationAwardEventResponse(
                            awardEvent.AwardSource,
                            awardEvent.CategoryKey,
                            awardEvent.CategoryName,
                            awardEvent.AwardSource == "oscar" ? awardEvent.EventId : null,
                            awardEvent.AwardSource == "golden_globes" ? awardEvent.EventId : null,
                            awardEvent.Outcome,
                            awardEvent.BasePoints,
                            awardEvent.TasteMultiplier,
                            awardEvent.AdjustedPoints))
                        .ToArray());
            })
            .OrderByDescending(recommendation => recommendation.FinalScore)
            .ThenBy(recommendation => recommendation.ImdbId, StringComparer.Ordinal)
            .ToArray();
        LogStage(
            traceId,
            mediaType,
            "scoring-and-sort",
            phaseTimer,
            candidateCount: candidates.Count,
            scoredCount: scoredCandidates.Length);

        await transaction.CommitAsync(cancellationToken);
        return CreatePage(
            scoredCandidates.Skip((page - 1) * pageSize).Take(pageSize).ToArray(),
            page,
            pageSize,
            scoredCandidates.Length,
            yearBounds);
    }

    private void LogStage(
        string traceId,
        string mediaType,
        string stage,
        Stopwatch timer,
        int? candidateCount = null,
        int? ratingCount = null,
        int? ratedAwardCount = null,
        int? voteInputCount = null,
        int? normalizedTitleCount = null,
        int? oscarEventCount = null,
        int? goldenGlobeEventCount = null,
        int? awardWeightCount = null,
        int? scoredCount = null) =>
        logger.LogInformation(
            "Recommendation stage completed. TraceId={TraceId} MediaType={MediaType} Stage={Stage} ElapsedMilliseconds={ElapsedMilliseconds} CandidateCount={CandidateCount} RatingCount={RatingCount} RatedAwardCount={RatedAwardCount} VoteInputCount={VoteInputCount} NormalizedTitleCount={NormalizedTitleCount} OscarEventCount={OscarEventCount} GoldenGlobeEventCount={GoldenGlobeEventCount} AwardWeightCount={AwardWeightCount} ScoredCount={ScoredCount}",
            traceId,
            mediaType,
            stage,
            timer.ElapsedMilliseconds,
            candidateCount,
            ratingCount,
            ratedAwardCount,
            voteInputCount,
            normalizedTitleCount,
            oscarEventCount,
            goldenGlobeEventCount,
            awardWeightCount,
            scoredCount);

    public async Task<bool> MarkWatchedAsync(
        long userId,
        string imdbId,
        string mediaType,
        int rating,
        CancellationToken cancellationToken)
    {
        if (!RecommendationMediaTypes.IsSupported(mediaType))
        {
            throw ValidationError("mediaType", "MediaType must be movie or series.");
        }

        if (rating is < 1 or > 10)
        {
            throw ValidationError("rating", "Rating must be between 1 and 10.");
        }

        var existingRating = await dbContext.PersonalRatings
            .AsNoTracking()
            .Where(item => item.UserId == userId && item.ImdbId == imdbId)
            .Select(item => new { item.Rating, item.IsManuallyAdded })
            .SingleOrDefaultAsync(cancellationToken);
        if (existingRating is not null)
        {
            return existingRating.IsManuallyAdded && existingRating.Rating == rating;
        }

        var isEligible = await GetEligibleCandidatesQuery(userId, mediaType)
            .AnyAsync(title => title.ImdbId == imdbId, cancellationToken);
        if (!isEligible)
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow;
        dbContext.PersonalRatings.Add(new PersonalRating
        {
            UserId = userId,
            ImdbId = imdbId,
            Rating = rating,
            DateRated = DateOnly.FromDateTime(now.UtcDateTime),
            IsManuallyAdded = true,
            UpdatedAt = now
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<string>> GetGenresAsync(
        string? mediaType,
        CancellationToken cancellationToken)
    {
        mediaType ??= RecommendationMediaTypes.Movie;
        if (!RecommendationMediaTypes.IsSupported(mediaType))
        {
            throw ValidationError("mediaType", "MediaType must be movie or series.");
        }

        return await dbContext.ImdbTitles
            .AsNoTracking()
            .Where(title => title.MediaType == mediaType)
            .SelectMany(title => title.Genres)
            .Where(genre => genre != string.Empty)
            .Distinct()
            .OrderBy(genre => genre)
            .ToListAsync(cancellationToken);
    }

    private IQueryable<AwardNominationEntity> ParticipatingRegistry() =>
        from nomination in dbContext.AwardNominations.AsNoTracking()
        join participation in dbContext.AwardCategoryParticipation on nomination.CategoryId equals participation.CategoryId
        where participation.Enabled
        select nomination;

    private IQueryable<OscarNomination> ParticipatingOscars() => dbContext.OscarNominations.AsNoTracking()
        .Where(nomination => !dbContext.AwardCategories.Any()
            || ParticipatingRegistry().Any(anchor => anchor.OscarNominationId == nomination.Id));

    private IQueryable<GoldenGlobeNomination> ParticipatingGlobes() => dbContext.GoldenGlobeNominations.AsNoTracking()
        .Where(nomination => !dbContext.AwardCategories.Any()
            || ParticipatingRegistry().Any(anchor => anchor.GoldenGlobeNominationId == nomination.Id));

    private IQueryable<ImdbTitle> GetEligibleCandidatesQuery(
        long userId,
        string mediaType,
        bool excludeWatched = true)
    {
        var oscars = ParticipatingOscars();
        var globes = ParticipatingGlobes();
        var archived = MediaDock.Api.Awards.ArchivedAwardQuery.Linked(dbContext, mediaType);
        return dbContext.ImdbTitles
            .AsNoTracking()
            .Where(title => title.MetadataStatus == ImdbTitleEnrichmentStatusValues.Enriched
                && title.MediaType == mediaType
                && title.TitleText != null
                && title.TitleText.Trim() != string.Empty
                && title.ImdbRating.HasValue
                && (!excludeWatched || !dbContext.PersonalRatings.Any(rating =>
                    rating.UserId == userId && rating.ImdbId == title.ImdbId))
                && !dbContext.UserIgnoredMovies.Any(ignored =>
                    ignored.UserId == userId && ignored.ImdbId == title.ImdbId)
                && !dbContext.ImdbFavoriteMovies.Any(favorite =>
                    favorite.UserId == userId && favorite.ImdbId == title.ImdbId)
                && ((mediaType == RecommendationMediaTypes.Movie
                        && oscars.Any(nomination =>
                            nomination.OscarMovie != null && nomination.OscarMovie.ImdbId == title.ImdbId))
                    || archived.Any(row => row.ImdbId == title.ImdbId)
                    || globes.Any(nomination =>
                        nomination.GoldenGlobeTitle != null
                        && nomination.GoldenGlobeTitle.NomineeType == mediaType
                        && nomination.GoldenGlobeTitle.ImdbId == title.ImdbId
                        && nomination.GoldenGlobeTitle.ImdbTitle != null
                        && nomination.GoldenGlobeTitle.ImdbTitle.MediaType == mediaType)));
    }

    private static PageResponse<RecommendationResponse> CreatePage(
        IReadOnlyList<RecommendationResponse> items,
        int page,
        int pageSize,
        int totalCount,
        YearBounds? yearBounds = null) =>
        new(items, page, pageSize, totalCount, totalCount == 0 ? 0 : (totalCount + pageSize - 1) / pageSize, yearBounds);

    private static ApiValidationException ValidationError(string field, string message) =>
        new(new Dictionary<string, string[]> { [field] = [message] });

    private sealed record CandidateTitle(
        string ImdbId,
        string Title,
        int? Year,
        string MediaType,
        decimal ImdbRating,
        long? ImdbVotes,
        double NormalizedVoteWeight,
        string? PosterUrl,
        string[] Genres,
        decimal? Metascore,
        string[] Countries,
        string? Director,
        string? Plot,
        string? Runtime,
        string? Awards,
        string? BoxOffice);

    private sealed record UserRating(string ImdbId, int Rating);

    private sealed record RatedWinnerReference(string ImdbId, string AwardSource, string CategoryKey);

    private sealed record AwardEventReference(
        string ImdbId,
        string AwardSource,
        string CategoryKey,
        string CategoryName,
        int EventId,
        bool IsWinner);
}