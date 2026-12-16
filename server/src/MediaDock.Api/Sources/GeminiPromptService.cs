using System.Net;
using System.Text;
using System.Text.Json;
using MediaDock.Api.Middleware;
using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Persistence;

namespace MediaDock.Api.Sources;

/// <summary>A prompt to send unchanged to Gemini.</summary>
public sealed record GeminiPromptRequest(string Prompt);

/// <summary>The generated text and complete provider response.</summary>
public sealed record GeminiPromptResponse(string Text, JsonElement ProviderResponse);

public sealed class GeminiPromptService(
    HttpClient httpClient, GeminiRuntimeConfigurationReader settingsReader, MediaDockDbContext db,
    IConfiguration configuration, TimeProvider clock)
{
    public async Task<GeminiPromptResponse> SendAsync(GeminiPromptRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Prompt) || Encoding.UTF8.GetByteCount(request.Prompt) > 65536)
            throw new ApiConflictException("Prompt must contain text and be at most 65536 UTF-8 bytes.");

        var model = configuration["RecoveryPilot:GeminiModel"];
        if (string.IsNullOrEmpty(model) || model.Length > 80 ||
            !model.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '.'))
            throw new ApiConflictException("Gemini model is not configured.");
        var settings = await settingsReader.LoadAsync(token);
        if (settings.Status != "available")
            throw new ApiConflictException($"Gemini settings unavailable: {settings.Status}.");

        var body = JsonSerializer.Serialize(new { contents = new[] { new { role = "user", parts = new[] { new { text = request.Prompt } } } } });
        var limiter = new PostgresGeminiQuotaLimiter(db);
        var limits = new GeminiQuotaLimits(settings.RequestsPerMinute!.Value, settings.InputTokensPerMinute!.Value,
            settings.RequestsPerDay!.Value, 20);
        var reservation = await limiter.TryReserveAsync(limits, clock.GetUtcNow(), checked(Encoding.UTF8.GetByteCount(body) + 1024), token);
        if (!reservation.Decision.Allowed)
            throw new ApiConflictException($"Gemini quota: {reservation.Decision.Reason}. Next attempt: {reservation.Decision.NextAttemptAt:O}.");

        using var message = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent");
        message.Headers.Add("x-goog-api-key", settings.ApiKey);
        message.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var now = clock.GetUtcNow();
            var retry = response.Headers.RetryAfter?.Date ?? now.Add(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            if (retry <= now) retry = now.AddMinutes(1);
            await limiter.RecordProviderThrottleAsync(reservation.ReservationId!.Value, retry, token);
        }
        if (!response.IsSuccessStatusCode)
            throw new ApiConflictException($"Gemini returned HTTP {(int)response.StatusCode}.");

        const int maximumBytes = 1024 * 1024;
        if (response.Content.Headers.ContentLength > maximumBytes) throw new ApiConflictException("Gemini response is too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(chunk, token)) > 0)
        {
            if (buffer.Length + count > maximumBytes) throw new ApiConflictException("Gemini response is too large.");
            buffer.Write(chunk, 0, count);
        }
        using var document = JsonDocument.Parse(buffer.ToArray());
        var root = document.RootElement;
        if (root.TryGetProperty("usageMetadata", out var usage) && usage.ValueKind == JsonValueKind.Object &&
            usage.TryGetProperty("promptTokenCount", out var tokens) && tokens.TryGetInt32(out var actual) && actual > 0)
            await limiter.ReconcileInputTokensAsync(reservation.ReservationId!.Value, actual, token);

        var texts = new List<string>();
        if (root.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array)
            foreach (var candidate in candidates.EnumerateArray())
                if (candidate.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                    foreach (var part in parts.EnumerateArray())
                        if (part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String &&
                            (!part.TryGetProperty("thought", out var thought) || thought.ValueKind != JsonValueKind.True))
                            texts.Add(text.GetString()!);
        return new(string.Concat(texts), root.Clone());
    }
}