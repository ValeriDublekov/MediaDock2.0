using MediaDock.Application.Ingestion;
using MediaDock.Application.Matching;
using MediaDock.Application.Metadata;
using MediaDock.Application.Parsing;

namespace MediaDock.UnitTests;

public sealed class RecoverySyntheticBaselineTests
{
    [Fact]
    public void MeasuresExplicitAliasRecoveryAgainstRecordedFailures()
    {
        var cases = new[]
        {
            new Case("missing-alias", "Местно заглавие / Titre Original / Autre Titre / Hidden Garden [2001]",
                "movie", "metadata_not_found", "tt1000001", "Hidden Garden", 2001, "tt1000001", true,
                MatchDecisionStatus.Accepted),
            new Case("repeated-release", "Местно заглавие / Titre Original / Autre Titre / Hidden Garden [2001]",
                "movie", "metadata_not_found", "tt1000001", "Hidden Garden", 2001, "tt1000001", true,
                MatchDecisionStatus.Accepted),
            new Case("unicode-alias", "Друго заглавие / Nome Original / Outro Nome / Café Azul [2002]",
                "movie", "metadata_not_found", "tt1000002", "Café Azul", 2002, "tt1000002", true,
                MatchDecisionStatus.Accepted),
            new Case("wrong-remake", "Местно заглавие / Original Name / Other Name / Quiet Harbor [2001]",
                "movie", "movie_release_year_mismatch", "tt1000003", "Quiet Harbor", 2008, "tt1000004", true,
                MatchDecisionStatus.Rejected),
            new Case("ambiguous-short-title", "Местно заглавие / Original Name / Other Name / Life [2001]",
                "movie", "ambiguous_title_match", "tt1000005", "Life", 2001, "tt1000005", false,
                MatchDecisionStatus.Ambiguous),
            new Case("series-season-year", "Местно заглавие / Original Name / Other Name / Long Journey [2003]",
                "series_complete", "metadata_not_found", "tt1000006", "Long Journey", 2000, "tt1000006", true,
                MatchDecisionStatus.Accepted)
        };

        var correct = 0;
        var falseLinks = 0;
        var reviewed = 0;
        var rejected = 0;
        var correctWorks = new HashSet<string>();
        var additionalQueries = 0;
        foreach (var item in cases)
        {
            var parsed = RutrackerTitleParser.Parse(item.RawTitle, item.FeedType);
            var tried = parsed.Candidates.Select(candidate => candidate.Title)
                .Prepend(parsed.Title)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2)
                .Select(title => new RecoveryTitleQuery(title, parsed.Year))
                .ToArray();
            var queries = RecoveryQueryPlanner.PlanExplicitAliases(item.RawTitle, item.FeedType, parsed.Year, tried, 0);
            Assert.DoesNotContain(tried, query => query.Title == item.ProviderTitle);
            var matchedQuery = queries.TakeWhile(query => query.Title != item.ProviderTitle).Count();
            Assert.True(matchedQuery < queries.Count && queries[matchedQuery].Year == parsed.Year, item.Id);
            additionalQueries += matchedQuery + 1;

            var isSeries = item.FeedType == "series_complete";
            var metadata = new MetadataDetails(item.ProviderTitle, item.ProviderYear, item.ProviderId,
                isSeries ? "series" : "movie", isSeries ? "series" : "movie", "standard",
                isSeries ? BroadcastRange.Parse("2000-2005") : null,
                null, null, null, ["Drama"], ["France"], null, null, null, null, null, null);
            var decision = RecoveryEvidencePolicy.EvaluateExplicitAlias(item.RawTitle, item.FeedType, metadata, item.Unique);

            Assert.True(decision.Status == item.ExpectedStatus, $"{item.Id}: {decision.Status} ({decision.ReasonCode})");
            if (decision.Status == MatchDecisionStatus.Accepted)
            {
                if (item.ProviderId == item.CorrectId)
                {
                    correct++;
                    correctWorks.Add(item.CorrectId);
                }
                else falseLinks++;
            }
            else if (decision.Status == MatchDecisionStatus.Ambiguous) reviewed++;
            else rejected++;
        }

        Assert.Equal(4, correct);
        Assert.Equal(0, falseLinks);
        Assert.Equal(1, reviewed);
        Assert.Equal(1, rejected);
        Assert.Equal(3, correctWorks.Count);
        Assert.Equal(12, additionalQueries);
        Assert.Equal(3, cases.Select(item => item.Failure).Distinct().Count());
    }

    private sealed record Case(string Id, string RawTitle, string FeedType, string Failure, string CorrectId,
        string ProviderTitle, int ProviderYear, string ProviderId, bool Unique, MatchDecisionStatus ExpectedStatus);
}