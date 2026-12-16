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
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        Assert.NotNull((await host.Db.GeminiQuotaReservations.AsNoTracking().SingleAsync()).ProviderBlockedUntil);
        using var second = await host.Client.PostAsJsonAsync("/api/settings/providers/gemini/prompt", new { prompt = "test" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("provider_quota", await second.Content.ReadAsStringAsync());
        Assert.Equal(1, handler.Calls);
    }

    private sealed class GeminiHandler : HttpMessageHandler
    {
        public string? Prompt { get; private set; }
        public int PropertyCount { get; private set; }
        public int Calls { get; private set; }
        public bool Throttle { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            PropertyCount = document.RootElement.EnumerateObject().Count();
            Prompt = document.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString();
            if (Throttle) return new(HttpStatusCode.TooManyRequests);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"candidates":[{"content":{"parts":[{"text":"  exact\nanswer  "}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":17,"totalTokenCount":25},"modelVersion":"test"}""")
            };
        }
    }
}