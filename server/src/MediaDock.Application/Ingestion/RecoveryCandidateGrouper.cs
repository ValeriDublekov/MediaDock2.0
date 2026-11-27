using MediaDock.Application.Matching;
using MediaDock.Application.Parsing;

namespace MediaDock.Application.Ingestion;

public static class RecoveryCandidateGrouper
{
    public static IReadOnlyList<IReadOnlyList<RecoveryCandidate>> Group(
        IEnumerable<RecoveryCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var groups = new List<List<RecoveryCandidate>>();
        var known = new Dictionary<(string RawTitle, string FeedType, int Year), List<RecoveryCandidate>>();
        foreach (var candidate in candidates)
        {
            var parsed = RutrackerTitleParser.Parse(candidate.RawTitle, candidate.FeedType);
            var aliases = RutrackerTitleParser.ExtractRecoveryCandidates(candidate.RawTitle, candidate.FeedType);
            if (MatchPolicy.NormalizeSourceType(candidate.FeedType) == SourceType.Unknown ||
                candidate.ParsedYear is not { } year || parsed.Year != year || parsed.YearAmbiguous ||
                aliases.Count < 2 || !aliases.Any(alias =>
                    alias.Title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length >= 2))
            {
                groups.Add([candidate]);
                continue;
            }

            var key = (candidate.RawTitle, candidate.FeedType, year);
            if (!known.TryGetValue(key, out var group))
            {
                group = [];
                known.Add(key, group);
                groups.Add(group);
            }

            group.Add(candidate);
        }

        return groups;
    }
}