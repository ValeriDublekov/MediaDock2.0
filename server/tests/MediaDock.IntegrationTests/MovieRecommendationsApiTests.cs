using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using MediaDock.Api.Authentication;
using MediaDock.Api.Common;
using MediaDock.Api.PersonalRatings;
using MediaDock.Api.Recommendations;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Api")]
public sealed class MovieRecommendationsApiTests
{
    [Fact]
    public async Task LegacyTransferPreservesRecommendationsBeforeParticipationChanges()
    {
        await using var postgres = await SharedPostgreSql.CreateDatabaseAsync("award_recommendation_parity");
        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connectionString).Options;
        await using var db = new MediaDockDbContext(options);
        var now = DateTimeOffset.UtcNow;
        db.ImdbTitles.AddRange(
            new ImdbTitle { ImdbId = "tt9000001", TitleText = "Awarded Oscar", Year = 2025, MediaType = "movie",
                MetadataStatus = "enriched", ImdbRating = 7.5m, ImdbVotes = 1200, UpdatedAt = now },
            new ImdbTitle { ImdbId = "tt9000002", TitleText = "Awarded Globe", Year = 2025, MediaType = "movie",
                MetadataStatus = "enriched", ImdbRating = 8, ImdbVotes = 1200, UpdatedAt = now });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO oscar_movies (id, stable_key, film_title, normalized_title, film_year, imdb_id, enrichment_status, imported_at, updated_at)
            VALUES (900001, 'fixture-oscar', 'Awarded Oscar', 'awarded oscar', 2025, 'tt9000001', 'enriched', now(), now());
            INSERT INTO oscar_nominations
                (id, oscar_movie_id, import_key, ceremony, class, canonical_category, category, name, nominees, nominee_ids, detail, is_winner, imported_at, updated_at)
            VALUES (900001, 900001, 'oscar-key', 98, 'Film', 'WRITING (Adapted Screenplay)', 'WRITING (Adapted Screenplay)', 'Author', '', '', '', true, now(), now());
            INSERT INTO golden_globe_awards (id, name, category_key)
            VALUES (900001, 'Best Motion Picture - Non-English Language', 'foreign_film_foreign_language');
            INSERT INTO golden_globe_titles (id, title, year, nominee_type, imdb_id, enrichment_status, imdb_id_version, is_imdb_id_manual, enrichment_attempt_count)
            VALUES (900001, 'Awarded Globe', 2025, 'movie', 'tt9000002', 'enriched', 0, false, 0);
            INSERT INTO golden_globe_nominations (id, import_key, award_id, golden_globe_title_id, winner)
            VALUES (900001, 'globe-key', 900001, 900001, true);
            """);
        var user = new User { NormalizedEmail = "parity@example.com", GivenName = "Award", FamilyName = "Parity",
            Status = "active", Role = "user", CreatedAt = now, UpdatedAt = now };
        user.ExternalIdentities.Add(new ExternalIdentity { User = user, Issuer = GoogleSignInSettings.GoogleIssuer,
            Subject = "award-parity", CreatedAt = now });
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.PersonalRatings.Add(new PersonalRating { UserId = user.Id, ImdbId = "tt9000001", Rating = 8,
            DateRated = DateOnly.FromDateTime(now.UtcDateTime), UpdatedAt = now });
        await db.SaveChangesAsync();

        using var factory = new RecommendationsApiFactory(connectionString, CreatePrincipal("award-parity", "parity@example.com"));
        using var client = factory.CreateClient();
        const string query = "/api/recommendations?ratingWeight=0&votesWeight=0&awardsWeight=1";
        var beforeDefault = await client.GetStringAsync(query);
        var beforeWatched = await client.GetStringAsync(query + "&excludeWatched=false");
        Assert.DoesNotContain("tt9000001", beforeDefault);
        Assert.Contains("tt9000001", beforeWatched);
        Assert.Contains("tt9000002", beforeDefault);
        Assert.Equal(2, await AwardLegacyTransfer.PopulateEmptyArchiveAsync(options,
            new("test", "reviewed fixture"), now));
        Assert.Equal(beforeDefault, await client.GetStringAsync(query));
        Assert.Equal(beforeWatched, await client.GetStringAsync(query + "&excludeWatched=false"));

        var category = await db.AwardCategories.SingleAsync(item => item.StableKey == "foreign_film_foreign_language");
        await db.AwardCategoryParticipation.Where(item => item.CategoryId == category.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Enabled, false));
        Assert.DoesNotContain("tt9000002", await client.GetStringAsync(query));
        var afterToggle = await client.GetStringAsync(query + "&excludeWatched=false");
        Assert.Contains("tt9000001", afterToggle);
        Assert.DoesNotContain("tt9000002", afterToggle);
        Assert.Equal(1, await db.GoldenGlobeNominations.CountAsync());
    }

    [Fact]
    public async Task GetRecommendationsIsOwnerScopedFilteredScoredAndPaged()
    {
        await using var postgres = await SharedPostgreSql.CreateDatabaseAsync("mediadock_recommendations_api_test");
        var connectionString = postgres.GetConnectionString();
        long firstUserId;
        long secondUserId;
        await using (var db = new MediaDockDbContext(new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(connectionString).Options))
        {

            var now = DateTimeOffset.UtcNow;

            User CreateUser(string email, string subject)
            {
                var user = new User
                {
                    NormalizedEmail = email,
                    GivenName = "Recommendation",
                    FamilyName = "Test",
                    Status = "active",
                    Role = "user",
                    CreatedAt = now,
                    UpdatedAt = now
                };
                user.ExternalIdentities.Add(new ExternalIdentity
                {
                    User = user,
                    Issuer = GoogleSignInSettings.GoogleIssuer,
                    Subject = subject,
                    CreatedAt = now
                });
                return user;
            }

            var firstUser = CreateUser("recommendations-first@example.com", "recommendations-first");
            var secondUser = CreateUser("recommendations-second@example.com", "recommendations-second");
            db.Users.AddRange(firstUser, secondUser);
            await db.SaveChangesAsync();
            firstUserId = firstUser.Id;
            secondUserId = secondUser.Id;

            var titles = new Dictionary<string, ImdbTitle>(StringComparer.Ordinal);
            ImdbTitle AddTitle(
                string imdbId,
                string? titleText,
                decimal? imdbRating,
                string mediaType = "movie",
                string metadataStatus = "enriched",
                int year = 2025,
                string[]? genres = null)
            {
                var title = new ImdbTitle
                {
                    ImdbId = imdbId,
                    TitleText = titleText,
                    Year = year,
                    MediaType = mediaType,
                    ImdbRating = imdbRating,
                    ImdbVotes = 1000,
                    NormalizedVoteWeight = 0.5d,
                    PosterUrl = $"https://example.com/{imdbId}.jpg",
                    Genres = genres ?? ["Drama"],
                    MetadataStatus = metadataStatus,
                    UpdatedAt = now
                };
                titles.Add(imdbId, title);
                db.ImdbTitles.Add(title);
                return title;
            }

            AddTitle("tt3000001", "Winner One", 8m);
            AddTitle("tt3000002", "Winner Two", 8m);
            AddTitle("tt3000003", "Winner Three", 8m);
            var candidateA = AddTitle("tt3000004", "Candidate A", 7m, year: 2020, genres: ["Drama"]);
            candidateA.Metascore = 74m;
            candidateA.Countries = ["USA"];
            candidateA.Director = "A Director";
            candidateA.Plot = "A quiet story by the water.";
            candidateA.Runtime = "100 min";
            candidateA.Awards = "1 win and 3 nominations.";
            candidateA.BoxOffice = "$10 million";
            AddTitle("tt3000005", "Candidate B", 7m, year: 2022, genres: ["Comedy"]);
            AddTitle("tt3000006", "Download Only", 7m, year: 2024, genres: ["Action"]);
            AddTitle("tt3000007", "Watch List", 7m, year: 2019, genres: ["Horror"]);
            AddTitle("tt3000008", "Rated Candidate", 7m, year: 2018, genres: ["Mystery"]);
            AddTitle("tt3000009", "Series Nominee", 7m, "series", genres: ["Drama"]);
            AddTitle("tt3000010", "Linked Series", 8m, "series", genres: ["Animation"]);
            AddTitle("tt3000011", "Pending Candidate", 7m, metadataStatus: "pending");
            AddTitle("tt3000012", "Missing Rating", null);
            AddTitle("tt3000013", " ", null);
            AddTitle("tt3000014", "Unawarded Movie", 7m);
            AddTitle("tt3000015", "Unknown Award", 7m);
            AddTitle("tt3000016", "Other Rated Title", null, metadataStatus: "pending");
            await db.SaveChangesAsync();

            void AddOscarMovie(string imdbId, string stableKey, bool isWinner, int duplicateRows = 1)
            {
                var titleText = titles[imdbId].TitleText?.Trim();
                var displayTitle = string.IsNullOrEmpty(titleText) ? stableKey : titleText;
                var oscarMovie = new OscarMovie
                {
                    StableKey = stableKey,
                    FilmTitle = displayTitle,
                    NormalizedTitle = displayTitle.ToLowerInvariant(),
                    FilmYear = 2025,
                    ImdbId = imdbId,
                    EnrichmentStatus = "enriched",
                    ImportedAt = now,
                    UpdatedAt = now
                };
                for (var row = 0; row < duplicateRows; row++)
                {
                    oscarMovie.Nominations.Add(new OscarNomination
                    {
                        ImportKey = $"{stableKey}-{row}",
                        Ceremony = 97,
                        Class = "feature film",
                        CanonicalCategory = "BEST PICTURE",
                        Category = "Best Picture",
                        Name = "Producer",
                        Nominees = "Producer",
                        NomineeIds = string.Empty,
                        Detail = string.Empty,
                        IsWinner = isWinner,
                        ImportedAt = now,
                        UpdatedAt = now
                    });
                }

                db.OscarMovies.Add(oscarMovie);
            }

            AddOscarMovie("tt3000001", "recommendation-winner-one", true, duplicateRows: 2);
            AddOscarMovie("tt3000002", "recommendation-winner-two", true);
            AddOscarMovie("tt3000003", "recommendation-winner-three", true);
            AddOscarMovie("tt3000004", "recommendation-candidate-a", false, duplicateRows: 2);
            AddOscarMovie("tt3000005", "recommendation-candidate-b", false);
            AddOscarMovie("tt3000007", "recommendation-watch-list", false);
            AddOscarMovie("tt3000008", "recommendation-rated-candidate", false);
            AddOscarMovie("tt3000011", "recommendation-pending-candidate", false);
            AddOscarMovie("tt3000012", "recommendation-missing-rating", false);
            AddOscarMovie("tt3000013", "recommendation-empty-title", false);

            var dramaAward = new GoldenGlobeAward
            {
                Name = "Best Motion Picture - Drama",
                CategoryKey = "best_motion_picture_drama"
            };
            var unknownAward = new GoldenGlobeAward
            {
                Name = "Unmapped Movie Award",
                CategoryKey = "award_other"
            };
            var televisionAward = new GoldenGlobeAward
            {
                Name = "Best Television Series - Drama",
                CategoryKey = "best_television_series_drama"
            };
            db.GoldenGlobeAwards.AddRange(dramaAward, unknownAward, televisionAward);
            db.GoldenGlobeNominations.AddRange(
                CreateGoldenGlobeNomination("recommendation-download-only", "Download Only", "movie", "tt3000006", dramaAward),
                CreateGoldenGlobeNomination("recommendation-unknown-award", "Unknown Award", "movie", "tt3000015", unknownAward),
                CreateGoldenGlobeNomination("recommendation-series-nominee", "Series Nominee", "series", "tt3000009", televisionAward),
                CreateGoldenGlobeNomination("recommendation-linked-series", "Linked Series", "movie", "tt3000010", dramaAward),
                CreateGoldenGlobeNomination("recommendation-unmatched", "Unmatched Nominee", "movie", null, dramaAward));
            await db.SaveChangesAsync();

            void AddRating(long userId, string imdbId, int rating) => db.PersonalRatings.Add(new PersonalRating
            {
                UserId = userId,
                ImdbId = imdbId,
                Rating = rating,
                UpdatedAt = now
            });

            AddRating(firstUserId, "tt3000001", 10);
            AddRating(firstUserId, "tt3000002", 10);
            AddRating(firstUserId, "tt3000003", 10);
            AddRating(firstUserId, "tt3000008", 1);
            AddRating(firstUserId, "tt3000016", 1);
            AddRating(secondUserId, "tt3000001", 1);
            AddRating(secondUserId, "tt3000002", 1);
            AddRating(secondUserId, "tt3000003", 1);
            AddRating(secondUserId, "tt3000004", 1);
            db.ImdbFavoriteMovies.AddRange(
                new ImdbFavoriteMovie
                {
                    UserId = firstUserId,
                    ImdbId = "tt3000006",
                    ToDownload = true,
                    AddedFromCatalog = true,
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new ImdbFavoriteMovie
                {
                    UserId = firstUserId,
                    ImdbId = "tt3000007",
                    ToWatch = true,
                    AddedFromCatalog = true,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            await db.SaveChangesAsync();
        }

        static GoldenGlobeNomination CreateGoldenGlobeNomination(
            string importKey,
            string title,
            string nomineeType,
            string? imdbId,
            GoldenGlobeAward award) => new()
        {
            ImportKey = importKey,
            Winner = false,
            Award = award,
            GoldenGlobeTitle = new GoldenGlobeTitle
            {
                Title = title,
                Year = 2025,
                NomineeType = nomineeType,
                ImdbId = imdbId,
                EnrichmentStatus = "enriched"
            }
        };

        var firstPrincipal = CreatePrincipal("recommendations-first", "recommendations-first@example.com");
        const string weights = "ratingWeight=0.5&votesWeight=0.25&awardsWeight=0.25";
        using var anonymousFactory = new RecommendationsApiFactory(connectionString, null);
        using var anonymousClient = anonymousFactory.CreateClient();
        using var anonymousResponse = await anonymousClient.GetAsync($"/api/recommendations?{weights}");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
        using var anonymousGenresResponse = await anonymousClient.GetAsync("/api/recommendations/genres");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousGenresResponse.StatusCode);

        using var unknownFactory = new RecommendationsApiFactory(
            connectionString,
            CreatePrincipal("recommendations-unknown", "unknown@example.com"));
        using var unknownClient = unknownFactory.CreateClient();
        using var unknownResponse = await unknownClient.GetAsync($"/api/recommendations?{weights}");
        Assert.Equal(HttpStatusCode.Forbidden, unknownResponse.StatusCode);

        using var firstFactory = new RecommendationsApiFactory(connectionString, firstPrincipal);
        using var firstClient = firstFactory.CreateClient();
        using var firstResponse = await firstClient.GetAsync($"/api/recommendations?{weights}");
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var firstPage = await firstResponse.Content.ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.NotNull(firstPage);
        Assert.Equal(1, firstPage.Page);
        Assert.Equal(25, firstPage.PageSize);
        Assert.Equal(3, firstPage.TotalCount);
        Assert.Equal(1, firstPage.TotalPages);
        Assert.Equal(new YearBounds(2020, 2025), firstPage.YearBounds);
        Assert.Equal(
            ["tt3000004", "tt3000005", "tt3000015"],
            firstPage.Items.Select(item => item.ImdbId));

        using var genresResponse = await firstClient.GetAsync("/api/recommendations/genres");
        Assert.Equal(HttpStatusCode.OK, genresResponse.StatusCode);
        Assert.Equal(
            ["Action", "Comedy", "Drama", "Horror", "Mystery"],
            await genresResponse.Content.ReadFromJsonAsync<string[]>());

        using var seriesGenresResponse = await firstClient.GetAsync("/api/recommendations/genres?mediaType=series");
        Assert.Equal(HttpStatusCode.OK, seriesGenresResponse.StatusCode);
        Assert.Equal(
            ["Animation", "Drama"],
            await seriesGenresResponse.Content.ReadFromJsonAsync<string[]>());

        using var seriesResponse = await firstClient.GetAsync($"/api/recommendations?{weights}&mediaType=series");
        Assert.Equal(HttpStatusCode.OK, seriesResponse.StatusCode);
        var seriesPage = await seriesResponse.Content.ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.NotNull(seriesPage);
        Assert.Equal(1, seriesPage.TotalCount);
        var seriesCandidate = Assert.Single(seriesPage.Items);
        Assert.Equal("tt3000009", seriesCandidate.ImdbId);
        Assert.Equal("series", seriesCandidate.MediaType);
        Assert.True(seriesCandidate.PopularityComponent > 0m);
        Assert.Equal("golden_globes", Assert.Single(seriesCandidate.AwardEvents).AwardSource);
        using var invalidMediaTypeResponse = await firstClient.GetAsync(
            $"/api/recommendations?{weights}&mediaType=episode");
        Assert.Equal(HttpStatusCode.BadRequest, invalidMediaTypeResponse.StatusCode);

        using var filteredResponse = await firstClient.GetAsync(
            $"/api/recommendations?{weights}&yearFrom=2021&yearTo=2024&genres=Comedy&genres=Action");
        Assert.Equal(HttpStatusCode.OK, filteredResponse.StatusCode);
        var filteredPage = await filteredResponse.Content.ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.NotNull(filteredPage);
        Assert.Equal(1, filteredPage.TotalCount);
        Assert.Equal(new YearBounds(2020, 2025), filteredPage.YearBounds);
        Assert.Equal(["tt3000005"], filteredPage.Items.Select(item => item.ImdbId).Order());

        var candidate = firstPage.Items[0];
        Assert.Equal("Candidate A", candidate.Title);
        Assert.Equal("movie", candidate.MediaType);
        Assert.Equal(74m, candidate.Metascore);
        Assert.Equal(["USA"], candidate.Countries);
        Assert.Equal("A Director", candidate.Director);
        Assert.Equal("A quiet story by the water.", candidate.Plot);
        Assert.Equal("100 min", candidate.Runtime);
        Assert.Equal("1 win and 3 nominations.", candidate.Awards);
        Assert.Equal("$10 million", candidate.BoxOffice);
        Assert.Equal(0.5m, candidate.PopularityComponent);
        Assert.Equal(6.7m, candidate.RatingComponent);
        Assert.Equal(1.2109375m, candidate.AwardComponent);
        Assert.Equal(1.2109375m, candidate.AwardEvents.Single().AdjustedPoints);
        Assert.Equal("nomination", candidate.AwardEvents.Single().Outcome);
        Assert.Equal<int?>(97, candidate.AwardEvents.Single().Ceremony);
        Assert.Null(candidate.AwardEvents.Single().CeremonyYear);
        Assert.Equal(0.5m, candidate.RatingWeight);
        Assert.Equal(0.25m, candidate.VotesWeight);
        Assert.Equal(0.25m, candidate.AwardsWeight);
        Assert.InRange(candidate.FinalScore, 0m, 10m);

        var unknownCategory = firstPage.Items.Single(item => item.ImdbId == "tt3000015");
        Assert.Equal("award_other", unknownCategory.AwardEvents.Single().CategoryKey);
        Assert.Equal(0.5m, unknownCategory.AwardComponent);

        using var firstSortedPageResponse = await firstClient.GetAsync(
            $"/api/recommendations?{weights}&page=1&pageSize=1");
        var firstSortedPage = await firstSortedPageResponse.Content.ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.Equal("tt3000004", firstSortedPage?.Items.Single().ImdbId);
        using var secondSortedPageResponse = await firstClient.GetAsync(
            $"/api/recommendations?{weights}&page=2&pageSize=1");
        var secondSortedPage = await secondSortedPageResponse.Content.ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.Equal("tt3000005", secondSortedPage?.Items.Single().ImdbId);
        using var pastEndResponse = await firstClient.GetAsync(
            $"/api/recommendations?{weights}&page=5&pageSize=1");
        var pastEndPage = await pastEndResponse.Content.ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.Empty(pastEndPage!.Items);
        Assert.Equal(3, pastEndPage.TotalCount);
        Assert.Equal(3, pastEndPage.TotalPages);

        using var invalidSumResponse = await firstClient.GetAsync(
            "/api/recommendations?ratingWeight=0.5&votesWeight=0.25&awardsWeight=0.3");
        Assert.Equal(HttpStatusCode.BadRequest, invalidSumResponse.StatusCode);
        using var missingWeightsResponse = await firstClient.GetAsync("/api/recommendations");
        Assert.Equal(HttpStatusCode.BadRequest, missingWeightsResponse.StatusCode);
        using var invalidPageSizeResponse = await firstClient.GetAsync(
            $"/api/recommendations?{weights}&pageSize=101");
        Assert.Equal(HttpStatusCode.BadRequest, invalidPageSizeResponse.StatusCode);
        using var invalidYearRangeResponse = await firstClient.GetAsync(
            $"/api/recommendations?{weights}&yearFrom=2025&yearTo=2020");
        Assert.Equal(HttpStatusCode.BadRequest, invalidYearRangeResponse.StatusCode);

        using var secondFactory = new RecommendationsApiFactory(
            connectionString,
            CreatePrincipal("recommendations-second", "recommendations-second@example.com"));
        using var secondClient = secondFactory.CreateClient();
        using var secondResponse = await secondClient.GetAsync($"/api/recommendations?{weights}");
        var secondPage = await secondResponse.Content.ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        Assert.NotNull(secondPage);
        Assert.Equal(5, secondPage.TotalCount);
        Assert.DoesNotContain(secondPage.Items, item => item.ImdbId == "tt3000004");
        Assert.Contains(secondPage.Items, item => item.ImdbId == "tt3000007");
        Assert.Contains(secondPage.Items, item => item.ImdbId == "tt3000008");
        Assert.Equal(1m, secondPage.Items.Single(item => item.ImdbId == "tt3000005").AwardComponent);

        using var enforcedFactory = new RecommendationsApiFactory(connectionString, firstPrincipal, accessControlEnforced: true);
        using var enforcedClient = enforcedFactory.CreateClient();
        using var enforcedResponse = await enforcedClient.GetAsync($"/api/recommendations?{weights}");
        Assert.Equal(HttpStatusCode.OK, enforcedResponse.StatusCode);
        var enforcedPage = await enforcedResponse.Content.ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.Equal(firstPage.TotalCount, enforcedPage?.TotalCount);
        Assert.Equal(firstPage.Items.Select(item => item.ImdbId), enforcedPage?.Items.Select(item => item.ImdbId));

        const string watchedPath = "/api/recommendations/tt3000005/watched";
        using var missingTokenResponse = await firstClient.PostAsJsonAsync(watchedPath, new { rating = 9 });
        Assert.Equal(HttpStatusCode.BadRequest, missingTokenResponse.StatusCode);

        var requestToken = await GetAntiforgeryTokenAsync(firstClient);
        using var invalidRatingRequest = new HttpRequestMessage(HttpMethod.Post, watchedPath)
        {
            Content = JsonContent.Create(new { rating = 11 })
        };
        invalidRatingRequest.Headers.Add("RequestVerificationToken", requestToken);
        using var invalidRatingResponse = await firstClient.SendAsync(invalidRatingRequest);
        Assert.Equal(HttpStatusCode.BadRequest, invalidRatingResponse.StatusCode);

        using var markWatchedRequest = new HttpRequestMessage(HttpMethod.Post, watchedPath)
        {
            Content = JsonContent.Create(new { rating = 9 })
        };
        markWatchedRequest.Headers.Add("RequestVerificationToken", requestToken);
        using var markWatchedResponse = await firstClient.SendAsync(markWatchedRequest);
        Assert.Equal(HttpStatusCode.NoContent, markWatchedResponse.StatusCode);

        using var markSeriesWatchedRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/recommendations/tt3000009/watched")
        {
            Content = JsonContent.Create(new { rating = 8, mediaType = "series" })
        };
        markSeriesWatchedRequest.Headers.Add("RequestVerificationToken", requestToken);
        using var markSeriesWatchedResponse = await firstClient.SendAsync(markSeriesWatchedRequest);
        Assert.Equal(HttpStatusCode.NoContent, markSeriesWatchedResponse.StatusCode);

        using var refreshedSeriesResponse = await firstClient.GetAsync(
            $"/api/recommendations?{weights}&mediaType=series");
        var refreshedSeriesPage = await refreshedSeriesResponse.Content
            .ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.Equal(0, refreshedSeriesPage?.TotalCount);

        using var personalRatingsResponse = await firstClient.GetAsync("/api/personal-ratings");
        var personalRatings = await personalRatingsResponse.Content.ReadFromJsonAsync<PageResponse<PersonalRatingResponse>>();
        Assert.True(personalRatings!.Items.Single(item => item.ImdbId == "tt3000005").IsManuallyAdded);
        Assert.True(personalRatings.Items.Single(item => item.ImdbId == "tt3000009").IsManuallyAdded);

        using var refreshedRecommendationsResponse = await firstClient.GetAsync($"/api/recommendations?{weights}");
        var refreshedRecommendations = await refreshedRecommendationsResponse.Content
            .ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.Equal(2, refreshedRecommendations?.TotalCount);
        Assert.DoesNotContain(refreshedRecommendations!.Items, item => item.ImdbId == "tt3000005");

        using var includeWatchedResponse = await firstClient.GetAsync($"/api/recommendations?{weights}&excludeWatched=false");
        var includeWatchedPage = await includeWatchedResponse.Content
            .ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.Equal(HttpStatusCode.OK, includeWatchedResponse.StatusCode);
        Assert.Equal(7, includeWatchedPage?.TotalCount);
        Assert.Contains(includeWatchedPage!.Items, item => item.ImdbId == "tt3000001");
        Assert.Contains(includeWatchedPage.Items, item => item.ImdbId == "tt3000002");
        Assert.Contains(includeWatchedPage.Items, item => item.ImdbId == "tt3000003");
        Assert.Contains(includeWatchedPage.Items, item => item.ImdbId == "tt3000005");
        Assert.Contains(includeWatchedPage.Items, item => item.ImdbId == "tt3000008");
        Assert.True(includeWatchedPage.Items.Single(item => item.ImdbId == "tt3000005").IsWatched);
        Assert.True(includeWatchedPage.Items.Single(item => item.ImdbId == "tt3000008").IsWatched);
        Assert.DoesNotContain(includeWatchedPage.Items, item => item.ImdbId == "tt3000007");

        using var secondUserAfterWriteResponse = await secondClient.GetAsync($"/api/recommendations?{weights}");
        var secondUserAfterWrite = await secondUserAfterWriteResponse.Content
            .ReadFromJsonAsync<PageResponse<RecommendationResponse>>();
        Assert.Contains(secondUserAfterWrite!.Items, item => item.ImdbId == "tt3000005");

        await using var verifyDb = new MediaDockDbContext(new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql(connectionString)
            .Options);
        var manuallyAddedRating = await verifyDb.PersonalRatings.AsNoTracking()
            .SingleAsync(rating => rating.UserId == firstUserId && rating.ImdbId == "tt3000005");
        Assert.Equal(9, manuallyAddedRating.Rating);
        Assert.Equal(DateOnly.FromDateTime(manuallyAddedRating.UpdatedAt.UtcDateTime), manuallyAddedRating.DateRated);
        Assert.True(manuallyAddedRating.IsManuallyAdded);
    }

    private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/antiforgery");
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<AntiforgeryTokenResponse>();
        return token!.RequestToken;
    }

    private static ClaimsPrincipal CreatePrincipal(string subject, string email) => new(new ClaimsIdentity(
    [
        new Claim(GoogleSignInSettings.IssuerClaimType, GoogleSignInSettings.GoogleIssuer),
        new Claim("sub", subject),
        new Claim("email", email),
        new Claim("email_verified", "true")
    ], "test-google"));

    private sealed class RecommendationsApiFactory(
        string connectionString,
        ClaimsPrincipal? principal,
        bool accessControlEnforced = false) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:MediaDock"] = connectionString,
                    ["Authentication:Google:Enabled"] = "false",
                    ["AccessControl:Enforced"] = accessControlEnforced.ToString()
                }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.AddAuthentication()
                    .AddScheme<TestAuthenticationOptions, TestAuthenticationHandler>(
                        TestAuthenticationOptions.Scheme,
                        options => options.Principal = principal);
                services.PostConfigure<AuthenticationOptions>(options =>
                    options.DefaultAuthenticateScheme = TestAuthenticationOptions.Scheme);
            });
        }
    }

    private sealed class TestAuthenticationOptions : AuthenticationSchemeOptions
    {
        public const string Scheme = "RecommendationTest";
        public ClaimsPrincipal? Principal { get; set; }
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<TestAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<TestAuthenticationOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Options.Principal is null)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var ticket = new AuthenticationTicket(Options.Principal, TestAuthenticationOptions.Scheme);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}