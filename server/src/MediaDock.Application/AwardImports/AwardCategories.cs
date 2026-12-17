namespace MediaDock.Application.AwardImports;

public sealed record AwardCategory
{
    public string Source { get; }
    public string Key { get; }

    public AwardCategory(string source, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key == "award_other") throw new ArgumentException("Fallback is not a category.", nameof(key));
        Source = source;
        Key = key;
    }
}

public sealed record CategoryAlias(AwardCategory Target, string Adapter, string Raw, string Decision,
    string? VerifiedId = null, int? From = null, int? Through = null);

public sealed class AwardCategories
{
    private readonly List<CategoryAlias> aliases = [];

    public AwardCategories(IEnumerable<CategoryAlias> revisions)
    {
        foreach (var alias in revisions)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(alias.Adapter);
            ArgumentException.ThrowIfNullOrWhiteSpace(alias.Raw);
            ArgumentException.ThrowIfNullOrWhiteSpace(alias.Decision);
            if (alias.VerifiedId != null) ArgumentException.ThrowIfNullOrWhiteSpace(alias.VerifiedId);
            if (alias.From > alias.Through) throw new ArgumentException("Invalid edition range.");
            if (aliases.Any(previous => previous.Target.Source == alias.Target.Source && previous.Adapter == alias.Adapter
                && previous.Target != alias.Target && !(previous.Through < alias.From || alias.Through < previous.From)
                && (previous.Raw == alias.Raw || alias.VerifiedId != null && previous.VerifiedId == alias.VerifiedId)))
                throw new InvalidOperationException("Conflicting category alias.");
            aliases.Add(alias);
        }
    }

    public AwardCategory? Resolve(string source, string adapter, int edition, string raw, string? verifiedId = null)
    {
        var matches = aliases.Where(alias => alias.Target.Source == source && alias.Adapter == adapter
            && !(edition < alias.From || edition > alias.Through)
            && (alias.Raw == raw || verifiedId != null && alias.VerifiedId == verifiedId)).ToArray();
        if (verifiedId != null && matches.Any(alias => alias.Raw == raw && alias.VerifiedId != null)
            && !matches.Any(alias => alias.Raw == raw && alias.VerifiedId == verifiedId))
            throw new InvalidOperationException("Category ID contradicts name.");
        return matches.Select(alias => alias.Target).Distinct().SingleOrDefault();
    }

    public static IEnumerable<CategoryAlias> ApprovedAliases()
    {
        static CategoryAlias Globe(string key, string raw) => new(new("golden_globes", key), "legacy", raw, "2026-12-17");
        yield return Globe("director_motion_picture", "Best Director - Motion Picture");
        yield return Globe("original_score_motion_picture", "Best Original Score - Motion Picture");
        yield return Globe("original_song_motion_picture", "Best Original Song - Motion Picture");
        foreach (var actor in new[] { "Female", "Male" })
        {
            var prefix = actor.ToLowerInvariant() + "_";
            var label = $"Best Performance by a {actor} Actor in a ";
            yield return Globe(prefix + "limited_anthology_tv_movie", label + "Limited Series, Anthology Series or Motion Picture Made for Television");
            yield return Globe(prefix + "motion_picture_drama", label + "Motion Picture - Drama");
            yield return Globe(prefix + "motion_picture_musical_comedy", label + "Motion Picture - Musical or Comedy");
            yield return Globe(prefix + "supporting_motion_picture", label + "Supporting Role in Any Motion Picture");
            yield return Globe(prefix + "supporting_tv", label + "Supporting Role on Television");
            yield return Globe(prefix + "tv_series_drama", label + "Television Series - Drama");
            yield return Globe(prefix + "tv_series_musical_comedy", label + "Television Series - Musical or Comedy");
        }
        const string foreign = "foreign_film_foreign_language";
        yield return Globe(foreign, "Best Motion Picture - Non-English Language");
        yield return Globe(foreign, "Best Motion Picture \u2013 Non-English Language");
        yield return Globe(foreign, "Foreign Film - Foreign Language");
        static CategoryAlias Writing(string key, string raw) => new(new("oscar", $"WRITING ({key} Screenplay)"), "legacy", $"WRITING ({raw})", "2026-12-17");
        yield return Writing("Adapted", "Adapted Screenplay");
        yield return Writing("Adapted", "Screenplay Based on Material Previously Produced or Published");
        yield return Writing("Adapted", "Screenplay Based on Material from Another Medium");
        yield return Writing("Original", "Original Screenplay");
        yield return Writing("Original", "Screenplay Written Directly for the Screen");
    }
}