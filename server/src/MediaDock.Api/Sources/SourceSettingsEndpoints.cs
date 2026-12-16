using MediaDock.Api.Middleware;
using MediaDock.Api.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MediaDock.Api.Sources;

internal static class SourceSettingsEndpoints
{
    private const string LanTrustedWriteDescription =
        "System configuration write. Requires an active administrator when access control is enforced; disabled open mode is unprotected.";

    public static WebApplication MapSourceSettingsEndpoints(this WebApplication app)
    {
        app.MapGet("/api/sources", async Task<Ok<IReadOnlyList<SourceProfileResponse>>> (
            ISourceSettingsApiService service,
            CancellationToken cancellationToken) =>
        {
            var profiles = await service.GetSourceProfilesAsync(cancellationToken);
            return TypedResults.Ok(profiles);
        })
            .WithName("GetSourceProfiles")
            .WithSummary("List the fixed RSS profiles and their URLs.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<IReadOnlyList<SourceProfileResponse>>(StatusCodes.Status200OK);

        app.MapPost("/api/sources/{profileId}/urls", async Task<Created<SourceUrlResponse>> (
            string profileId,
            SourceUrlRequest request,
            ISourceSettingsApiService service,
            CancellationToken cancellationToken) =>
        {
            var source = await service.AddSourceUrlAsync(profileId, request, cancellationToken);
            return TypedResults.Created("/api/sources", source);
        })
            .WithName("AddSourceUrl")
            .WithSummary("Add an RSS URL to a fixed profile.")
            .WithDescription(LanTrustedWriteDescription)
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<SourceUrlResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapPut("/api/sources/{profileId}/urls/{id:long}", async Task<Ok<SourceUrlResponse>> (
            string profileId,
            long id,
            SourceUrlRequest request,
            ISourceSettingsApiService service,
            CancellationToken cancellationToken) =>
        {
            var source = await service.ReplaceSourceUrlAsync(profileId, id, request, cancellationToken);
            return TypedResults.Ok(source);
        })
            .WithName("ReplaceSourceUrl")
            .WithSummary("Replace an RSS URL within its fixed profile.")
            .WithDescription(LanTrustedWriteDescription)
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<SourceUrlResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapDelete("/api/sources/{profileId}/urls/{id:long}", async Task<NoContent> (
            string profileId,
            long id,
            ISourceSettingsApiService service,
            CancellationToken cancellationToken) =>
        {
            await service.RemoveSourceUrlAsync(profileId, id, cancellationToken);
            return TypedResults.NoContent();
        })
            .WithName("RemoveSourceUrl")
            .WithSummary("Remove an RSS URL from its fixed profile.")
            .WithDescription(LanTrustedWriteDescription)
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/settings", async Task<Ok<SettingsResponse>> (
            ISourceSettingsApiService service,
            CancellationToken cancellationToken) =>
        {
            var settings = await service.GetSettingsAsync(cancellationToken);
            return TypedResults.Ok(settings);
        })
            .WithName("GetSettings")
            .WithSummary("Get application matching settings.")
            .WithDescription("Returns saved settings or their defaults when no settings row exists.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<SettingsResponse>(StatusCodes.Status200OK);

        app.MapPut("/api/settings", async Task<Ok<SettingsResponse>> (
            UpdateSettingsRequest request,
            ISourceSettingsApiService service,
            CancellationToken cancellationToken) =>
        {
            var settings = await service.UpdateSettingsAsync(request, cancellationToken);
            return TypedResults.Ok(settings);
        })
            .WithName("UpdateSettings")
            .WithSummary("Replace application matching settings.")
            .WithDescription(LanTrustedWriteDescription)
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<SettingsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        app.MapGet("/api/settings/providers/gemini", async Task<Ok<GeminiSettingsResponse>> (
            ISourceSettingsApiService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.GetGeminiSettingsAsync(cancellationToken)))
            .WithName("GetGeminiSettings")
            .WithSummary("Get Gemini settings without exposing the API key.")
            .RequireAuthorization(AccessPolicies.Administrator);

        app.MapPut("/api/settings/providers/gemini", async Task<Ok<GeminiSettingsResponse>> (
            UpdateGeminiSettingsRequest request, ISourceSettingsApiService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.UpdateGeminiSettingsAsync(request, cancellationToken)))
            .WithName("UpdateGeminiSettings")
            .WithSummary("Update Gemini quotas and the write-only API key.")
            .WithDescription(LanTrustedWriteDescription)
            .RequireAuthorization(AccessPolicies.Administrator)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        app.MapGet("/api/settings/providers/gemini/usage", async Task<Ok<IReadOnlyList<GeminiDailyUsageResponse>>> (
            ISourceSettingsApiService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.GetGeminiDailyUsageAsync(cancellationToken)))
            .WithName("GetGeminiDailyUsage")
            .WithSummary("Get the last 30 Pacific days of locally reserved Gemini requests.")
            .RequireAuthorization(AccessPolicies.Administrator);

        app.MapPost("/api/settings/providers/gemini/prompt", async Task<Ok<GeminiPromptResponse>> (
            GeminiPromptRequest request, GeminiPromptService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.SendAsync(request, cancellationToken)))
            .WithName("SendGeminiPrompt")
            .WithSummary("Send an administrator's prompt to Gemini without additional instructions.")
            .RequireAuthorization(AccessPolicies.Administrator);

        app.MapGet("/api/settings/providers/omdb", async Task<Ok<ProviderSettingsResponse>> (
            ISourceSettingsApiService service,
            CancellationToken cancellationToken) =>
        {
            var settings = await service.GetProviderSettingsAsync(cancellationToken);
            return TypedResults.Ok(settings);
        })
            .WithName("GetOmdbSettings")
            .WithSummary("Get OMDb settings without exposing the API key.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<ProviderSettingsResponse>(StatusCodes.Status200OK);

        app.MapGet("/api/settings/providers/omdb/usage", async Task<Ok<IReadOnlyList<OmdbDailyUsageResponse>>> (
            ISourceSettingsApiService service,
            CancellationToken cancellationToken) =>
        {
            var usage = await service.GetOmdbDailyUsageAsync(cancellationToken);
            return TypedResults.Ok(usage);
        })
            .WithName("GetOmdbDailyUsage")
            .WithSummary("Get the last 30 UTC days of OMDb request usage and safe error codes.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<IReadOnlyList<OmdbDailyUsageResponse>>(StatusCodes.Status200OK);

        app.MapPost("/api/settings/providers/omdb/test", async Task<Ok<OmdbDiagnosticResponse>> (
            ISourceSettingsApiService service,
            CancellationToken cancellationToken) =>
        {
            var result = await service.TestOmdbApiAsync(cancellationToken);
            return TypedResults.Ok(result);
        })
            .WithName("TestOmdbProvider")
            .WithSummary("Send one OMDb diagnostic request for a fixed IMDb ID.")
            .WithDescription("LAN-trusted diagnostic endpoint. Sends one request while bypassing MediaDock's local budget gates; a valid OMDb response resets the current UTC day's shared usage counters and block flags.")
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<OmdbDiagnosticResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapPut("/api/settings/providers/omdb", async Task<Ok<ProviderSettingsResponse>> (
            UpdateProviderSettingsRequest request,
            ISourceSettingsApiService service,
            CancellationToken cancellationToken) =>
        {
            var settings = await service.UpdateProviderSettingsAsync(request, cancellationToken);
            return TypedResults.Ok(settings);
        })
            .WithName("UpdateOmdbSettings")
            .WithSummary("Update OMDb settings and the write-only API key.")
            .WithDescription(LanTrustedWriteDescription)
            .RequireAuthorization(AccessPolicies.Administrator)
            .Produces<ProviderSettingsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        return app;
    }
}