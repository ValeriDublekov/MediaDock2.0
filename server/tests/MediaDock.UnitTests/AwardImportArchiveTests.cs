using MediaDock.Application.AwardImports;

namespace MediaDock.UnitTests;

public class AwardImportArchiveTests
{
    private static readonly AwardAudit Audit = new("operator", "fixture");
    private static readonly AwardContest Songs = new(new("golden_globes", "ev0000292", "2026/1", 2026, null),
        new AwardCategories(AwardCategories.ApprovedAliases()).Resolve("golden_globes", "legacy", 2026,
            "Best Original Song - Motion Picture")!);
    private static AwardEntry Entry(string person = "nm1", string detail = "song") =>
        new([new("Movie", 1, 2025)], [new("person", "Name", person, "artist")], [], detail, true);

    [Fact]
    public void ReplayLateIdTiesAndCorrectionsKeepOneFactPerNomineeAndSong()
    {
        var registry = new AwardNominationRegistry();
        var first = registry.Resolve(Songs, Entry(), null, AwardOutcome.Pending, Audit)!;
        Assert.Equal(first.Id, registry.Resolve(Songs, Entry(), "one", AwardOutcome.Won, Audit)!.Id);
        Assert.Equal(AwardOutcome.Won, registry.Resolve(Songs, Entry(), null, AwardOutcome.Unknown, Audit)!.Outcome);
        Assert.Equal(2, registry.Revisions.Count);
        var second = registry.Resolve(Songs, Entry("nm2"), "two", AwardOutcome.Won, Audit)!;
        registry.Resolve(Songs, Entry(detail: "song two"), null, AwardOutcome.NotWon, Audit);
        Assert.Equal(2, registry.History.Count(fact => fact.Outcome == AwardOutcome.Won));
        Assert.Null(registry.Resolve(Songs, Entry(), "two", AwardOutcome.Won, Audit));
        Assert.Null(registry.Resolve(Songs, Entry(), null, AwardOutcome.Won, Audit, second.Id));
        Assert.Null(registry.Resolve(Songs, Entry(), "one", AwardOutcome.NotWon, Audit));
        Assert.Equal(first.Id, registry.Resolve(Songs, Entry(), "one", AwardOutcome.NotWon, Audit, reviewedCorrection: true)!.Id);
        Assert.Equal(3, registry.History.Count);
        Assert.Equal(AwardOutcome.Won, registry.Revisions.Last().Before!.Outcome);
    }

    [Fact]
    public void SparseEvidenceCannotCreateTupleOrEraseVerifiedCredits()
    {
        var registry = new AwardNominationRegistry();
        var sparse = Entry() with { Credits = [new("Unresolved", null, "writer")] };
        Assert.Null(registry.Resolve(Songs, sparse, null, AwardOutcome.Unknown, Audit));
        Assert.Null(registry.Resolve(Songs, Entry() with { IdentityComplete = false }, null, AwardOutcome.Unknown, Audit));
        var rich = Entry() with { Credits = [new("B", "nm2", "writer"), new("A", "nm1", "writer")] };
        var original = registry.Resolve(Songs, rich, "one", AwardOutcome.Pending, Audit)!;
        Assert.Equal(rich, registry.Resolve(Songs, sparse, "one", AwardOutcome.Won, Audit)!.Entry);
        Assert.Null(registry.Resolve(Songs, rich with { Detail = "other" }, "one", AwardOutcome.Won, Audit));
        Assert.Equal(original.Id, Assert.Single(registry.History).Id);
    }

    [Fact]
    public void SparseLateIdRequiresReviewedEquivalentAndCannotChangeWork()
    {
        var registry = new AwardNominationRegistry();
        var first = registry.Resolve(Songs, Entry(), null, AwardOutcome.Pending, Audit)!;
        var sparse = Entry() with { IdentityComplete = false, Detail = null, Nominees = [] };
        Assert.Null(registry.Resolve(Songs, sparse, "late", AwardOutcome.Won, Audit));
        Assert.Equal(first.Id, registry.Resolve(Songs, sparse, "late", AwardOutcome.Won, Audit, first.Id)!.Id);
        Assert.Null(registry.Resolve(Songs, sparse with { Works = [new("Other", 2, 2025)] }, "late", AwardOutcome.Won, Audit));
        Assert.Equal(first.Id, Assert.Single(registry.History).Id);
        var early = new AwardNominationRegistry();
        var durable = early.Resolve(Songs, sparse, "early", AwardOutcome.Pending, Audit)!;
        Assert.Null(early.Resolve(Songs, Entry(), null, AwardOutcome.Won, Audit));
        Assert.Equal(durable.Id, early.Resolve(Songs, Entry(), "early", AwardOutcome.Won, Audit)!.Id);
        Assert.Single(early.History);
    }

