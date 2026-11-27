using MediaDock.Application.Ingestion;

namespace MediaDock.UnitTests;

public sealed class RecoveryRecommendationsTests
{
    private static readonly RecoveryRecommendationInput[] Inputs =
    [
        new("g1", [new("La rose de fer", 1973)], 0),
        new("g2", [], 0)
    ];

    [Fact]
    public void AcceptsIndependentValidResultsAndAbstention()
    {
        var result = RecoveryRecommendations.Validate(
            """{"items":[{"id":"g1","queries":[{"title":"The Iron Rose","year":1973}],"reason":"alias"},{"id":"g2","queries":[],"reason":"insufficient"}]}""", Inputs);

        Assert.True(result.EnvelopeValid);
        Assert.Equal([new RecoveryTitleQuery("The Iron Rose", 1973)], result.Items["g1"].Queries);
        Assert.Null(result.Items["g2"].Error);
        Assert.Empty(result.Items["g2"].Queries);
    }

    [Theory]
    [InlineData("{\"items\":[")]
    [InlineData("{\"items\":[],\"extra\":true}")]
    [InlineData("{\"items\":[{\"id\":\"unknown\"}]}")]
    [InlineData("{\"items\":[{\"id\":\"g1\"},{\"id\":\"g1\"}]}")]
    [InlineData("{\"items\":[{\"id\":\"g1\",\"id\":\"g2\"}]}")]
    [InlineData("{\"items\":[],\"items\":[]}")]
    public void RejectsUnreliableEnvelope(string json)
    {
        Assert.False(RecoveryRecommendations.Validate(json, Inputs).EnvelopeValid);
    }

    [Fact]
    public void PreservesValidItemsWhenAnotherItemIsMissingOrInvalid()
    {
        var result = RecoveryRecommendations.Validate(
            """{"items":[{"id":"g1","queries":[],"reason":"insufficient"},{"id":"g2","queries":[{"title":"X","year":9999}],"reason":"year"}]}""", Inputs);
        var missing = RecoveryRecommendations.Validate(
            """{"items":[{"id":"g1","queries":[],"reason":"insufficient"}]}""", Inputs);

        Assert.True(result.EnvelopeValid);
        Assert.Null(result.Items["g1"].Error);
        Assert.Equal("invalid_query", result.Items["g2"].Error);
        Assert.Equal("missing_result", missing.Items["g2"].Error);
    }

    [Theory]
    [InlineData("{\"title\":\"LA ROSE DE FER\",\"year\":1973}")]
    [InlineData("{\"title\":\"   \",\"year\":1973}")]
    [InlineData("{\"title\":\"Other\",\"year\":\"1973\"}")]
    [InlineData("{\"title\":\"Other\",\"year\":1973,\"url\":\"https://example.com\"}")]
    public void RejectsRepeatedOrInvalidQueries(string query)
    {
        var json = "{\"items\":[{\"id\":\"g1\",\"queries\":[" + query + "],\"reason\":\"alias\"}]}";
        Assert.NotNull(RecoveryRecommendations.Validate(json, Inputs).Items["g1"].Error);
    }

    [Fact]
    public void EnforcesCumulativeQueryLimit()
    {
        var inputs = new[] { new RecoveryRecommendationInput("g1", [], 3) };
        var result = RecoveryRecommendations.Validate(
            """{"items":[{"id":"g1","queries":[{"title":"Other","year":null}],"reason":"alias"}]}""", inputs);

        Assert.Equal("query_limit", result.Items["g1"].Error);
    }

    [Fact]
    public void SelectionAcceptsOnlySuppliedOpaqueCandidateOrNovelQueryOrAbstention()
    {
        var inputs = new[] { new RecoverySelectionInput("g1", ["c1", "c2"], [new("Old", 2001)], 0) };
        var selected = RecoveryRecommendations.ValidateSelections(
            """{"items":[{"id":"g1","candidateId":"c2","query":null,"reason":"alias_year"}]}""", inputs);
        var query = RecoveryRecommendations.ValidateSelections(
            """{"items":[{"id":"g1","candidateId":null,"query":{"title":"New","year":2001},"reason":"insufficient"}]}""", inputs);
        var abstained = RecoveryRecommendations.ValidateSelections(
            """{"items":[{"id":"g1","candidateId":null,"query":null,"reason":"insufficient"}]}""", inputs);

        Assert.Equal("c2", selected.Items["g1"].CandidateId);
        Assert.Equal(new RecoveryTitleQuery("New", 2001), query.Items["g1"].Query);
        Assert.Null(abstained.Items["g1"].Error);
        Assert.Null(abstained.Items["g1"].CandidateId);
        Assert.Null(abstained.Items["g1"].Query);
    }

    [Theory]
    [InlineData("\"invented\"", "null", "unknown_candidate")]
    [InlineData("\"c1\"", "{\"title\":\"New\",\"year\":2001}", "invalid_selection")]
    [InlineData("null", "{\"title\":\"OLD\",\"year\":2001}", "repeated_query")]
    public void SelectionRejectsInvalidDecisions(string candidate, string query, string error)
    {
        var inputs = new[] { new RecoverySelectionInput("g1", ["c1"], [new("Old", 2001)], 0) };
        var json = "{\"items\":[{\"id\":\"g1\",\"candidateId\":" + candidate + ",\"query\":" + query + ",\"reason\":\"alias_year\"}]}";

        Assert.Equal(error, RecoveryRecommendations.ValidateSelections(json, inputs).Items["g1"].Error);
    }
}