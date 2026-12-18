using MediaDock.Application.AwardImports;
using MediaDock.Application.Recommendations;

namespace MediaDock.UnitTests;

public class AwardImportParticipationTests
{
    private static readonly MovieRecommendationScoringSettings Defaults = new(6, .1m, 3, 1, 2, .5m);

    [Theory]
    [InlineData("WRITING (Adapted Screenplay)", "WRITING (ADAPTED SCREENPLAY)")]
    [InlineData("WRITING (Original Screenplay)", "WRITING (ORIGINAL SCREENPLAY)")]
    public void WritingEditsKeepOnePhysicalRow(string key, string stored)
    {
        var category = new AwardCategory("oscar", key);
        var row = new MovieRecommendationAwardWeight("oscar", stored, 3, 1, false);
        var policy = new AwardParticipation([row]);
        Assert.Equal(row with { CategoryKey = key }, policy.Settings(Defaults).Single(rate => rate.CategoryKey == key));
        Assert.Throws<InvalidOperationException>(() => new AwardParticipation([row with { IsOverride = true }]));
        Assert.Throws<InvalidOperationException>(() => new AwardParticipation([row, row with { CategoryKey = key }]));
        Assert.Throws<InvalidOperationException>(() => policy.Register(new("oscar", stored)));
        policy.SetOverride(category, (8, 4));
        Assert.Equal(new MovieRecommendationAwardWeight("oscar", stored, 8, 4), Assert.Single(policy.StoredRows));
        Assert.Equal(8, policy.Settings(Defaults).Single(rate => rate.CategoryKey == key).WinPoints);
        policy.SetOverride(category, null);
        Assert.Equal(5, policy.Settings(Defaults with { OscarWinPoints = 5 }).Single(rate => rate.CategoryKey == key).WinPoints);
    }

    [Fact]
    public void SeedsAndNewCategoriesAreIndependentOfFallback()
    {
        var policy = new AwardParticipation([new("golden_globes", "award_other", 9, 9)]);
        var settings = policy.Settings(Defaults);
        Assert.Equal(34, settings.Length);
        Assert.Equal(17, settings.Count(rate => policy.Participates(new(rate.AwardSource, rate.CategoryKey))));
        foreach (var alias in AwardCategories.ApprovedAliases().Where(alias => alias.Target.Source == "golden_globes"
            && alias.Target.Key != "foreign_film_foreign_language"))
        {
            Assert.False(policy.Participates(alias.Target));
            Assert.Throws<InvalidOperationException>(() => policy.ValidateLegacyFacts([alias.Target]));
            Assert.Contains(new MovieRecommendationAwardWeight("golden_globes", alias.Target.Key, 2, .5m, false), settings);
        }
        var other = new AwardCategory("oscar", "television_movie");
        policy.Register(other);
        policy.Toggle(other);
        policy.Toggle(new("golden_globes", other.Key));
        Assert.True(policy.Participates(other));
        Assert.Equal(settings, policy.Settings(Defaults).Take(34));
    }

    [Fact]
    public void HistoryIsIndependentOfCandidatesTasteAndScore()
    {
        var disabled = new AwardCategory("golden_globes", "director_motion_picture");
        var active = new AwardCategory("oscar", "BEST PICTURE");
        var policy = new AwardParticipation([]);
        var win = new AwardAssociation(active, "mixed", "movie", "movie", 1, true);
        AwardAssociation[] history = [win, win with { Winner = false }, win with { Edition = 2 },
            win with { Category = disabled }, win with { Category = disabled, ImdbId = "only" },
            win with { ImdbId = "only", MetadataType = "series" }, win with { ImdbId = "only", ArchiveCopy = true }];
        var projection = policy.Project(history, "movie", new Dictionary<string, int> { ["mixed"] = 8, ["only"] = 8 });
        Assert.Equal(2, history.Count(fact => fact.Category == disabled));
        Assert.False(projection.Qualifies("only", true, false, false));
        Assert.False(projection.Qualifies("only", true, false, true));
        Assert.Empty(projection.Events("only"));
        Assert.False(projection.Qualifies("mixed", true, true, false));
        Assert.True(projection.Qualifies("mixed", true, true, true));
        Assert.Equal(1, Assert.Single(projection.Taste.Categories).Value.RatedMovieCount);
        var score = MovieRecommendationScorer.Score(new("mixed", "title", 2025, 7, 100, 1, null, [], projection.Events("mixed")),
            Defaults, projection.Taste, policy.Settings(Defaults), new(0, 0, 1));
        Assert.Equal(2, score.AwardEvents.Count);
        Assert.Equal(6, score.AwardComponent);
    }

