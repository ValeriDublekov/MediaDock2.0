using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using MediaDock.Api.Middleware;
using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Persistence;

namespace MediaDock.Api.Sources;

/// <summary>A prompt to send unchanged to Gemini.</summary>
public sealed record GeminiPromptRequest(string Prompt);

/// <summary>The generated text and complete provider response.</summary>
public sealed record GeminiPromptResponse(string Text, JsonElement ProviderResponse);

/// <summary>Safe diagnostic information returned when Gemini rejects a request.</summary>
public sealed record GeminiPromptDiagnostic(string Model, int? StatusCode, Dictionary<string, string> Headers, string? Body, string? BodyError, string? TransportError = null);

public sealed class GeminiPromptProviderException(GeminiPromptDiagnostic diagnostic) : Exception(
    diagnostic.StatusCode is { } status ? $"Gemini returned HTTP {status}." : "Gemini request failed before an HTTP response.")
{
    public GeminiPromptDiagnostic Diagnostic { get; } = diagnostic;
}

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
        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
        }
        catch (HttpRequestException exception)
        {
            var detail = $"{exception.HttpRequestError}: {exception.Message}";
            if (exception.InnerException is { } inner) detail += $" ({inner.GetType().Name}: {inner.Message})";
            throw new GeminiPromptProviderException(new(model, null, [], null, null, Redact(detail, settings.ApiKey!)));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new GeminiPromptProviderException(new(model, null, [], null, null, "The Gemini request timed out."));
        }
        using var responseScope = response;
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var now = clock.GetUtcNow();
            var retry = response.Headers.RetryAfter?.Date ?? now.Add(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            if (retry <= now) retry = now.AddMinutes(1);
            await limiter.RecordProviderThrottleAsync(reservation.ReservationId!.Value, retry, token);
        }
        if (!response.IsSuccessStatusCode)
        {
            var headers = new Dictionary<string, string>();
            foreach (var name in new[] { "Retry-After", "Date", "X-Request-Id", "X-Goog-Request-Id" })
                if (response.Headers.TryGetValues(name, out var values))
                    headers[name] = Redact(string.Join(", ", values), settings.ApiKey!);
            if (response.Content.Headers.ContentType is { } contentType)
                headers["Content-Type"] = Redact(contentType.ToString(), settings.ApiKey!);
            string? errorBody = null;
            string? bodyError = null;
            try
            {
                var bytes = await ReadBodyAsync(response, token);
                var text = Encoding.UTF8.GetString(bytes);
                try
                {
                    using var errorDocument = JsonDocument.Parse(text);
                    using var safeBuffer = new MemoryStream();
                    using (var writer = new Utf8JsonWriter(safeBuffer))
                        WriteRedactedJson(writer, errorDocument.RootElement, settings.ApiKey!);
                    errorBody = Encoding.UTF8.GetString(safeBuffer.ToArray());
                }
                catch (JsonException)
                {
                    errorBody = Redact(text, settings.ApiKey!);
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException ||
                exception is OperationCanceledException && !token.IsCancellationRequested)
            {
                bodyError = exception is InvalidDataException ? "Provider response exceeds 1 MiB." : "Provider response body could not be read.";
            }
            throw new GeminiPromptProviderException(new(model, (int)response.StatusCode, headers, errorBody, bodyError));
        }

        byte[] responseBody;
        try { responseBody = await ReadBodyAsync(response, token); }
        catch (InvalidDataException) { throw new ApiConflictException("Gemini response is too large."); }
        using var document = JsonDocument.Parse(responseBody);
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

    private static async Task<byte[]> ReadBodyAsync(HttpResponseMessage response, CancellationToken token)
    {
        const int maximumBytes = 1024 * 1024;
        if (response.Content.Headers.ContentLength > maximumBytes) throw new InvalidDataException();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(chunk, token)) > 0)
        {
            if (buffer.Length + count > maximumBytes) throw new InvalidDataException();
            buffer.Write(chunk, 0, count);
        }
        return buffer.ToArray();
    }

    private static string Redact(string value, string key) => value
        .Replace(key, "[redacted]", StringComparison.Ordinal)
        .Replace(Uri.EscapeDataString(key), "[redacted]", StringComparison.OrdinalIgnoreCase)
        .Replace(JsonSerializer.Serialize(key)[1..^1], "[redacted]", StringComparison.OrdinalIgnoreCase)
        .Replace(JsonSerializer.Serialize(key, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })[1..^1], "[redacted]", StringComparison.OrdinalIgnoreCase);

    private static void WriteRedactedJson(Utf8JsonWriter writer, JsonElement element, string key)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(Redact(property.Name, key));
                    WriteRedactedJson(writer, property.Value, key);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray()) WriteRedactedJson(writer, item, key);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(Redact(element.GetString()!, key));
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}