using System.Text;
using System.Text.Json;
using MediaDock.Application.AwardImports;

namespace MediaDock.UnitTests;

public sealed class AwardImportCaptureReaderTests
{
    private const string OscarCapture = """
        {
          "schemaVersion":1, "source":"oscars", "eventId":"test-oscars", "editionId":"99",
          "ceremonyYear":2027, "ceremonyNumber":99, "sourceUrl":"https://example.test/oscars/99",
          "capturedAt":"2027-03-16T00:00:00Z", "parserVersion":"fixture-1", "completeness":"complete",
          "categories":[{"rawLabel":"Original Song", "sourceCategoryId":"song", "completeness":"complete",
            "resultStatus":"final", "rawCardCount":3, "nominations":[
              {"sourceNominationId":"song-a", "outcome":"won",
               "work":{"label":"Sample Film","imdbTitleId":"tt0000001","mediaType":"movie","releaseYear":2026},
               "credits":[{"name":"First Composer","imdbPersonId":"nm0000001","role":"Music"}],"detail":"First Song"},
              {"sourceNominationId":"song-b","outcome":"won",
               "work":{"label":"Sample Film","imdbTitleId":"tt0000001","mediaType":"movie","releaseYear":2026},
               "credits":[],"detail":"Second Song"},
              {"sourceNominationId":"song-c","outcome":"notWon","work":null,"credits":[],"detail":"Unlinked Song"}
          ]}], "diagnostics":[]
        }
        """;

    private const string GoldenGlobesCapture = """
        {
          "schemaVersion":1,"source":"goldenGlobes","eventId":"test-globes","editionId":"2027",
          "ceremonyYear":2027,"ceremonyNumber":null,"sourceUrl":"https://example.test/globes/2027",
          "capturedAt":"2026-12-17T00:00:00Z","parserVersion":"fixture-1","completeness":"incomplete",
          "categories":[{"rawLabel":"Honorary Award","sourceCategoryId":null,"completeness":"incomplete",
            "resultStatus":"pending","rawCardCount":2,"nominations":[
              {"sourceNominationId":null,"outcome":"pending","work":null,
               "credits":[{"name":"Sample Person","imdbPersonId":null,"role":null}],"detail":null},
              {"sourceNominationId":null,"outcome":"unknown","work":null,"credits":[],"detail":"Unresolved credit"}
          ]}], "diagnostics":[{"severity":"error","code":"missing-section","categoryLabel":"Sample Category",
                                  "message":"Listed in navigation but not rendered"}]
        }
        """;

    [Theory]
    [InlineData("oscars", "goldenGlobes")]
    [InlineData("2027/1", "2026/1")]
    [InlineData("2027/1", "2027/01")]
    [InlineData("www.imdb.com", "example.test")]
    [InlineData("/2027/1/", "/2027/2/")]
    public void ImdbAdapterChecksEdition(string original, string replacement)
    {
        var json = OscarCapture.Replace("test-oscars", "ev0000003").Replace("\"99\"", "\"2027/1\"")
            .Replace("example.test/oscars/99", "www.imdb.com/event/ev0000003/2027/1/");
        Assert.Equal(99, AwardImportCaptureReader.ReadImdb(Encoding.UTF8.GetBytes(json)).CeremonyNumber);
        Assert.Throws<JsonException>(() => AwardImportCaptureReader.ReadImdb(Encoding.UTF8.GetBytes(json.Replace(original, replacement))));
    }

    [Fact]
    public void ArchiveFreezesCardsAndSeparatesMissingFromRenderedEmpty()
    {
        var input = Encoding.UTF8.GetBytes(GoldenGlobesCapture.Replace("missing-section", "navigation-only-category")
            .Replace("\"categories\":[", "\"categories\":[{\"rawLabel\":\"Empty\",\"sourceCategoryId\":null,\"completeness\":\"incomplete\",\"resultStatus\":\"unknown\",\"rawCardCount\":0,\"nominations\":[]},"));
        var archive = AwardCaptureArchive.Read(input, "fixture");
        Assert.Equal("golden_globes", archive.Edition.Source);
        Assert.Equal(AwardSectionState.RenderedEmpty, archive.Sections[0].State);
        Assert.Equal(AwardSectionState.Partial, archive.Sections[1].State);
        Assert.Equal("Sample Person", archive.Sections[1].Cards[0].Credits.Single().Name);
        Assert.Equal(AwardSectionState.NavigationOnly, archive.Sections[2].State);
        Assert.Empty(archive.Sections[2].Cards);
        Assert.Equal(archive.InputSha256, AwardCaptureArchive.Read(input, "fixture").InputSha256);
        var results = AwardCaptureArchive.Read(Encoding.UTF8.GetBytes(OscarCapture), "fixture");
        Assert.NotEqual(archive.InputSha256, results.InputSha256);
        Assert.Equal(AwardSectionState.Complete, Assert.Single(results.Sections).State);
        Assert.Equal(2, results.Sections[0].Cards.Count(card => card.Outcome == AwardOutcome.Won));
    }