    [Fact]
    public void OscarAliasesPreserveCsvOwnerOnSparseReplay()
    {
        var contest = new AwardContest(new("oscar", "ev0000003", "2026/1", 2026, 98), new("oscar", "WRITING (Adapted Screenplay)"));
        var row = new OscarLegacyRow(9, "stored", 1, false, 98, "Writing", "Original label", contest.Category.Key,
            "Name", "Writer  One", "nm1", "Script", "imdb:tt0000001", "My  Film", 2025, "tt0000001");
        var registry = new AwardNominationRegistry([row]);
        foreach (var film in new[] { "title:my film|2025", "imdb:tt0000001" })
        {
            var raw = $"v1:98\u001fWRITING (ADAPTED SCREENPLAY)\u001f{film}\u001fnm1\u001fWriter One\u001fScript";
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)));
            Assert.Equal(row, registry.FindLegacy("oscar", hash));
            Assert.Null(registry.FindLegacy("golden_globes", hash));
        }
        var fact = registry.Resolve(contest, Entry(detail: "Script"), "id", AwardOutcome.Unknown, Audit)!;
        Assert.Equal(AwardOutcome.Unknown, registry.Project(fact.Id, row, Audit)!.Outcome);
        var sparse = Entry() with { IdentityComplete = false, Detail = null };
        Assert.Equal(row, registry.Resolve(contest, sparse, "id", AwardOutcome.Pending, Audit)!.Owner);
        Assert.Null(registry.Resolve(contest, sparse, "id", AwardOutcome.Won, Audit));
        Assert.Equal("Script", Assert.Single(registry.History).Entry.Detail);
        Assert.Equal(1, Assert.Single(registry.TitleProjections).SourceTitleId);
    }

    [Fact]
    public void OscarLegacyOwnerCanRemainWithoutKnownCeremonyYear()
    {
        var contest = new AwardContest(new("oscar", "ev0000003", "legacy-98", null, 98), new("oscar", "BEST PICTURE"));
        var row = new OscarLegacyRow(9, "stored", 1, false, 98, "Film", "Best Picture", "BEST PICTURE",
            "Name", "Name", "nm1", "", "imdb:tt0000001", "Film", 2025, "tt0000001");
        var registry = new AwardNominationRegistry([row]);
        var entry = Entry() with { IdentityComplete = false, Detail = null };
        var fact = registry.Resolve(contest, entry, null, AwardOutcome.Unknown, Audit, legacyKey: row.ImportKey);
        Assert.NotNull(fact);
        Assert.Equal(row, fact.Owner);
        Assert.Null(fact.Contest.Edition.CeremonyYear);
        Assert.Null(registry.Resolve(contest with { Edition = contest.Edition with { CeremonyYear = 2026 } },
            entry, null, AwardOutcome.Unknown, Audit, legacyKey: row.ImportKey));
    }

    [Fact]
    public void GlobeWinnerPairsBlockBothAnchorsAndSingleRowCannotOwnTwoSongs()
    {
        var row = new GlobeLegacyRow(1, "old", 1, false, 7, "Song", Songs.Category.Key, "Movie", 2026, "movie");
        var conflicting = row with { Id = 2, Winner = true, ImportKey = "new" };
        var blocked = new AwardNominationRegistry([row, conflicting]);
        Assert.Equal(2, blocked.LegacyRows.Count);
        Assert.Null(blocked.FindLegacy(row.Source, "old"));
        Assert.Null(blocked.FindLegacy(row.Source, "new"));
        Assert.Null(blocked.Resolve(Songs, Entry(), null, AwardOutcome.Unknown, Audit, legacyKey: "old"));
        Assert.Empty(blocked.History);
        Assert.Empty(blocked.Revisions);
        var registry = new AwardNominationRegistry([row]);
        foreach (var key in conflicting.Aliases().Skip(1)) Assert.Equal(row, registry.FindLegacy(row.Source, key));
        var first = registry.Resolve(Songs, Entry(), null, AwardOutcome.Unknown, Audit)!;
        var second = registry.Resolve(Songs, Entry(detail: "second"), null, AwardOutcome.Pending, Audit)!;
        Assert.Equal(row, registry.Project(first.Id, row, Audit)!.Owner);
        Assert.Null(registry.Project(second.Id, row, Audit));
        Assert.Single(registry.History, fact => fact.Owner == null);
        Assert.Equal(2, registry.TitleProjections.Count());
    }

    [Fact]
    public void CsvReplayUsesTheSameAnchorWithEitherWinnerHash()
    {
        var row = new GlobeLegacyRow(7, "stored", 1, true, 2, "Song", Songs.Category.Key, "Movie", 2026, "movie");
        var registry = new AwardNominationRegistry([row]);
        var sparse = Entry() with { IdentityComplete = false, Nominees = [], Detail = null };
        foreach (var key in row.Aliases().Reverse())
            Assert.Equal(AwardOutcome.Won, registry.Resolve(Songs, sparse, null, AwardOutcome.Unknown, Audit, legacyKey: key)!.Outcome);
        Assert.Equal(row, Assert.Single(registry.History).Owner);
        Assert.Single(registry.Revisions);
        Assert.Null(registry.Resolve(Songs, Entry(), null, AwardOutcome.Pending, Audit));
        Assert.Single(registry.History);
    }

    [Fact]
    public void PersonOnlyAndUnorderedWorksSurviveRepeatedEditions()
    {
        var registry = new AwardNominationRegistry();
        var person = Entry() with { Works = [] };
        var works = Entry() with { Works = [new("A", 4, 2020), new("B", 3, 2021)] };
        registry.Resolve(Songs, person, null, AwardOutcome.Won, Audit);
        var original = registry.Resolve(Songs, works, null, AwardOutcome.Pending, Audit)!;
        Assert.Equal(original.Id, registry.Resolve(Songs, works with { Works = [.. works.Works.Reverse()] }, null, AwardOutcome.Won, Audit)!.Id);
        var repeat = Songs with { Edition = Songs.Edition with { EditionId = "2026/2" } };
        registry.Resolve(repeat, works, null, AwardOutcome.Unknown, Audit);
        Assert.Equal(3, registry.History.Count);
    }
}