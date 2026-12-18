using MediaDock.Application.Recommendations;

namespace MediaDock.Application.AwardImports;

public sealed record AwardAssociation(AwardCategory Category, string ImdbId, string Media, string MetadataType,
    int Edition, bool Winner, bool ArchiveCopy = false);

public sealed class AwardParticipation
{
    private static readonly Dictionary<string, string> Writing = new()
    {
        ["WRITING (Adapted Screenplay)"] = "WRITING (ADAPTED SCREENPLAY)",
        ["WRITING (Original Screenplay)"] = "WRITING (ORIGINAL SCREENPLAY)"
    };

    private readonly Dictionary<AwardCategory, bool> enabled = new();
    private readonly Dictionary<(string Source, string Key), MovieRecommendationAwardWeight> rows;

    public AwardParticipation(IEnumerable<MovieRecommendationAwardWeight> legacyRows)
    {
        rows = legacyRows.ToDictionary(row => (row.AwardSource, row.CategoryKey));
        foreach (var (canonical, stored) in Writing)
        {
            if (rows.ContainsKey(("oscar", canonical)) || rows.GetValueOrDefault(("oscar", stored)) is { IsOverride: true })
                throw new InvalidOperationException("Review conflicting WRITING settings before binding.");
        }
        foreach (var key in new[] { "BEST PICTURE", "DIRECTING", "CINEMATOGRAPHY" }.Concat(Writing.Keys))
            enabled.Add(new("oscar", key), true);
        foreach (var key in new[]
        {
            "best_television_limited_series_anthology_series_or_motion_picture_made_for_television",
            "best_television_series_musical_or_comedy", "best_television_series_drama",
            "best_motion_picture_musical_or_comedy", "best_motion_picture_drama",
            "television_special_variety_or_musical", "best_motion_picture_animated",
            "foreign_film_foreign_language", "cinematic_and_box_office_achievement",
            "best_screenplay_motion_picture", "best_performance_in_stand_up_comedy_on_television", "television_movie"
        }) enabled.Add(new("golden_globes", key), true);
        foreach (var alias in AwardCategories.ApprovedAliases())
        {
            if (enabled.ContainsKey(alias.Target)) continue;
            if (rows.GetValueOrDefault(StorageKey(alias.Target)) is { IsOverride: true })
                throw new InvalidOperationException("Review customized Globe category before seeding.");
            Register(alias.Target);
        }
    }

    public void ValidateLegacyFacts(IEnumerable<AwardCategory> categories)
    {
        if (categories.Any(category => !enabled.GetValueOrDefault(category)))
            throw new InvalidOperationException("Existing facts require an approved participation seed.");
    }

    public void Register(AwardCategory category)
    {
        if (category.Source == "oscar" && Writing.ContainsValue(category.Key))
            throw new InvalidOperationException("WRITING settings row already bound.");
        enabled.Add(category, false);
    }

    internal static (string Source, string Key) StorageKey(AwardCategory category) =>
        (category.Source, category.Source == "oscar" ? Writing.GetValueOrDefault(category.Key, category.Key) : category.Key);

    public IReadOnlyCollection<MovieRecommendationAwardWeight> StoredRows => rows.Values;
    public IReadOnlyCollection<AwardCategory> Categories => enabled.Keys;
    public bool Participates(AwardCategory category) => enabled[category];

    public void Toggle(AwardCategory category) => enabled[category] = !enabled[category];

    public void SetOverride(AwardCategory category, (decimal Win, decimal Nom)? points)
    {
        if (!enabled.ContainsKey(category)) throw new ArgumentException("Unknown category.");
        var key = StorageKey(category);
        if (points is { } rates)
        {
            if (rates.Win < 0 || rates.Nom < 0) throw new ArgumentOutOfRangeException(nameof(points));
            rows[key] = new(key.Source, key.Key, rates.Win, rates.Nom);
        }
        else if (rows.TryGetValue(key, out var row)) rows[key] = row with { IsOverride = false };
    }

    public MovieRecommendationAwardWeight[] Settings(MovieRecommendationScoringSettings defaults) =>
        enabled.Keys.Select(category => rows.GetValueOrDefault(StorageKey(category)) is { IsOverride: true } row
            ? row with { CategoryKey = category.Key }
            : new MovieRecommendationAwardWeight(category.Source, category.Key,
                MovieRecommendationScorer.GetDefaultAwardPoints(category.Source, true, defaults),
                MovieRecommendationScorer.GetDefaultAwardPoints(category.Source, false, defaults), false)).ToArray();

    public AwardProjection Project(IEnumerable<AwardAssociation> history, string media, IReadOnlyDictionary<string, int> ratings) =>
        new(history.Where(fact => !fact.ArchiveCopy && fact.Media == media && fact.MetadataType == media
            && (media == "movie" || media == "series" && fact.Category.Source == "golden_globes")
            && !string.IsNullOrWhiteSpace(fact.ImdbId) && enabled.GetValueOrDefault(fact.Category)), ratings);
}

public sealed class AwardProjection
{
    private readonly ILookup<string, AwardAssociation> events;
    public MovieRecommendationTasteProfile Taste { get; }

    internal AwardProjection(IEnumerable<AwardAssociation> eligible, IReadOnlyDictionary<string, int> ratings)
    {
        events = eligible.ToLookup(fact => fact.ImdbId);
        Taste = MovieRecommendationScorer.BuildTasteProfile(ratings.Values.ToArray(), events
            .Where(group => ratings.ContainsKey(group.Key))
            .SelectMany(group => group.Select(fact => new MovieRecommendationRatedAwardMovie(group.Key,
                fact.Category.Source, fact.Category.Key, ratings[group.Key]))).Distinct().ToArray());
    }

    public bool Qualifies(string imdbId, bool metadataReady, bool watched, bool includeWatched) =>
        metadataReady && (includeWatched || !watched) && events.Contains(imdbId);

    public MovieRecommendationAwardEvent[] Events(string imdbId) => events[imdbId].Select(fact =>
        new MovieRecommendationAwardEvent(fact.Category.Source, fact.Category.Key, fact.Category.Key, fact.Edition, fact.Winner)).ToArray();
}