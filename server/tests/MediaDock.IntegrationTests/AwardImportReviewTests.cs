using System.Net.Http.Json;
using MediaDock.Api.Authentication;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static MediaDock.IntegrationTests.GoogleAuthenticationApiTestSupport;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Persistence")]
public sealed class AwardImportReviewTests
{
    [Theory]
    [InlineData("goldenGlobes", "ev0000292", "null", "foreign_film_foreign_language")]
    [InlineData("oscars", "ev0000003", "98", "BEST PICTURE")]
    public async Task PartialLegacyPilotNeedsEvidenceAndPreservesOwnership(string source, string eventId, string number, string category)
    {
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("award_partial");
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        var now = DateTimeOffset.UtcNow;
        db.ImdbTitles.Add(new() { ImdbId = "tt0000001", TitleText = "Sample", MediaType = "movie", UpdatedAt = now });
        if (source == "oscars")
        {
            db.OscarMovies.Add(new() { FilmTitle = "Sample", NormalizedTitle = "sample", FilmYear = 2025, ImdbId = "tt0000001",
                StableKey = "sample", ImportedAt = now, UpdatedAt = now, Nominations = { new() { Ceremony = 98, Class = "Film",
                    Category = "Best Picture", CanonicalCategory = category, Name = "Author", Nominees = "", NomineeIds = "", Detail = "Retain",
                    ImportKey = "oscar-key", ImportedAt = now, UpdatedAt = now } } });
        }
        else
        {
            db.GoldenGlobeNominations.Add(new() { ImportKey = "globe-key", Award = new() { Name = "Best Motion Picture - Non-English Language", CategoryKey = category },
                GoldenGlobeTitle = new() { Title = "Sample", Year = 2026, ImdbId = "tt0000001", IsImdbIdManual = true, ImdbIdVersion = 1 } });
        }
        await db.SaveChangesAsync();
        await AwardLegacyTransfer.PopulateEmptyArchiveAsync(options, new("test", "partial ceremony"), now);
        var json = $$"""
            {"schemaVersion":1,"source":"{{source}}","eventId":"{{eventId}}","editionId":"2026/1","ceremonyYear":2026,
             "ceremonyNumber":{{number}},"sourceUrl":"https://www.imdb.com/event/{{eventId}}/2026/1/","capturedAt":"2026-03-01T00:00:00Z",
             "parserVersion":"1","completeness":"complete","categories":[{"rawLabel":"Film","sourceCategoryId":null,
             "completeness":"complete","resultStatus":"final","rawCardCount":1,"nominations":[{"sourceNominationId":"film-entry",
             "outcome":"won","work":{"label":"Sample","imdbTitleId":"tt0000001","mediaType":"movie","releaseYear":2025},"credits":[],"detail":null}]},
             {"rawLabel":"Honor","sourceCategoryId":null,"completeness":"complete","resultStatus":"final","rawCardCount":1,
             "nominations":[{"sourceNominationId":null,"outcome":"won","work":null,"credits":[{"name":"Person","imdbPersonId":"nm0000001","role":null}],"detail":null}]}],"diagnostics":[]}
            """;
        async Task<AwardReview> Run(AwardReviewRequest input, string? approval = null)
        {
            await using var context = new MediaDockDbContext(options);
            return await new AwardImportReview(context).RunAsync(input, "admin", approval, default);
        }
        var request = new AwardReviewRequest(json, new() { ["Film"] = category, ["Honor"] = "honor" }, ConfirmIdentities: true);
        var sparse = json.Replace("\"film-entry\"", "null");
        var workOnly = request with { Capture = sparse.Replace("\"Film\"", "\"Best Motion Picture - Non-English Language\""),
            Mappings = new() { ["Best Motion Picture - Non-English Language"] = category, ["Honor"] = "honor" } };
        var initial = await Run(workOnly);
        var unknown = workOnly with { Capture = workOnly.Capture.Replace("\"movie\"", "\"unknown\"") };
        Assert.Equal(source == "goldenGlobes", (await Run(unknown)).Sections[0].Changes[0].TitleId.HasValue);
        Assert.Null((await Run(unknown with { ConfirmIdentities = false })).Sections[0].Changes[0].TitleId);
        Assert.Null((await Run(unknown with { Capture = unknown.Capture.Replace("Sample", "Other") })).Sections[0].Changes[0].TitleId);
        Assert.Null((await Run(workOnly with { Capture = workOnly.Capture.Replace("\"movie\"", "\"series\"") })).Sections[0].Changes[0].TitleId);
        Assert.Equal(source == "oscars", initial.Sections[0].Conflicts.Any(reason => reason.StartsWith("Unresolved identity")));
        Assert.Contains((await Run(request with { Capture = sparse })).Sections[0].Conflicts, reason => reason.StartsWith("Unresolved identity"));
        Assert.Contains((await Run(workOnly with { ConfirmIdentities = false })).Sections[0].Conflicts, reason => reason.StartsWith("Unresolved identity"));
        var repeated = System.Text.Json.Nodes.JsonNode.Parse(workOnly.Capture)!;
        var film = repeated["categories"]![0]!;
        film["rawCardCount"] = 2;
        var duplicate = film["nominations"]![0]!.DeepClone();
        duplicate["work"]!["label"] = "Alternative title";
        film["nominations"]!.AsArray().Add(duplicate);
        Assert.Contains((await Run(workOnly with { Capture = repeated.ToJsonString() })).Sections[0].Conflicts,
            reason => reason.StartsWith("Unresolved identity"));
        var blocked = await Run(request);
        Assert.Null(blocked.Approval);
        var owner = Assert.Single(blocked.Legacy);
        request = request with { EditionEvidence = "Synthetic ceremony crosswalk", LegacyMatches = new() { ["Film:0"] = owner.Id }, Correction = "Verified final result" };
        Assert.Null((await Run(request with { Capture = json.Replace("tt0000001", "tt0000002") })).Approval);
        var preview = await Run(request);
        Assert.NotNull(preview.Approval);
        await Run(request, preview.Approval);
        var replay = await Run(request);
        Assert.NotNull(replay.Approval);
        Assert.Equal(2, replay.Unchanged);
        Assert.Equal(0, replay.Added + replay.Updated);
        Assert.Single(await db.AwardEditions.ToListAsync());
        Assert.Equal("Person", (await db.AwardCredits.SingleAsync()).Name);
        Assert.Null((await db.AwardNominations.SingleAsync(row => row.Id == owner.Id)).Outcome);
        if (source == "oscars")
        {
            var original = await db.OscarNominations.AsNoTracking().SingleAsync();
            Assert.True(original.IsWinner);
            Assert.Equal("Retain", original.Detail);
        }
        else
        {
            Assert.True((await db.GoldenGlobeNominations.AsNoTracking().SingleAsync()).Winner);
            Assert.True((await db.GoldenGlobeTitles.AsNoTracking().SingleAsync()).IsImdbIdManual);
        }
    }

