using System.Text;
using MediaDock.Application.Parsing;

namespace MediaDock.Application.Ingestion;

public sealed record RecoveryTitleQuery(string Title, int? Year);

public static class RecoveryQueryPlanner
{
    public const int MaximumNovelQueries = 3;

    public static bool IsSafeProviderTitle(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 160 &&
        !value.Any(char.IsControl) && !value.Contains('@') &&
        !value.Contains("://", StringComparison.OrdinalIgnoreCase) &&
        !value.Contains("www.", StringComparison.OrdinalIgnoreCase) &&
        !value.Contains("passkey", StringComparison.OrdinalIgnoreCase) &&
        !value.Contains("tracker", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<RecoveryTitleQuery> PlanExplicitAliases(
        string? rawTitle,
        string? feedType,
        int? year,
        IEnumerable<RecoveryTitleQuery> triedQueries,
        int previousNovelQueryCount)
    {
        ArgumentNullException.ThrowIfNull(triedQueries);
        ArgumentOutOfRangeException.ThrowIfNegative(previousNovelQueryCount);

        var remaining = Math.Max(0, MaximumNovelQueries - previousNovelQueryCount);
        if (remaining == 0)
        {
            return [];
        }

        var seen = triedQueries.Select(QueryKey).ToHashSet();
        var result = new List<RecoveryTitleQuery>(remaining);
        foreach (var candidate in RutrackerTitleParser.ExtractRecoveryCandidates(rawTitle, feedType))
        {
            var query = new RecoveryTitleQuery(candidate.Title, year);
            if (seen.Add(QueryKey(query)))
            {
                result.Add(query);
                if (result.Count == remaining)
                {
                    break;
                }
            }
        }

        return result;
    }

    public static (string Title, int? Year) QueryKey(RecoveryTitleQuery query) =>
        (string.Join(' ', query.Title.Normalize(NormalizationForm.FormKC)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant(), query.Year);
}