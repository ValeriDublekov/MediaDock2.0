using MediaDock.Application.Ingestion;

namespace MediaDock.UnitTests;

public sealed class RecoveryQueryPlannerTests
{
    [Fact]
    public void ReleaseContextPreservesUnicodeAndReleaseDetailsButRemovesUrls()
    {
        var context = RecoveryQueryPlanner.SanitizeReleaseContext("Квазимодо / Quasimodo, l'âme de Paris [2026, Франция, WEB-DL 1080p] https://example.test/private?passkey=fixture");

        Assert.Equal("Квазимодо / Quasimodo, l'âme de Paris [2026, Франция, WEB-DL 1080p]", context);
    }

    [Theory]
    [InlineData("Title [2026] passkey=fixture")]
    [InlineData("Title [2026] user@example.test")]
    [InlineData("Title [2026] token=fixture")]
    [InlineData("Title [2026]\nsecret")]
    public void UnsafeReleaseContextIsNotSent(string rawTitle)
    {
        Assert.Null(RecoveryQueryPlanner.SanitizeReleaseContext(rawTitle));
    }

    [Fact]
    public void OversizedReleaseContextIsNotSent()
    {
        Assert.Null(RecoveryQueryPlanner.SanitizeReleaseContext(new string('x', 2049)));
    }

    [Fact]
    public void PlansUnusedExplicitAliasesWithoutChangingProviderSpelling()
    {
        var queries = RecoveryQueryPlanner.PlanExplicitAliases(
            "Местно заглавие / La rose de fer / The Iron Rose [1973, BDRip]",
            "movie",
            1973,
            [new("Местно заглавие", 1973), new("LA ROSE DE FER", 1973)],
            previousNovelQueryCount: 0);

        Assert.Equal([new RecoveryTitleQuery("The Iron Rose", 1973)], queries);
    }

    [Fact]
    public void NormalizesUnicodeAndWhitespaceButKeepsYearInQueryIdentity()
    {
        var queries = RecoveryQueryPlanner.PlanExplicitAliases(
            "Café / Cafe\u0301 / Another Title [2001]",
            "movie",
            2001,
            [new("  CAFE\u0301  ", 2001), new("Another Title", null)],
            previousNovelQueryCount: 0);

        Assert.Equal([new RecoveryTitleQuery("Another Title", 2001)], queries);
    }

    [Fact]
    public void AccountsForQueriesAlreadyPlannedAndCapsNovelVariants()
    {
        const string title = "First / Second / Third / Fourth [2001]";

        var first = RecoveryQueryPlanner.PlanExplicitAliases(title, "movie", 2001, [], 0);
        var remaining = RecoveryQueryPlanner.PlanExplicitAliases(title, "movie", 2001, [first[0]], 2);
        var exhausted = RecoveryQueryPlanner.PlanExplicitAliases(title, "movie", 2001, [], 3);

        Assert.Equal(3, first.Count);
        Assert.Equal([new RecoveryTitleQuery("Second", 2001)], remaining);
        Assert.Empty(exhausted);
    }

    [Fact]
    public void RejectsNegativePreviousQueryCount()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RecoveryQueryPlanner.PlanExplicitAliases("Title [2001]", "movie", 2001, [], -1));
    }
}