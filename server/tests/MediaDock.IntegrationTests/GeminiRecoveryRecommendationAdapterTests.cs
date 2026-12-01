using System.Net;
using System.Text.Json;
using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Infrastructure")]
public sealed class GeminiRecoveryRecommendationAdapterTests
{
    [Fact]
    public async Task SelectionUsesOnlySuppliedOpaqueCandidatesAndValidatesEachResult()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_gemini_selection_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var clock = new TestClock(DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        var handler = new SelectionHandler();
        using var adapter = new GeminiRecoveryRecommendationAdapter(new PostgresGeminiQuotaLimiter(db),
            clock, handler, true, "model", "key", new(10, 100000, 100, 20));
        var evidence = new GeminiRecoveryGroup("g1", ["Original Name"], "movie", 2001, "metadata_not_found", [], 0);
        var groups = new[]
        {
            new GeminiRecoverySelectionGroup(evidence, [new("c1", "Original Name", 2001, null, "movie", null, "France")]),
            new GeminiRecoverySelectionGroup(evidence with { Id = "g2" }, [])
        };

        var selected = await adapter.SelectAsync(groups);
        Assert.Equal("ok", selected.Status);
        Assert.Equal("c1", selected.Validation!.Items["g1"].CandidateId);
        Assert.Null(selected.Validation.Items["g1"].Error);
        Assert.Equal(new RecoveryTitleQuery("Another Name", 2001), selected.Validation.Items["g2"].Query);
        clock.Now = clock.Now.AddSeconds(10);
        var unknown = await adapter.SelectAsync(groups);
        Assert.Equal("unknown_candidate", unknown.Validation!.Items["g1"].Error);
        Assert.Null(unknown.Validation.Items["g1"].CandidateId);
        var invalid = new[] { groups[0] with { Candidates = [groups[0].Candidates[0] with { Id = "tt1234567" }] } };
        Assert.Equal("invalid_input", (await adapter.SelectAsync(invalid)).Status);
        Assert.Equal(2, handler.Calls);
    }

