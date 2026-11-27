using System.Security.Cryptography;
using System.Text.Json.Serialization;
using MediaDock.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Api.Sources;

public sealed class GeminiRuntimeConfiguration
{
    internal GeminiRuntimeConfiguration(string status, string? apiKey = null, int? requestsPerMinute = null,
        int? inputTokensPerMinute = null, int? requestsPerDay = null)
    {
        Status = status;
        ApiKey = apiKey;
        RequestsPerMinute = requestsPerMinute;
        InputTokensPerMinute = inputTokensPerMinute;
        RequestsPerDay = requestsPerDay;
    }

    public string Status { get; }
    [JsonIgnore]
    public string? ApiKey { get; }
    public int? RequestsPerMinute { get; }
    public int? InputTokensPerMinute { get; }
    public int? RequestsPerDay { get; }
}

public sealed class GeminiRuntimeConfigurationReader(MediaDockDbContext dbContext, IDataProtectionProvider protectionProvider)
{
    internal const string ProtectionPurpose = "MediaDock.Gemini.ApiKey.v1";

    public async Task<GeminiRuntimeConfiguration> LoadAsync(CancellationToken cancellationToken = default)
    {
        var settings = await dbContext.Settings.AsNoTracking().SingleOrDefaultAsync(value => value.Id == 1, cancellationToken);
        if (string.IsNullOrEmpty(settings?.GeminiApiKeyProtected))
        {
            return new("key_not_configured");
        }

        if (settings.GeminiRequestsPerMinute is not > 0 || settings.GeminiInputTokensPerMinute is not > 0 ||
            settings.GeminiRequestsPerDay is not > 0)
        {
            return new("quota_not_configured");
        }

        try
        {
            var apiKey = protectionProvider.CreateProtector(ProtectionPurpose).Unprotect(settings.GeminiApiKeyProtected);
            if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length > 512 || apiKey.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
            {
                return new("key_unavailable");
            }

            return new("available", apiKey, settings.GeminiRequestsPerMinute,
                settings.GeminiInputTokensPerMinute, settings.GeminiRequestsPerDay);
        }
        catch (CryptographicException)
        {
            return new("key_unavailable");
        }
    }
}