    [Theory]
    [InlineData("oscars", "ev0000003", "99", "oscar_enrichment")]
    [InlineData("goldenGlobes", "ev0000292", "null", "golden_globe_enrichment")]
    public async Task AdminAppliesLinkedCaptureAndQueuesOnce(string source, string eventId, string number, string jobType)
    {
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("award_review_api");
        var connection = database.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connection).Options;
        await using var db = new MediaDockDbContext(options);
        var now = DateTimeOffset.UtcNow;
        db.Users.Add(new() { NormalizedEmail = "admin@example.com", GivenName = "Award", FamilyName = "Admin", Status = "active", Role = "admin",
            CreatedAt = now, UpdatedAt = now, ExternalIdentities = { new() { Issuer = GoogleSignInSettings.GoogleIssuer, Subject = "admin-subject", CreatedAt = now } } });
        db.ImdbTitles.Add(new() { ImdbId = "tt0000001", MediaType = "movie", TitleText = "Sample", UpdatedAt = now,
            Year = 2026, ImdbRating = 8m, ImdbVotes = 1000, MetadataStatus = "enriched" });
        if (source == "oscars") db.OscarMovies.Add(new() { FilmTitle = "Sample", NormalizedTitle = "sample", FilmYear = 2026,
            ImdbId = "tt0000001", StableKey = "sample", ImportedAt = now, UpdatedAt = now });
        else db.GoldenGlobeTitles.Add(new() { Title = "Sample", Year = 2027, ImdbId = "tt0000001" });
        await db.SaveChangesAsync();
        using var factory = new ApiFactory(connection, CreatePrincipal(email: "admin@example.com", subject: "admin-subject"), accessControlEnforced: true);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("RequestVerificationToken", await GetAntiforgeryTokenAsync(client));
        const string path = "/api/admin/award-imports/";
        var json = $$"""
            {"schemaVersion":1,"source":"{{source}}","eventId":"{{eventId}}","editionId":"2027/1","ceremonyYear":2027,
             "ceremonyNumber":{{number}},"sourceUrl":"https://www.imdb.com/event/{{eventId}}/2027/1/","capturedAt":"2027-01-02T00:00:00Z",
             "parserVersion":"1","completeness":"complete","categories":[{"rawLabel":"Film","sourceCategoryId":null,
             "completeness":"complete","resultStatus":"final","rawCardCount":1,"nominations":[{"sourceNominationId":"fixture-1",
             "outcome":"won","work":{"label":"Sample","imdbTitleId":"tt0000001","mediaType":"movie","releaseYear":2026},
             "credits":[],"detail":null}]}],"diagnostics":[]}
            """;
        var request = new AwardReviewRequest(json, new() { ["Film"] = "film" }, ConfirmIdentities: true);
        using var unpinned = await client.PostAsJsonAsync(path + "preview", request with { Capture = json.Replace("\"movie\"", "\"unknown\"") });
        Assert.Null((await unpinned.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<AwardReview>())!.Sections[0].Changes[0].TitleId);
        async Task Submit(int additions)
        {
            using var preview = await client.PostAsJsonAsync(path + "preview", request);
            var result = await preview.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<AwardReview>();
            Assert.NotNull(result!.Approval);
            Assert.Equal(additions, result.Added);
            Assert.NotNull(result.Sections[0].Changes[0].TitleId);
            using var message = new HttpRequestMessage(HttpMethod.Post, path + "apply") { Content = JsonContent.Create(request) };
            message.Headers.Add("X-Award-Approval", result.Approval);
            using var response = await client.SendAsync(message);
            response.EnsureSuccessStatusCode();
        }
        await Submit(1);
        await Submit(0);
        Assert.Equal(1, await db.BackgroundJobs.CountAsync(job => job.JobType == jobType));
        Assert.Single(await db.AwardNominationWorks.ToArrayAsync());
        var history = await client.GetStringAsync(path + "history");
        Assert.Contains("2027/1", history);
        Assert.Contains("reconciled", history);
        var catalog = source == "oscars" ? "/api/oscars" : "/api/golden-globes";
        Assert.Contains("Film", await client.GetStringAsync(catalog + "?result=winner"));
        Assert.Contains(source == "oscars" ? "film" : "Film", await client.GetStringAsync(catalog + "/categories"));
        Assert.Contains("Film", await client.GetStringAsync("/api/movie-awards?imdbIds=tt0000001"));
        const string recommendations = "/api/recommendations?ratingWeight=0&votesWeight=0&awardsWeight=1";
        Assert.DoesNotContain("tt0000001", await client.GetStringAsync(recommendations));
        await db.AwardCategoryParticipation.ExecuteUpdateAsync(update => update.SetProperty(row => row.Enabled, true));
        Assert.Contains("tt0000001", await client.GetStringAsync(recommendations));
    }

    [Theory]
    [InlineData("oscars", "ev0000003", "99")]
    [InlineData("goldenGlobes", "ev0000292", "null")]
    public async Task ReviewedArchiveReplaysAndFinalizes(string source, string eventId, string number)
    {
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("award_review");
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        var json = $$"""
            {"schemaVersion":1,"source":"{{source}}","eventId":"{{eventId}}","editionId":"2027/1","ceremonyYear":2027,
             "ceremonyNumber":{{number}},"sourceUrl":"https://www.imdb.com/event/{{eventId}}/2027/1/","capturedAt":"2027-01-01T00:00:00Z",
             "parserVersion":"1","completeness":"complete","categories":[{"rawLabel":"Honor","sourceCategoryId":null,
             "completeness":"complete","resultStatus":"pending","rawCardCount":1,"nominations":[{"sourceNominationId":null,
             "outcome":"pending","work":null,"credits":[{"name":"Person","imdbPersonId":"nm0000001","role":null}],"detail":null}]}],"diagnostics":[]}
            """;
        var request = new AwardReviewRequest(json, new() { ["Honor"] = "honor" }, ConfirmIdentities: true);
        async Task<AwardReview> Run(AwardReviewRequest input, string? approval = null)
        {
            await using var context = new MediaDockDbContext(options);
            return await new AwardImportReview(context).RunAsync(input, "admin", approval, default);
        }
        Assert.Null((await Run(request with { Mappings = null })).Approval);
        var preview = await Run(request);
        Assert.Equal(1, preview.Added);
        Assert.NotNull(preview.Approval);
        Assert.False(await db.AwardCaptures.AnyAsync());
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_review() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'rollback probe'; END $$;
            CREATE TRIGGER reject_review BEFORE INSERT ON award_nomination_revisions FOR EACH ROW EXECUTE FUNCTION reject_review();
            """);
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => Run(request, preview.Approval));
        Assert.Contains("rollback probe", failure.InnerException!.Message);
        Assert.False(await db.AwardEditions.AnyAsync());
        Assert.False(await db.AwardNominations.AnyAsync());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_review ON award_nomination_revisions");
        async Task<bool> Submit()
        {
            try { await Run(request, preview.Approval); return true; }
            catch (AwardReviewConflictException) { return false; }
        }
        Assert.Single((await Task.WhenAll(Submit(), Submit())).Where(success => success));
        await Assert.ThrowsAsync<AwardReviewConflictException>(() => Run(request, preview.Approval));
        var replay = await Run(request);
        Assert.Equal(1, replay.Unchanged);
        await Run(request, replay.Approval);
        var final = request with { Capture = json.Replace("\"resultStatus\":\"pending\"", "\"resultStatus\":\"final\"").Replace("pending", "won") };
        var update = await Run(final);
        Assert.Equal(1, update.Updated);
        await Run(final, update.Approval);
        Assert.Equal("won", (await db.AwardNominations.SingleAsync()).Outcome);
        Assert.Equal(1, (await Run(request)).Unchanged);
        Assert.Equal(2, await db.AwardNominationRevisions.CountAsync());
        Assert.Equal(2, await db.AwardCaptures.CountAsync());
        Assert.False((await db.AwardCategoryParticipation.SingleAsync()).Enabled);
        var document = System.Text.Json.Nodes.JsonNode.Parse(final.Capture)!;
        var categories = document["categories"]!.AsArray();
        var section = categories[0]!;
        var second = section.DeepClone();
        second["rawLabel"] = "Special";
        categories.Add(second);
        var partial = request with { Capture = document.ToJsonString(), Scope = ["Special"], Mappings = new() { ["Special"] = "special" } };
        var retry = await Run(partial);
        Assert.Equal(1, retry.Added);
        Assert.NotNull(retry.Approval);
        await Run(partial, retry.Approval);
        Assert.Equal(0, (await Run(partial)).Added);
        categories.RemoveAt(1);
        var cards = section["nominations"]!.AsArray();
        var replacement = cards[0]!.DeepClone();
        replacement["credits"]![0]!["imdbPersonId"] = "nm0000002";
        cards.Add(replacement);
        section["rawCardCount"] = 2;
        cards[0]!["outcome"] = "notWon";
        var corrected = request with { Capture = document.ToJsonString() };
        Assert.Null((await Run(corrected)).Approval);
        corrected = corrected with { Correction = "Reviewed result correction" };
        var correction = await Run(corrected);
        Assert.NotNull(correction.Approval);
        Assert.Equal(1, correction.DatabaseOnly);
        await Run(corrected, correction.Approval);
        Assert.Equal(3, await db.AwardNominations.CountAsync());
        Assert.Equal(1, await db.AwardNominations.CountAsync(row => row.Outcome == "not_won"));
        Assert.Equal(0, (await Run(corrected)).Updated);
    }
}