    [Fact]
    public void ZeroOverrideStillQualifiesWithoutPersonalRating()
    {
        var category = new AwardCategory("golden_globes", "best_performance_in_stand_up_comedy_on_television");
        var policy = new AwardParticipation([new(category.Source, category.Key, 0, 0)]);
        var projection = policy.Project([new(category, "title", "series", "series", 1, true)], "series", new Dictionary<string, int>());
        Assert.True(projection.Qualifies("title", true, false, false));
        Assert.False(projection.Qualifies("title", false, false, true));
        Assert.Equal(0, policy.Settings(Defaults).Single(rate => rate.CategoryKey == category.Key).WinPoints);
    }

    [Fact]
    public void MigrationPreflightKeepsFallbackAwardsSeparateAndWritingBindingsInherited()
    {
        var first = new LegacyGlobeAward(1, "Best Director - Motion Picture", "award_other");
        var second = new LegacyGlobeAward(2, "Best Original Song - Motion Picture", "award_other");
        var writing = new OscarLegacyRow(3, "stored", 4, false, 98, "Writing", "WRITING (Adapted Screenplay)",
            "WRITING (Adapted Screenplay)", "Author", "Author", "nm1", "", "imdb:tt1", "Film", 2025, "tt1");
        MovieRecommendationAwardWeight[] weights = [new("oscar", "WRITING (ADAPTED SCREENPLAY)", 3, 1, false)];
        var plan = AwardMigrationPreflight.Prepare([first, second], [], [writing], weights);
        Assert.Equal(34, plan.Categories.Count);
        Assert.NotEqual(plan.GlobeAwards[0].Category, plan.GlobeAwards[1].Category);
        Assert.All(plan.GlobeAwards, binding => Assert.False(plan.Categories.Single(seed => seed.Category == binding.Category).Participates));
        var writingSeed = plan.Categories.Single(seed => seed.Category.Key == writing.CanonicalCategory);
        Assert.True(writingSeed.Participates);
        Assert.Equal("WRITING (ADAPTED SCREENPLAY)", writingSeed.WeightKey);
        Assert.Throws<InvalidOperationException>(() => AwardMigrationPreflight.Prepare([first, second], [], [writing], []));
        Assert.Throws<InvalidOperationException>(() => AwardMigrationPreflight.Prepare([first, second], [], [writing],
            [weights[0] with { IsOverride = true }]));
        Assert.Throws<InvalidOperationException>(() => AwardMigrationPreflight.Prepare([first, second], [], [writing],
            [weights[0] with { WinPoints = 4 }]));
    }

    [Fact]
    public void MigrationPreflightBlocksUnknownFallbackFactsAndConflictingAliases()
    {
        var award = new LegacyGlobeAward(1, "Best Director - Motion Picture", "award_other");
        var nomination = new GlobeLegacyRow(2, "stored", 3, false, 1, award.RawName, award.CategoryKey, "Film", 2026, "movie");
        Assert.Throws<InvalidOperationException>(() => AwardMigrationPreflight.Prepare([award], [], [nomination], []));
        Assert.Throws<InvalidOperationException>(() => AwardMigrationPreflight.Prepare([award with { RawName = "Unknown" }], [], [], []));
        Assert.Throws<InvalidOperationException>(() => AwardMigrationPreflight.Prepare([award], [], [],
            [new("golden_globes", "award_other", 9, 9)]));
        Assert.Throws<InvalidOperationException>(() => AwardMigrationPreflight.Prepare([award],
            [new(new("golden_globes", "different"), "legacy", award.RawName, "original")], [], []));
        Assert.Throws<InvalidOperationException>(() => AwardMigrationPreflight.Prepare([award],
            [new(new("golden_globes", "director_motion_picture"), "legacy", award.RawName, "original", From: 2020)], [], []));
        Assert.Throws<InvalidOperationException>(() => AwardMigrationPreflight.Prepare([award],
            [new(new("golden_globes", "different"), "legacy", "BEST DIRECTOR: MOTION PICTURE", "original")], [], []));
    }
}