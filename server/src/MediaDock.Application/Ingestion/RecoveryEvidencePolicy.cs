using MediaDock.Application.Matching;
using MediaDock.Application.Metadata;
using MediaDock.Application.Parsing;

namespace MediaDock.Application.Ingestion;

public static class RecoveryEvidencePolicy
{
    public static MatchDecision EvaluateExplicitAlias(
        string rawTitle,
        string feedType,
        MetadataDetails candidate,
        bool uniquenessEstablished,
        IReadOnlyCollection<string?>? excludedCountries = null,
        IReadOnlyCollection<string?>? excludedGenres = null)
    {
        ArgumentNullException.ThrowIfNull(rawTitle);
        ArgumentNullException.ThrowIfNull(feedType);
        ArgumentNullException.ThrowIfNull(candidate);

        if (!uniquenessEstablished || !ImdbIdNormalizer.IsValid(candidate.ImdbId))
        {
            return Review("recovery_candidate_unverified");
        }

        var sourceType = MatchPolicy.NormalizeSourceType(feedType);
        if (sourceType == SourceType.Unknown)
        {
            return Review(MatchReasonCodes.SourceTypeUnknown);
        }

        var parsed = RutrackerTitleParser.Parse(rawTitle, feedType);
        var aliases = RutrackerTitleParser.ExtractRecoveryCandidates(rawTitle, feedType);
        if (aliases.Count == 0 || MatchPolicy.VerifyTitle(parsed with { Candidates = aliases }, candidate.Title).Status
            != MatchDecisionStatus.Accepted)
        {
            return Review("recovery_alias_unconfirmed");
        }

        var decision = MatchPolicy.Evaluate(
            feedType,
            candidate.SourceType,
            candidate.MediaType,
            parsed.Year,
            candidate.Year,
            candidate.BroadcastRange,
            candidate.Countries,
            candidate.Genres,
            excludedCountries,
            excludedGenres);
        if (decision.Status != MatchDecisionStatus.Accepted)
        {
            return decision;
        }

        if (candidate.Title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length < 2)
        {
            return Review("recovery_title_requires_review");
        }

        if (RutrackerTitleParser.HasExplicitDirectorClue(rawTitle))
        {
            return Review("recovery_director_unverified");
        }

        if (parsed.Year is null || parsed.YearAmbiguous ||
            (sourceType == SourceType.Movie && candidate.Year is null) ||
            (sourceType == SourceType.Series && candidate.BroadcastRange is null))
        {
            return Review("recovery_year_unconfirmed");
        }

        if (HasValues(excludedCountries) && !HasValues(candidate.Countries) ||
            HasValues(excludedGenres) && !HasValues(candidate.Genres))
        {
            return Review("recovery_exclusions_unverified");
        }

        return decision;
    }

    private static bool HasValues(IReadOnlyCollection<string?>? values) =>
        values is not null && values.Any(value => !string.IsNullOrWhiteSpace(value) &&
            !string.Equals(value.Trim(), "N/A", StringComparison.OrdinalIgnoreCase));

    private static MatchDecision Review(string reason) => new(MatchDecisionStatus.Ambiguous, reason);
}