using MediaDock.Application.AwardImports;

namespace MediaDock.UnitTests;

public class AwardImportCategoryTests
{
    [Fact]
    public void LegacyCrosswalkMatchesApprovedDecisions()
    {
        var resolver = new AwardCategories(AwardCategories.ApprovedAliases());
        Dictionary<string, string> globes = new()
        {
            ["Best Director - Motion Picture"] = "director_motion_picture",
            ["Best Original Score - Motion Picture"] = "original_score_motion_picture",
            ["Best Original Song - Motion Picture"] = "original_song_motion_picture",
            ["Best Performance by a Female Actor in a Limited Series, Anthology Series or Motion Picture Made for Television"] = "female_limited_anthology_tv_movie",
            ["Best Performance by a Male Actor in a Limited Series, Anthology Series or Motion Picture Made for Television"] = "male_limited_anthology_tv_movie",
            ["Best Performance by a Female Actor in a Motion Picture - Drama"] = "female_motion_picture_drama",
            ["Best Performance by a Male Actor in a Motion Picture - Drama"] = "male_motion_picture_drama",
            ["Best Performance by a Female Actor in a Motion Picture - Musical or Comedy"] = "female_motion_picture_musical_comedy",
            ["Best Performance by a Male Actor in a Motion Picture - Musical or Comedy"] = "male_motion_picture_musical_comedy",
            ["Best Performance by a Female Actor in a Supporting Role in Any Motion Picture"] = "female_supporting_motion_picture",
            ["Best Performance by a Male Actor in a Supporting Role in Any Motion Picture"] = "male_supporting_motion_picture",
            ["Best Performance by a Female Actor in a Supporting Role on Television"] = "female_supporting_tv",
            ["Best Performance by a Male Actor in a Supporting Role on Television"] = "male_supporting_tv",
            ["Best Performance by a Female Actor in a Television Series - Drama"] = "female_tv_series_drama",
            ["Best Performance by a Male Actor in a Television Series - Drama"] = "male_tv_series_drama",
            ["Best Performance by a Female Actor in a Television Series - Musical or Comedy"] = "female_tv_series_musical_comedy",
            ["Best Performance by a Male Actor in a Television Series - Musical or Comedy"] = "male_tv_series_musical_comedy",
            ["Best Motion Picture - Non-English Language"] = "foreign_film_foreign_language",
            ["Best Motion Picture \u2013 Non-English Language"] = "foreign_film_foreign_language",
            ["Foreign Film - Foreign Language"] = "foreign_film_foreign_language"
        };
        foreach (var (raw, key) in globes)
            Assert.Equal(key, resolver.Resolve("golden_globes", "legacy", 2026, raw)?.Key);
        const string adapted = "WRITING (Adapted Screenplay)";
        const string original = "WRITING (Original Screenplay)";
        foreach (var raw in new[] { adapted, "WRITING (Screenplay Based on Material Previously Produced or Published)",
            "WRITING (Screenplay Based on Material from Another Medium)" })
            Assert.Equal(adapted, resolver.Resolve("oscar", "legacy", 2026, raw)?.Key);
        foreach (var raw in new[] { original, "WRITING (Screenplay Written Directly for the Screen)" })
            Assert.Equal(original, resolver.Resolve("oscar", "legacy", 2026, raw)?.Key);
    }

    [Fact]
    public void ApprovedLabelsAreExactAndSourceScoped()
    {
        var labels = AwardCategories.ApprovedAliases().ToArray();
        var resolver = new AwardCategories(labels);
        Assert.Equal(25, labels.Select(alias => alias.Raw).Distinct().Count());
        Assert.Equal(17, labels.GroupBy(alias => alias.Target).Count(group => group.Count() == 1));
        foreach (var alias in labels)
        {
            Assert.Equal(alias.Target, resolver.Resolve(alias.Target.Source, "legacy", 2026, alias.Raw));
            Assert.Null(resolver.Resolve(alias.Target.Source, "legacy", 2026, alias.Raw + " "));
            Assert.Null(resolver.Resolve("other", "legacy", 2026, alias.Raw));
        }
        Assert.Throws<ArgumentException>(() => new AwardCategory("oscar", "award_other"));
    }

    [Fact]
    public void OverlappingNamesAndIdsCannotDisagree()
    {
        var first = new CategoryAlias(new("oscar", "first"), "imdb", "Name", "review", "1", Through: 2025);
        var second = first with { Target = new("oscar", "second"), VerifiedId = "2", From = 2025, Through = null };
        Assert.Throws<InvalidOperationException>(() => new AwardCategories([first, second]));
        Assert.Throws<InvalidOperationException>(() => new AwardCategories([first, second with { Raw = "Other", VerifiedId = "1" }]));
        var resolver = new AwardCategories([first, second with { From = 2026 }, second with { Raw = "Other" }]);
        Assert.Equal(second.Target, resolver.Resolve("oscar", "imdb", 2026, "Name"));
        Assert.Equal(first.Target, resolver.Resolve("oscar", "imdb", 2025, "Unknown", "1"));
        Assert.Throws<InvalidOperationException>(() => resolver.Resolve("oscar", "imdb", 2025, "Name", "2"));
    }
}