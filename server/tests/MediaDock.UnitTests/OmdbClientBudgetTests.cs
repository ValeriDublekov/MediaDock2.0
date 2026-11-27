using System.Net;
using MediaDock.Application.Metadata;
using MediaDock.Infrastructure.Metadata;

namespace MediaDock.UnitTests;

public sealed class OmdbClientBudgetTests
{
    [Fact]
    public async Task AttemptBudgetStopsImplicitFallbackBeforeHttpDispatch()
    {
        var budget = new SequentialAttemptBudget(true, false);
        var handler = new NotFoundHandler();
        using var httpClient = new HttpClient(handler);
        var client = new OmdbClient(httpClient, "test-key", attemptBudget: budget);

        var result = await client.LookupAsync("Example Film", 1984, "movie", requestPurpose: OmdbRequestPurpose.RssMatchRecovery);

        Assert.Equal(MetadataLookupStatus.RequestBudgetExhausted, result.Status);
        Assert.Equal("attempt_budget_exhausted", result.ErrorCode);
        Assert.Equal(1, result.HttpAttempts);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(2, budget.ReservationCount);
    }

    [Fact]
    public async Task AttemptBudgetStopsSearchBeforeHttpDispatch()
    {
        var budget = new SequentialAttemptBudget(false);
        var handler = new SearchResultsHandler();
        using var httpClient = new HttpClient(handler);
        var client = new OmdbClient(httpClient, "test-key", attemptBudget: budget);

        var result = await client.SearchAsync("Example Film", "movie", 1, requestPurpose: OmdbRequestPurpose.RssMatchRecovery);

        Assert.Equal(MetadataLookupStatus.RequestBudgetExhausted, result.Status);
        Assert.Equal("attempt_budget_exhausted", result.ErrorCode);
        Assert.Equal(0, result.HttpAttempts);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task RecoveryPurposeAndAttemptBudgetMustBeUsedTogether()
    {
        var handler = new NotFoundHandler();
        using var httpClient = new HttpClient(handler);
        var ordinaryClient = new OmdbClient(httpClient, "test-key");
        var recoveryClient = new OmdbClient(httpClient, "test-key", attemptBudget: new SequentialAttemptBudget(true));

        var missingBudget = await ordinaryClient.LookupAsync("Example", null, "movie", requestPurpose: OmdbRequestPurpose.RssMatchRecovery);
        var wrongPurpose = await recoveryClient.LookupAsync("Example", null, "movie");
        Assert.Equal("invalid_recovery_budget", missingBudget.ErrorCode);
        Assert.Equal("invalid_recovery_budget", wrongPurpose.ErrorCode);
        Assert.Equal(0, handler.RequestCount);
    }

    private sealed class SequentialAttemptBudget(params bool[] results) : IOmdbAttemptBudget
    {
        public int ReservationCount { get; private set; }

        public Task<OmdbRecoveryReservation> TryReserveRequestAsync(
            DateOnly utcDate, int dailyRequestLimit, DateTimeOffset requestAt, CancellationToken cancellationToken = default) =>
            Task.FromResult(ReservationCount < results.Length && results[ReservationCount++]
                ? OmdbRecoveryReservation.Allowed : OmdbRecoveryReservation.AttemptBudgetExhausted);
    }

    [Fact]
    public async Task LookupDoesNotSendFallbackWhenBudgetIsExhausted()
    {
        var budget = new SequentialRequestBudget(true, false);
        var handler = new NotFoundHandler();
        using var httpClient = new HttpClient(handler);
        var client = new OmdbClient(
            httpClient,
            "test-key",
            requestBudget: budget,
            dailyRequestLimit: 1);

        var result = await client.LookupAsync(
            "Example Film",
            1984,
            "movie",
            requestPurpose: OmdbRequestPurpose.OscarEnrichment);

        Assert.Equal(MetadataLookupStatus.RequestBudgetExhausted, result.Status);
        Assert.Equal("daily_budget_exhausted", result.ErrorCode);
        Assert.Equal(1, result.HttpAttempts);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(2, budget.ReservationCount);
        Assert.All(budget.RequestPurposes, purpose => Assert.Equal(OmdbRequestPurpose.OscarEnrichment, purpose));
    }

    [Fact]
    public async Task LookupUsesImdbIdWithoutTitleOrYearFallback()
    {
        var handler = new NotFoundHandler();
        using var httpClient = new HttpClient(handler);
        var client = new OmdbClient(httpClient, "test-key");

        var result = await client.LookupAsync(
            "Glass Onion: A Knives Out Mystery",
            2022,
            "movie",
            requestPurpose: OmdbRequestPurpose.OscarEnrichment,
            imdbId: "tt11564570");

        Assert.Equal(MetadataLookupStatus.ConfirmedNotFound, result.Status);
        Assert.Equal(1, handler.RequestCount);
        Assert.Contains("&i=tt11564570", handler.LastRequestUri!.Query);
        Assert.DoesNotContain("&t=", handler.LastRequestUri.Query);
        Assert.DoesNotContain("&y=", handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task SeriesLookupUsesYearThenRetriesWithoutYearWhenNotFound()
    {
        var handler = new SeriesFallbackHandler();
        using var httpClient = new HttpClient(handler);
        var client = new OmdbClient(httpClient, "test-key");

        var result = await client.LookupAsync("East of Eden", 2026, "series");

        Assert.Equal(MetadataLookupStatus.ConfirmedNotFound, result.Status);
        Assert.Equal(2, result.HttpAttempts);
        Assert.Equal(2, handler.RequestUris.Count);
        Assert.Contains("&t=East%20of%20Eden", handler.RequestUris[0].Query);
        Assert.Contains("&type=series", handler.RequestUris[0].Query);
        Assert.Contains("&y=2026", handler.RequestUris[0].Query);
        Assert.Contains("&t=East%20of%20Eden", handler.RequestUris[1].Query);
        Assert.Contains("&type=series", handler.RequestUris[1].Query);
        Assert.DoesNotContain("&y=", handler.RequestUris[1].Query);
    }

    [Fact]
    public async Task LookupCanUseImdbIdWithoutTitle()
    {
        var handler = new NotFoundHandler();
        using var httpClient = new HttpClient(handler);
        var client = new OmdbClient(httpClient, "test-key");

        var result = await client.LookupAsync(
            string.Empty,
            null,
            "movie",
            requestPurpose: OmdbRequestPurpose.OscarEnrichment,
            imdbId: "tt11564570");

        Assert.Equal(MetadataLookupStatus.ConfirmedNotFound, result.Status);
        Assert.Equal(1, handler.RequestCount);
        Assert.Contains("&i=tt11564570", handler.LastRequestUri!.Query);
        Assert.DoesNotContain("&t=", handler.LastRequestUri.Query);
        Assert.DoesNotContain("&type=", handler.LastRequestUri.Query);
        Assert.DoesNotContain("&y=", handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task ExactImdbLookupUsesTheSharedEnrichmentBudgetPurpose()
    {
        var budget = new SequentialRequestBudget(false);
        var handler = new NotFoundHandler();
        using var httpClient = new HttpClient(handler);
        var client = new OmdbClient(
            httpClient,
            "test-key",
            requestBudget: budget,
            dailyRequestLimit: 1);

        var result = await client.LookupAsync(
            string.Empty,
            null,
            "movie",
            requestPurpose: OmdbRequestPurpose.ImdbTitleEnrichment,
            imdbId: "tt11564570");

        Assert.Equal(MetadataLookupStatus.RequestBudgetExhausted, result.Status);
        Assert.Equal("daily_budget_exhausted", result.ErrorCode);
        Assert.Equal(0, result.HttpAttempts);
        Assert.Equal(0, handler.RequestCount);
        Assert.Equal([OmdbRequestPurpose.ImdbTitleEnrichment], budget.RequestPurposes);
    }

    [Fact]
    public async Task LookupPersistsProviderQuotaExhaustionForTheReservedUtcDay()
    {
        var budget = new SequentialRequestBudget(true);
        var handler = new QuotaExceededHandler();
        using var httpClient = new HttpClient(handler);
        var client = new OmdbClient(
            httpClient,
            "test-key",
            requestBudget: budget,
            dailyRequestLimit: 10);

        var result = await client.LookupAsync("Example Series", null, "series");

        Assert.Equal(MetadataLookupStatus.QuotaExceeded, result.Status);
        Assert.Equal(1, result.HttpAttempts);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(budget.ReservedDays.Single(), budget.ProviderErrorDate);
        Assert.Equal("quota_exceeded", budget.ProviderErrorCode);
        Assert.True(budget.ProviderQuotaExceeded);
    }

    [Fact]
    public async Task LookupPersistsSafeCodeForAuthenticationFailure()
    {
        var budget = new SequentialRequestBudget(true);
        using var httpClient = new HttpClient(new UnauthorizedHandler());
        var client = new OmdbClient(
            httpClient,
            "test-key",
            requestBudget: budget,
            dailyRequestLimit: 10);

        var result = await client.LookupAsync("Example Film", null, "movie");

        Assert.Equal(MetadataLookupStatus.AuthenticationFailure, result.Status);
        Assert.Equal("authentication_failed", result.ErrorCode);
        Assert.Equal("authentication_failed", budget.ProviderErrorCode);
        Assert.False(budget.ProviderQuotaExceeded);
    }

    [Fact]
    public async Task LookupPersistsSuccessfulProviderResponseTime()
    {
        var budget = new SequentialRequestBudget(true);
        using var httpClient = new HttpClient(new NotFoundHandler());
        var client = new OmdbClient(
            httpClient,
            "test-key",
            requestBudget: budget,
            dailyRequestLimit: 10);

        var result = await client.LookupAsync(
            "Example Film",
            null,
            "movie",
            requestPurpose: OmdbRequestPurpose.RssIngestion);

        Assert.Equal(MetadataLookupStatus.ConfirmedNotFound, result.Status);
        Assert.NotNull(budget.ProviderSuccessDate);
        Assert.NotNull(budget.ProviderSuccessAt);
    }

    [Fact]
    public async Task SearchReservesEachPageAndSendsSearchParameters()
    {
        var budget = new SequentialRequestBudget(true, false);
        var handler = new SearchResultsHandler();
        using var httpClient = new HttpClient(handler);
        var client = new OmdbClient(
            httpClient,
            "test-key",
            requestBudget: budget,
            dailyRequestLimit: 2);

        var firstPage = await client.SearchAsync(
            "Film & Story",
            "movie",
            1,
            requestPurpose: OmdbRequestPurpose.GoldenGlobeEnrichment);
        var secondPage = await client.SearchAsync(
            "Film & Story",
            "movie",
            2,
            requestPurpose: OmdbRequestPurpose.GoldenGlobeEnrichment);

        Assert.Equal(MetadataLookupStatus.Found, firstPage.Status);
        Assert.Equal(1, firstPage.HttpAttempts);
        Assert.Equal(MetadataLookupStatus.RequestBudgetExhausted, secondPage.Status);
        Assert.Equal(0, secondPage.HttpAttempts);
        Assert.Equal(1, handler.RequestCount);
        Assert.Contains("&s=Film%20%26%20Story", handler.LastRequestUri!.Query);
        Assert.Contains("&type=movie", handler.LastRequestUri.Query);
        Assert.Contains("&page=1", handler.LastRequestUri.Query);
        var candidate = Assert.Single(firstPage.Candidates);
        Assert.Equal("Film: Story", candidate.Title);
        Assert.Equal(2024, candidate.Year);
        Assert.Equal("tt12345678", candidate.ImdbId);
        Assert.Equal("movie", candidate.SourceType);
        Assert.Equal(2, budget.ReservationCount);
        Assert.All(budget.RequestPurposes, purpose => Assert.Equal(OmdbRequestPurpose.GoldenGlobeEnrichment, purpose));
    }

    [Fact]
    public async Task SearchCanOmitTheMediaTypeFilter()
    {
        var handler = new SearchResultsHandler();
        using var httpClient = new HttpClient(handler);
        var client = new OmdbClient(httpClient, "test-key");

        var result = await client.SearchAsync(
            "Too Big To Fail",
            null,
            1,
            requestPurpose: OmdbRequestPurpose.GoldenGlobeEnrichment);

        Assert.Equal(MetadataLookupStatus.Found, result.Status);
        Assert.DoesNotContain("&type=", handler.LastRequestUri!.Query);
        Assert.Equal("movie", Assert.Single(result.Candidates).SourceType);
    }

    private sealed class SequentialRequestBudget(params bool[] reservations) : IOmdbRequestBudget
    {
        private readonly Queue<bool> _reservations = new(reservations);

        public int ReservationCount => RequestPurposes.Count;
        public List<OmdbRequestPurpose> RequestPurposes { get; } = [];
        public List<DateOnly> ReservedDays { get; } = [];
        public DateOnly? ProviderErrorDate { get; private set; }
        public DateOnly? ProviderSuccessDate { get; private set; }
        public DateTimeOffset? ProviderSuccessAt { get; private set; }
        public DateOnly? ResetDate { get; private set; }
        public string? ProviderErrorCode { get; private set; }
        public bool ProviderQuotaExceeded { get; private set; }

        public Task<bool> TryReserveAsync(
            DateOnly utcDate,
            OmdbRequestPurpose requestPurpose,
            int dailyRequestLimit,
            CancellationToken cancellationToken = default,
            DateTimeOffset? requestAt = null)
        {
            RequestPurposes.Add(requestPurpose);
            ReservedDays.Add(utcDate);
            return Task.FromResult(_reservations.Dequeue());
        }

        public Task RecordProviderErrorAsync(
            DateOnly utcDate,
            string errorCode,
            bool providerQuotaExceeded,
            CancellationToken cancellationToken = default,
            DateTimeOffset? errorAt = null)
        {
            ProviderErrorDate = utcDate;
            ProviderErrorCode = errorCode;
            ProviderQuotaExceeded = providerQuotaExceeded;
            return Task.CompletedTask;
        }

        public Task RecordProviderSuccessAsync(
            DateOnly utcDate,
            CancellationToken cancellationToken = default,
            DateTimeOffset? completedAt = null)
        {
            ProviderSuccessDate = utcDate;
            ProviderSuccessAt = completedAt;
            return Task.CompletedTask;
        }

        public Task MarkQuotaRecoveryAttemptedAsync(
            DateOnly utcDate,
            DateTimeOffset attemptedAt,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task MarkQuotaRecoverySucceededAsync(
            DateOnly utcDate,
            DateTimeOffset succeededAt,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ResetDailyUsageAsync(DateOnly utcDate, CancellationToken cancellationToken = default)
        {
            ResetDate = utcDate;
            return Task.CompletedTask;
        }
    }

    private sealed class NotFoundHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestCount++;
            LastRequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"Response":"False","Error":"Movie not found!"}""")
            });
        }
    }

    private sealed class SeriesFallbackHandler : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestUris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"Response":"False","Error":"Series not found!"}""")
            });
        }
    }

    private sealed class QuotaExceededHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"Response":"False","Error":"Request limit reached!"}""")
            });
        }
    }

    private sealed class UnauthorizedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }
    }

    private sealed class SearchResultsHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestCount++;
            LastRequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"Response":"True","Search":[{"Title":"Film: Story","Year":"2024","imdbID":"TT12345678","Type":"movie"}],"totalResults":"1"}""")
            });
        }
    }
}