using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MediaDock.Api.Sources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Api")]
public sealed class GeminiPromptApiTests
{
    [Fact]
    public async Task SendsExactPromptAndPreservesProviderResponseAndQuota()
    {
        var handler = new GeminiHandler();
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_gemini_prompt_test",
            new Dictionary<string, string?> { ["RecoveryPilot:GeminiModel"] = "gemini-test" },
            configureServices: services => services.AddHttpClient<GeminiPromptService>().ConfigurePrimaryHttpMessageHandler(() => handler));
        using var saved = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest
        {
            ApiKey = "test-key", RequestsPerMinute = 10, InputTokensPerMinute = 100000, RequestsPerDay = 20
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        const string prompt = "  First line\n\u0412\u0442\u043e\u0440\u0438 \u0440\u0435\u0434  ";
        using var response = await host.Client.PostAsJsonAsync("/api/settings/providers/gemini/prompt", new { prompt });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<GeminiPromptResponse>();
        Assert.Equal("  exact\nanswer  ", result!.Text);
        Assert.Equal(17, result.ProviderResponse.GetProperty("usageMetadata").GetProperty("promptTokenCount").GetInt32());
        Assert.Equal(prompt, handler.Prompt);
        Assert.Equal(1, handler.PropertyCount);
        var reservation = await host.Db.GeminiQuotaReservations.AsNoTracking().SingleAsync();
        Assert.Equal(17, reservation.InputTokens);
        using var denied = await host.Client.PostAsJsonAsync("/api/settings/providers/gemini/prompt", new { prompt });
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ProviderThrottleBlocksSubsequentRequests()
    {
        var handler = new GeminiHandler { Throttle = true };
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_gemini_prompt_throttle_test",
            new Dictionary<string, string?> { ["RecoveryPilot:GeminiModel"] = "gemini-test" },
            configureServices: services => services.AddHttpClient<GeminiPromptService>().ConfigurePrimaryHttpMessageHandler(() => handler));
        using var saved = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest
        {
            ApiKey = "test-key", RequestsPerMinute = 10, InputTokensPerMinute = 100000, RequestsPerDay = 20
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var first = await host.Client.PostAsJsonAsync("/api/settings/providers/gemini/prompt", new { prompt = "test" });
        Assert.Equal(HttpStatusCode.BadGateway, first.StatusCode);
        Assert.NotNull((await host.Db.GeminiQuotaReservations.AsNoTracking().SingleAsync()).ProviderBlockedUntil);
        using var second = await host.Client.PostAsJsonAsync("/api/settings/providers/gemini/prompt", new { prompt = "test" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("provider_quota", await second.Content.ReadAsStringAsync());
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ProviderFailureIncludesDiagnosticsWithoutExposingKey()
    {
        var handler = new GeminiHandler { Unavailable = true };
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_gemini_prompt_error_test",
            new Dictionary<string, string?> { ["RecoveryPilot:GeminiModel"] = "gemini-test" },
            configureServices: services => services.AddHttpClient<GeminiPromptService>().ConfigurePrimaryHttpMessageHandler(() => handler));
        using var saved = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest
        {
            ApiKey = "test-key", RequestsPerMinute = 10, InputTokensPerMinute = 100000, RequestsPerDay = 20
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var response = await host.Client.PostAsJsonAsync("/api/settings/providers/gemini/prompt", new { prompt = "test" });
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("test-key", json);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.False(string.IsNullOrEmpty(root.GetProperty("traceId").GetString()));
        var diagnostic = root.GetProperty("gemini");
        Assert.Equal(503, diagnostic.GetProperty("statusCode").GetInt32());
        Assert.Equal("gemini-test", diagnostic.GetProperty("model").GetString());
        Assert.Equal("request-123", diagnostic.GetProperty("headers").GetProperty("X-Request-Id").GetString());
        Assert.Equal("[redacted]", diagnostic.GetProperty("headers").GetProperty("X-Goog-Request-Id").GetString());
        using var providerBody = JsonDocument.Parse(diagnostic.GetProperty("body").GetString()!);
        Assert.Equal("UNAVAILABLE", providerBody.RootElement.GetProperty("error").GetProperty("status").GetString());
        Assert.Equal("Try again [redacted]", providerBody.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProviderErrorHandlesPlainTextAndOversizedBodies(bool oversized)
    {
        var handler = new GeminiHandler { Unavailable = true, ErrorBody = oversized ? new string('x', 1024 * 1024 + 1) : "unavailable: test-key" };
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_gemini_prompt_body_test",
            new Dictionary<string, string?> { ["RecoveryPilot:GeminiModel"] = "gemini-test" },
            configureServices: services => services.AddHttpClient<GeminiPromptService>().ConfigurePrimaryHttpMessageHandler(() => handler));
        using var saved = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest
        {
            ApiKey = "test-key", RequestsPerMinute = 10, InputTokensPerMinute = 100000, RequestsPerDay = 20
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var response = await host.Client.PostAsJsonAsync("/api/settings/providers/gemini/prompt", new { prompt = "test" });
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var diagnostic = document.RootElement.GetProperty("gemini");
        if (oversized)
        {
            Assert.Equal(JsonValueKind.Null, diagnostic.GetProperty("body").ValueKind);
            Assert.Contains("exceeds", diagnostic.GetProperty("bodyError").GetString());
        }
        else Assert.Equal("unavailable: [redacted]", diagnostic.GetProperty("body").GetString());
    }

    [Fact]
    public async Task TransportFailureProvidesRedactedDiagnostics()
    {
        var handler = new GeminiHandler { TransportFailure = true };
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_gemini_prompt_transport_test",
            new Dictionary<string, string?> { ["RecoveryPilot:GeminiModel"] = "gemini-test" },
            configureServices: services => services.AddHttpClient<GeminiPromptService>().ConfigurePrimaryHttpMessageHandler(() => handler));
        using var saved = await host.Client.PutAsJsonAsync("/api/settings/providers/gemini", new UpdateGeminiSettingsRequest
        {
            ApiKey = "test-key", RequestsPerMinute = 10, InputTokensPerMinute = 100000, RequestsPerDay = 20
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var response = await host.Client.PostAsJsonAsync("/api/settings/providers/gemini/prompt", new { prompt = "test" });
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("test-key", json);
        using var document = JsonDocument.Parse(json);
        var diagnostic = document.RootElement.GetProperty("gemini");
        Assert.Equal(JsonValueKind.Null, diagnostic.GetProperty("statusCode").ValueKind);
        Assert.Contains("NameResolutionError", diagnostic.GetProperty("transportError").GetString());
        Assert.Contains("[redacted]", diagnostic.GetProperty("transportError").GetString());
    }

    private sealed class GeminiHandler : HttpMessageHandler
    {
        public string? Prompt { get; private set; }
        public int PropertyCount { get; private set; }
        public int Calls { get; private set; }
        public bool Throttle { get; init; }
        public bool Unavailable { get; init; }
        public bool TransportFailure { get; init; }
        public string? ErrorBody { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            PropertyCount = document.RootElement.EnumerateObject().Count();
            Prompt = document.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString();
            if (TransportFailure) throw new HttpRequestException(HttpRequestError.NameResolutionError, "DNS failed for test-key");
            if (Throttle) return new(HttpStatusCode.TooManyRequests);
            if (Unavailable)
            {
                var error = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent(ErrorBody ?? """{"error":{"status":"UNAVAILABLE","message":"Try again test\u002dkey"}}""")
                };
                error.Headers.Add("X-Request-Id", "request-123");
                error.Headers.Add("X-Goog-Request-Id", "test-key");
                return error;
            }
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"candidates":[{"content":{"parts":[{"text":"  exact\nanswer  "}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":17,"totalTokenCount":25},"modelVersion":"test"}""")
            };
        }
    }
}