    private sealed class SelectionHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var data = body.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString();
            using var items = JsonDocument.Parse(data!);
            Assert.Equal(2, items.RootElement.GetProperty("items").GetArrayLength());
            var candidate = items.RootElement.GetProperty("items")[0].GetProperty("candidates")[0];
            Assert.Equal("c1", candidate.GetProperty("id").GetString());
            Assert.Equal(JsonValueKind.Null, candidate.GetProperty("director").ValueKind);
            var result = JsonSerializer.Serialize(new { items = new object[]
            {
                new { id = "g1", candidateId = Calls == 1 ? "c1" : "c2", query = (object?)null, reason = "alias_year" },
                new { id = "g2", candidateId = (string?)null, query = new { title = "Another Name", year = 2001 }, reason = "alias_year" }
            } });
            var envelope = JsonSerializer.Serialize(new { candidates = new[] { new { finishReason = "STOP", content = new { parts = new[] { new { text = result } } } } } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope) };
        }
    }

    [Fact]
    public async Task DisabledInvalidAndBlockedResponsesNeverBecomeRecommendations()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_gemini_invalid_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var clock = new TestClock(DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        var handler = new ScriptedHandler();
        var limiter = new PostgresGeminiQuotaLimiter(db);
        var groups = new[] { new GeminiRecoveryGroup("g1", ["Original Name"], "movie", 2001,
            "metadata_not_found", [], 0) };
        using (var disabled = new GeminiRecoveryRecommendationAdapter(limiter, clock, handler, false, "model", "key", new(10, 100000, 100, 20)))
        {
            Assert.Equal("disabled", (await disabled.RecommendAsync(groups)).Status);
            Assert.Equal(0, handler.Calls);
        }

        handler = new ScriptedHandler();
        handler.Responses.Enqueue(new(HttpStatusCode.OK) { Content = new StringContent("[]") });
        handler.Responses.Enqueue(new(HttpStatusCode.OK) { Content = new StringContent("""{"candidates":[{"finishReason":1}]}""") });
        handler.Responses.Enqueue(new(HttpStatusCode.OK) { Content = new StringContent("""{"candidates":[{"finishReason":"SAFETY"}]}""") });
        var throttled = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        throttled.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(3));
        handler.Responses.Enqueue(throttled);
        handler.Responses.Enqueue(new(HttpStatusCode.OK) { Content = new StringContent(new string('x', 65537)) });
        handler.Responses.Enqueue(new(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) });
        using var adapter = new GeminiRecoveryRecommendationAdapter(limiter, clock, handler, true, "model", "key", new(10, 100000, 100, 20));
        for (var index = 0; index < 3; index++)
        {
            Assert.Equal("invalid_response", (await adapter.RecommendAsync(groups)).Status);
            clock.Now = clock.Now.AddSeconds(10);
        }

        var response = await adapter.RecommendAsync(groups);
        Assert.Equal("provider_quota", response.Status);
        Assert.Equal(clock.Now.AddMinutes(3), response.NextAttemptAt);
        await using (var reopened = new MediaDockDbContext(options))
        {
            var decision = await new PostgresGeminiQuotaLimiter(reopened).TryReserveAsync(new(10, 100000, 100, 20), clock.Now.AddSeconds(10), 100);
            Assert.False(decision.Decision.Allowed);
            Assert.Equal("provider_quota", decision.Decision.Reason);
            Assert.Equal(response.NextAttemptAt, decision.Decision.NextAttemptAt);
        }

        Assert.Equal("provider_quota", (await adapter.RecommendAsync(groups)).Status);
        Assert.Equal(4, handler.Calls);
        clock.Now = clock.Now.AddMinutes(3);
        Assert.Equal("invalid_response", (await adapter.RecommendAsync(groups)).Status);
        clock.Now = clock.Now.AddSeconds(10);
        Assert.Equal("transport_error", (await adapter.RecommendAsync(groups)).Status);
        Assert.Equal(6, handler.Calls);
        Assert.Equal(6, await db.GeminiQuotaReservations.AsNoTracking().CountAsync());
        Assert.All(await db.GeminiQuotaReservations.AsNoTracking().ToListAsync(), item => Assert.True(item.InputTokens > 42));
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task ThrottlePersistsWhenErrorResponseCannotBeRead()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_gemini_throttle_body_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var clock = new TestClock(DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        var handler = new ScriptedHandler();
        var throttled = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StreamContent(new BrokenStream()) };
        throttled.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(3));
        handler.Responses.Enqueue(throttled);
        using var adapter = new GeminiRecoveryRecommendationAdapter(new PostgresGeminiQuotaLimiter(db), clock, handler, true, "model", "key", new(10, 100000, 100, 20));
        var groups = new[] { new GeminiRecoveryGroup("g1", ["Original Name"], "movie", 2001, "metadata_not_found", [], 0) };
        Assert.Equal("provider_quota", (await adapter.RecommendAsync(groups)).Status);
        Assert.Equal(clock.Now.AddMinutes(3), (await db.GeminiQuotaReservations.AsNoTracking().SingleAsync()).ProviderBlockedUntil);
        Assert.Equal("provider_quota", (await adapter.RecommendAsync(groups)).Status);
        Assert.Equal(1, handler.Calls);
    }

    private sealed class BrokenStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("fixture stream interrupted"));
    }

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public Queue<HttpResponseMessage> Responses { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Responses.Dequeue());
        }
    }

    [Fact]
    public async Task FixtureResponseIsValidatedAndQuotaIsReservedBeforeDispatch()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_gemini_adapter_test").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var handler = new FixtureHandler();
        var logger = new RecordingLogger();
        using var adapter = new GeminiRecoveryRecommendationAdapter(new PostgresGeminiQuotaLimiter(db),
            TimeProvider.System, handler, true, "gemini-3.5-flash-lite", "fixture-\"key", new(10, 100000, 100, 20), logger);
        var groups = new[] { new GeminiRecoveryGroup("g1", ["Original Name"], "movie", 2001,
            "metadata_not_found", [new("Original Name", 2001)], 0) };

        var response = await adapter.RecommendAsync(groups);
        Assert.Equal("ok", response.Status);
        Assert.Equal(new RecoveryTitleQuery("Other Name", 2001), Assert.Single(response.Validation!.Items["g1"].Queries));
        Assert.Equal(1, handler.Calls);
        Assert.Equal(42, (await db.GeminiQuotaReservations.AsNoTracking().SingleAsync()).InputTokens);
        Assert.Contains(logger.Messages, message => message.Contains("generateContent request") && message.Contains("Original Name"));
        Assert.Contains(logger.Messages, message => message.Contains("response") && message.Contains("Other Name"));
        Assert.Contains(logger.Messages, message => message.Contains("response") && message.Contains("[redacted]"));
        Assert.DoesNotContain(logger.Messages, message => message.Contains("fixture-\\\"key") || message.Contains("fixture-\"key"));
        Assert.Equal("minute_quota", (await adapter.RecommendAsync(groups)).Status);
        Assert.Equal(1, handler.Calls);
        var unsafeGroups = new[] { groups[0] with { Aliases = ["https://example.test/secret"] } };
        Assert.Equal("invalid_input", (await adapter.RecommendAsync(unsafeGroups)).Status);
        var unsafeContext = new[] { groups[0] with { ReleaseContext = "Title passkey=fixture" } };
        Assert.Equal("invalid_input", (await adapter.RecommendAsync(unsafeContext)).Status);
    }

    private sealed class FixtureHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("generativelanguage.googleapis.com", request.RequestUri!.Host);
            Assert.False(request.RequestUri.Query.Contains("fixture-", StringComparison.Ordinal));
            Assert.Equal("fixture-\"key", Assert.Single(request.Headers.GetValues("x-goog-api-key")));
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(body);
            Assert.Equal("application/json", document.RootElement.GetProperty("generationConfig").GetProperty("responseMimeType").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"echo":"fixture-\"key","candidates":[{"finishReason":"STOP","content":{"parts":[{"text":"{\"items\":[{\"id\":\"g1\",\"queries\":[{\"title\":\"Other Name\",\"year\":2001}],\"reason\":\"alias\"}]}"}]}}],"usageMetadata":{"promptTokenCount":42}}""")
            };
        }
    }

    private sealed class RecordingLogger : ILogger<GeminiRecoveryRecommendationAdapter>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}