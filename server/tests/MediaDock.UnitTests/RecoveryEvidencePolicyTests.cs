using MediaDock.Application.Ingestion;
using MediaDock.Application.Matching;
using MediaDock.Application.Metadata;
using MediaDock.Application.Parsing;

namespace MediaDock.UnitTests;

public sealed class RecoveryEvidencePolicyTests
{
    private const string RawTitle = "Местно заглавие / Original Title / Alternate Title / English Title [2001]";

    [Fact]
    public void AcceptsVerifiedUniqueExplicitAliasWithCompatibleMovieYear()
    {
        var decision = RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "movie", Movie(), true);

        Assert.Equal(MatchDecisionStatus.Accepted, decision.Status);
        Assert.Equal(MatchReasonCodes.MovieReleaseYearWithinTolerance, decision.ReasonCode);
    }

    [Fact]
    public void RequiresVerifiedUniqueCandidateAndExplicitAlias()
    {
        Assert.Equal(MatchDecisionStatus.Ambiguous,
            RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "movie", Movie(), false).Status);
        Assert.Equal(MatchDecisionStatus.Ambiguous,
            RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "movie", Movie() with { ImdbId = null }, true).Status);
        Assert.Equal(MatchDecisionStatus.Ambiguous,
            RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "movie", Movie() with { Title = "Other Title" }, true).Status);
    }

    [Fact]
    public void SingleWordTitleRequiresReviewEvenWithAUniqueCandidate()
    {
        var decision = RecoveryEvidencePolicy.EvaluateExplicitAlias("Life (2001)", "movie", Movie() with { Title = "Life" }, true);

        Assert.Equal(MatchDecisionStatus.Ambiguous, decision.Status);
        Assert.Equal("recovery_title_requires_review", decision.ReasonCode);
        Assert.Equal(MatchReasonCodes.ExcludedCountry,
            RecoveryEvidencePolicy.EvaluateExplicitAlias("Life (2001)", "movie", Movie() with { Title = "Life" }, true, ["France"]).ReasonCode);
    }

    [Theory]
    [InlineData("English Title (directed by Someone Else) [2001]")]
    [InlineData("English Title (director: Someone Else) [2001]")]
    [InlineData("English Title (реж. Someone Else) [2001]")]
    public void ExplicitDirectorClueRequiresReviewUntilVerified(string rawTitle)
    {
        var decision = RecoveryEvidencePolicy.EvaluateExplicitAlias(rawTitle, "movie", Movie(), true);

        Assert.True(RutrackerTitleParser.HasExplicitDirectorClue(rawTitle));
        Assert.Equal(MatchDecisionStatus.Ambiguous, decision.Status);
        Assert.Contains(decision.ReasonCode, new[] { "recovery_director_unverified", "recovery_alias_unconfirmed" });
    }

    [Fact]
    public void MissingOrAmbiguousYearsRequireReviewAndWrongYearIsRejected()
    {
        Assert.Equal(MatchDecisionStatus.Ambiguous,
            RecoveryEvidencePolicy.EvaluateExplicitAlias("English Title", "movie", Movie(), true).Status);
        Assert.Equal(MatchDecisionStatus.Ambiguous,
            RecoveryEvidencePolicy.EvaluateExplicitAlias("English Title (2001) [2003]", "movie", Movie(), true).Status);
        Assert.Equal(MatchDecisionStatus.Ambiguous,
            RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "movie", Movie() with { Year = null }, true).Status);
        Assert.Equal(MatchDecisionStatus.Rejected,
            RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "movie", Movie() with { Year = 2003 }, true).Status);
    }

    [Fact]
    public void RequiresCompatibleTypeAndSeriesBroadcastRange()
    {
        Assert.Equal(MatchDecisionStatus.Rejected,
            RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "series_complete", Movie(), true).Status);
        var series = Movie() with { SourceType = "series", MediaType = "series", BroadcastRange = BroadcastRange.Parse("1999-2005") };
        Assert.Equal(MatchDecisionStatus.Accepted,
            RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "series_complete", series, true).Status);
        Assert.Equal(MatchDecisionStatus.Ambiguous,
            RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "series_complete", series with { BroadcastRange = null }, true).Status);
    }

    [Fact]
    public void HonorsExclusionsAndRequiresDetailsWhenExclusionsAreActive()
    {
        Assert.Equal(MatchReasonCodes.ExcludedCountry,
            RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "movie", Movie(), true, ["France"]).ReasonCode);
        Assert.Equal(MatchReasonCodes.ExcludedGenre,
            RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "movie", Movie(), true, excludedGenres: ["Drama"]).ReasonCode);
        Assert.Equal("recovery_exclusions_unverified",
            RecoveryEvidencePolicy.EvaluateExplicitAlias(RawTitle, "movie", Movie() with { Countries = [] }, true, ["France"]).ReasonCode);
    }

    private static MetadataDetails Movie() => new(
        "English Title", 2001, "tt1234567", "movie", "movie", "standard", null,
        null, null, null, ["Drama"], ["France"], null, null, null, null, null, null);
}