    [Fact]
    public void ReadsTiedResultsAndDistinctNominationsForOneFilm()
    {
        var capture = Read(OscarCapture);
        var nominations = Assert.Single(capture.Categories).Nominations;

        Assert.Equal(AwardSource.Oscars, capture.Source);
        Assert.Equal(99, capture.CeremonyNumber);
        Assert.Equal(2027, capture.CeremonyYear);
        Assert.Equal(2026, nominations[0].Work!.ReleaseYear);
        Assert.Equal(nominations[0].Work, nominations[1].Work);
        Assert.Equal(new[] { AwardOutcome.Won, AwardOutcome.Won, AwardOutcome.NotWon }, nominations.Select(nomination => nomination.Outcome));
    }

    [Fact]
    public void ReadsPersonOnlyPendingNominationWithoutTurningMissingEvidenceIntoALoss()
    {
        var capture = Read(GoldenGlobesCapture);
        var nominations = Assert.Single(capture.Categories).Nominations;

        Assert.Equal(AwardSource.GoldenGlobes, capture.Source);
        Assert.Equal(AwardCaptureCompleteness.Incomplete, capture.Completeness);
        Assert.Null(nominations[0].Work);
        Assert.Equal("Sample Person", Assert.Single(nominations[0].Credits).Name);
        Assert.Equal(AwardOutcome.Pending, nominations[0].Outcome);
        Assert.Equal(AwardOutcome.Unknown, nominations[1].Outcome);
        Assert.Equal("missing-section", Assert.Single(capture.Diagnostics).Code);
    }

    [Theory]
    [InlineData("\"schemaVersion\":1", "\"schemaVersion\":2")]
    [InlineData("\"schemaVersion\":1", "\"schemaVersion\":2,\"schemaVersion\":1")]
    [InlineData("\"ceremonyYear\":2027", "\"ceremonyYear\":\"2027\"")]
    [InlineData("\"ceremonyNumber\":99", "\"ceremonyNumber\":null")]
    [InlineData("example.test/oscars", "user:password@example.test/oscars")]
    [InlineData("\"outcome\":\"won\"", "\"outcome\":2")]
    [InlineData("\"outcome\":\"won\",", "")]
    [InlineData("\"resultStatus\":\"final\"", "\"resultStatus\":\"pending\"")]
    [InlineData("\"resultStatus\":\"final\"", "\"resultStatus\":\"unknown\"")]
    [InlineData("\"sourceCategoryId\":\"song\", \"completeness\":\"complete\"", "\"sourceCategoryId\":\"song\", \"completeness\":\"incomplete\"")]
    [InlineData("\"rawCardCount\":3", "\"rawCardCount\":2")]
    [InlineData("song-b", "song-a")]
    [InlineData("tt0000001", "nm0000001")]
    [InlineData("nm0000001", "tt0000001")]
    public void RejectsInvalidOrContradictoryEvidence(string original, string replacement)
    {
        var modified = OscarCapture.Replace(original, replacement, StringComparison.Ordinal);
        Assert.NotEqual(OscarCapture, modified);
        Assert.Throws<JsonException>(() => Read(modified));
    }

    [Fact]
    public void RejectsConfirmedLossInPartialFinalCategory()
    {
        var modified = GoldenGlobesCapture
            .Replace("\"resultStatus\":\"pending\"", "\"resultStatus\":\"final\"", StringComparison.Ordinal)
            .Replace("\"outcome\":\"pending\"", "\"outcome\":\"notWon\"", StringComparison.Ordinal);

        Assert.Throws<JsonException>(() => Read(modified));
    }

    [Fact]
    public void RejectsOversizedInputBeforeParsing()
    {
        var payload = new byte[AwardImportCaptureReader.MaxPayloadBytes + 1];

        var exception = Assert.Throws<JsonException>(() => AwardImportCaptureReader.Read(payload));
        Assert.Contains("byte limit", exception.Message);
    }

    private static AwardImportCapture Read(string json) => AwardImportCaptureReader.Read(Encoding.UTF8.GetBytes(json));
}