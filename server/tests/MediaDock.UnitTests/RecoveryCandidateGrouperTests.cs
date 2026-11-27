using MediaDock.Application.Ingestion;

namespace MediaDock.UnitTests;

public sealed class RecoveryCandidateGrouperTests
{
    [Fact]
    public void GroupsOnlyIdenticalFullEvidenceWithConfirmedYearAndAliases()
    {
        var first = Candidate(1, "Original Title / English Title [2001]", "movie", 2001);
        var second = Candidate(2, first.RawTitle, "movie", 2001);
        var differentDirector = Candidate(3, "Original Title / English Title (director: Someone Else) [2001]", "movie", 2001);
        var differentFeed = Candidate(4, first.RawTitle, "series_complete", 2001);
        var differentYear = Candidate(5, first.RawTitle, "movie", 2002);

        var groups = RecoveryCandidateGrouper.Group([first, second, differentDirector, differentFeed, differentYear]);

        Assert.Equal(4, groups.Count);
        Assert.Equal([first, second], groups[0]);
        Assert.Equal([differentDirector], groups[1]);
        Assert.Equal([differentFeed], groups[2]);
        Assert.Equal([differentYear], groups[3]);
    }

    [Theory]
    [InlineData("Life [2001]", "movie", 2001)]
    [InlineData("First / Second [2001]", "movie", 2001)]
    [InlineData("Original Title / English Title", "movie", null)]
    [InlineData("Original Title / English Title (2001) [2003]", "movie", 2001)]
    [InlineData("Original Title / English Title [2001]", "unknown", 2001)]
    public void LeavesInsufficientOrConflictingEvidenceSeparate(string title, string feedType, int? year)
    {
        var groups = RecoveryCandidateGrouper.Group([Candidate(1, title, feedType, year), Candidate(2, title, feedType, year)]);

        Assert.Equal(2, groups.Count);
        Assert.All(groups, group => Assert.Single(group));
    }

    private static RecoveryCandidate Candidate(long logId, string title, string feedType, int? year) =>
        new(logId, 1, logId.ToString(), "https://example.test/torrent", title, feedType,
            "metadata_not_found", year, []);
}