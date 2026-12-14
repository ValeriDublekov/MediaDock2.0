using MediaDock.Api.Authentication;
using MediaDock.Api.Common;
using MediaDock.Api.Middleware;
using MediaDock.Infrastructure.Epg;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using MediaDock.Application.Epg;
using System.Text.Json;
using System.Security.Claims;

namespace MediaDock.Api.Epg;

public sealed record EpgChannelResponse(long Id, string Name, int SortOrder, bool IsActive);
public sealed record EpgClassificationRequest(long ChannelId, string? Type);
public sealed record EpgClassificationResponse(bool RecognitionConflict);
public sealed record EpgReclassifyTitlesResponse(int UpdatedCount);
/// <summary>EPG title IDs to add to the current user's ignore list.</summary>
public sealed record IgnoreEpgTitlesRequest(long[]? TitleIds);
/// <summary>An EPG title ignored by the current user.</summary>
public sealed record IgnoredEpgTitleResponse(long TitleId, string Title, string Type);
public sealed record EpgStatusResponse(bool HasData, string? LastAttemptStatus, DateTimeOffset? LastAttemptAt,
    DateTimeOffset? LastAppliedAt, DateTimeOffset? LastSuccessfulAt, string? CurrentStatus);
public sealed record EpgCoverageResponse(long ChannelId, DateOnly Date, string Status, bool FromPreviousRefresh,
    int AvailableSlotCount, int LatestAttemptSlotCount, int RejectedCount,
    IReadOnlyList<EpgCoverageInterval> AvailableIntervals, IReadOnlyList<EpgCoverageInterval> LatestAttemptIntervals);

internal static class EpgEndpoints
{
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");

    public static WebApplication MapEpgEndpoints(this WebApplication app)
    {
        app.MapGet("/api/epg/status", async (MediaDockDbContext db, CancellationToken token) =>
        {
            var latest = await db.BackgroundJobs.AsNoTracking().Where(job => job.JobType == "epg_refresh" && job.FinishedAt != null)
                .OrderByDescending(job => job.FinishedAt).ThenByDescending(job => job.Id)
                .Select(job => new { job.Status, job.ErrorCode, job.FinishedAt }).FirstOrDefaultAsync(token);
            var applied = await db.BackgroundJobs.AsNoTracking().Where(job => job.JobType == "epg_refresh" &&
                    (job.Status == "succeeded" || job.Status == "partial"))
                .MaxAsync(job => job.FinishedAt, token);
            var successful = await db.BackgroundJobs.AsNoTracking().Where(job => job.JobType == "epg_refresh" && job.Status == "succeeded")
                .MaxAsync(job => job.FinishedAt, token);
            var current = await db.BackgroundJobs.AsNoTracking().Where(job => job.JobType == "epg_refresh" &&
                    (job.Status == "queued" || job.Status == "running"))
                .Select(job => job.Status).FirstOrDefaultAsync(token);
            return new EpgStatusResponse(applied.HasValue || await db.EpgAirings.AnyAsync(token),
                latest?.ErrorCode == "interrupted" ? "interrupted" : latest?.Status, latest?.FinishedAt, applied, successful, current);
        }).WithName("GetEpgStatus").WithSummary("Get EPG data availability and the latest attempt status.");

        app.MapGet("/api/epg/channels", async (MediaDockDbContext db, CancellationToken token) =>
            await db.EpgChannels.AsNoTracking().Where(channel => channel.Source == "harrygg")
                .OrderBy(channel => channel.SortOrder).ThenBy(channel => channel.Id)
                .Select(channel => new EpgChannelResponse(channel.Id, channel.Name, channel.SortOrder, channel.IsActive))
                .ToArrayAsync(token))
            .WithName("GetEpgChannels").WithSummary("List EPG channels.");

        app.MapGet("/api/epg/summary", async (MediaDockDbContext db, EpgSummaryReader reader, TimeProvider clock,
            ClaimsPrincipal principal, CurrentUserContext currentUserContext,
            DateOnly? from, DateOnly? to, long? channelId, string? type, string? search, int? page, int? pageSize, bool? groupByTitle, bool? ignoredOnly, CancellationToken token) =>
        {
            var (first, last) = await PeriodAsync(db, clock, from, to, token);
            var user = await currentUserContext.ResolveAsync(principal, token);
            if (channelId is <= 0 || type is not (null or "movie" or "series" or "show") ||
                page is < 1 or > 1000000 || pageSize is < 1 or > 100 || search?.Length > 200)
            {
                throw Invalid("filters", "Invalid EPG filters or pagination.");
            }
            var currentPage = page ?? 1;
            var size = pageSize ?? 25;
            if (groupByTitle == true)
            {
                var (titles, count) = await reader.ReadTitlePageAsync(first, last, channelId, type, search, currentPage, size, clock.GetUtcNow(), token, user?.Id, ignoredOnly == true);
                return (object)new PageResponse<EpgTitleSummaryRow>(titles, currentPage, size, count, (int)Math.Ceiling((double)count / size));
            }
            var (items, total) = await reader.ReadPageAsync(first, last, channelId, type, search, currentPage, size, token, user?.Id, ignoredOnly == true);
            return (object)new PageResponse<EpgSummaryRow>(items, currentPage, size, total, (int)Math.Ceiling((double)total / size));
        }).WithName("GetEpgSummary").WithSummary("Group EPG airings by title and optionally channel.");

        app.MapGet("/api/epg/titles/{id:long}/airings", async (long id, long? channelId, DateOnly? from, DateOnly? to,
            MediaDockDbContext db, EpgSummaryReader reader, TimeProvider clock, CancellationToken token) =>
        {
            if (id <= 0 || channelId is <= 0) throw Invalid("channelId", "A valid title and optional channel are required.");
            var (first, last) = await PeriodAsync(db, clock, from, to, token);
            return await reader.ReadAiringsAsync(id, channelId, first, last, token);
        }).WithName("GetEpgAirings").WithSummary("List EPG airings for a title and optional channel.");

        app.MapGet("/api/epg/coverage", async (MediaDockDbContext db, TimeProvider clock, IConfiguration configuration,
            DateOnly? from, DateOnly? to, CancellationToken token) =>
        {
            var (first, last) = await PeriodAsync(db, clock, from, to, token);
            if (last.DayNumber - first.DayNumber > 366) throw Invalid("period", "Coverage is limited to 367 days.");
            var channels = await db.EpgChannels.AsNoTracking().Where(channel => channel.Source == "harrygg")
                .OrderBy(channel => channel.SortOrder).ThenBy(channel => channel.Id).Select(channel => channel.Id).ToArrayAsync(token);
            var rows = await db.EpgChannelDayCoverage.AsNoTracking().Where(day => day.Date >= first && day.Date <= last).ToArrayAsync(token);
            var lookup = rows.ToDictionary(day => (day.ChannelId, day.Date));
            var latest = await db.BackgroundJobs.AsNoTracking().Where(job => job.JobType == "epg_refresh" && job.FinishedAt != null)
                .OrderByDescending(job => job.FinishedAt).ThenByDescending(job => job.Id).FirstOrDefaultAsync(token);
            var now = clock.GetUtcNow();
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Sofia).DateTime);
            var slot = BackgroundJobs.EpgJobQueue.GetDailySlot(today, BackgroundJobs.EpgJobQueue.GetDailyTime(configuration));
            var result = new List<EpgCoverageResponse>();
            foreach (var channelId in channels)
            {
                for (var date = first; date <= last; date = date.AddDays(1))
                {
                    lookup.TryGetValue((channelId, date), out var day);
                    var available = JsonSerializer.Deserialize<EpgCoverageInterval[]>(day?.AvailableIntervals ?? "[]") ?? [];
                    var attempted = JsonSerializer.Deserialize<EpgCoverageInterval[]>(day?.LatestAttemptIntervals ?? "[]") ?? [];
                    var dayStart = TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), Sofia);
                    var dayEnd = TimeZoneInfo.ConvertTimeToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue), Sofia);
                    var covered = available.Sum(interval => (interval.EndsAt - interval.StartsAt).TotalSeconds);
                    var status = covered >= (dayEnd - dayStart).TotalSeconds ? "available" :
                        available.Length > 0 || day?.AvailableSlotCount > 0 ? "partial" : "none";
                    var stale = date >= today && status != "none" &&
                        (latest is null || day?.LatestAttemptJobId != latest.Id ||
                            (day.LatestAttemptSlotCount == 0 && attempted.Length == 0) ||
                            (now >= slot && latest.FinishedAt < slot));
                    result.Add(new EpgCoverageResponse(channelId, date, status, stale, day?.AvailableSlotCount ?? 0,
                        day?.LatestAttemptSlotCount ?? 0, day?.RejectedCount ?? 0, available, attempted));
                }
            }
            return result;
        }).WithName("GetEpgCoverage").WithSummary("Get available and latest-attempt coverage by channel and Sofia date.");

        app.MapGet("/api/epg/ignored-titles", async (int? page, int? pageSize, ClaimsPrincipal principal,
            CurrentUserContext currentUserContext, MediaDockDbContext db, CancellationToken token) =>
        {
            var user = await currentUserContext.ResolveAsync(principal, token)
                ?? throw new ApiForbiddenException("An active linked user is required.");
            if (page is < 1 or > 1000000 || pageSize is < 1 or > 100)
                throw Invalid("pagination", "Invalid pagination.");
            var currentPage = page ?? 1;
            var size = pageSize ?? 25;
            var query = from ignored in db.UserIgnoredEpgTitles.AsNoTracking()
                        join title in db.EpgTitles.AsNoTracking() on ignored.TitleId equals title.Id
                        where ignored.UserId == user.Id
                        orderby title.Title, title.Id
                        select new IgnoredEpgTitleResponse(title.Id, title.Title, title.ManualType ?? title.AutomaticType);
            var count = await query.CountAsync(token);
            var items = await query.Skip((currentPage - 1) * size).Take(size).ToArrayAsync(token);
            return new PageResponse<IgnoredEpgTitleResponse>(items, currentPage, size, count, (int)Math.Ceiling((double)count / size));
        }).WithName("GetIgnoredEpgTitles").WithSummary("List all EPG titles ignored by the current user.")
            .RequireAuthorization(AccessPolicies.OwnerScopedIgnoredMovies);

        app.MapPost("/api/epg/ignored-titles", async (IgnoreEpgTitlesRequest request, ClaimsPrincipal principal,
            CurrentUserContext currentUserContext, MediaDockDbContext db, CancellationToken token) =>
        {
            var user = await currentUserContext.ResolveAsync(principal, token)
                ?? throw new ApiForbiddenException("An active linked user is required.");
            var ids = request.TitleIds;
            if (ids is null || ids.Length is < 1 or > 100 || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
                throw Invalid("titleIds", "Provide 1 to 100 distinct EPG title IDs.");
            if (await db.EpgTitles.CountAsync(title => ids.Contains(title.Id), token) != ids.Length)
                throw new ApiNotFoundException("An EPG title was not found.");
            var now = DateTimeOffset.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO user_ignored_epg_titles (user_id, title_id, created_at)
                SELECT {user.Id}, id, {now} FROM epg_titles WHERE id = ANY({ids})
                ON CONFLICT (user_id, title_id) DO NOTHING
                """, token);
            return TypedResults.NoContent();
        }).WithName("IgnoreEpgTitles").WithSummary("Ignore EPG titles for the current user.")
            .RequireAuthorization(AccessPolicies.OwnerScopedIgnoredMovies);

        app.MapDelete("/api/epg/ignored-titles/{id:long}", async (long id, ClaimsPrincipal principal,
            CurrentUserContext currentUserContext, MediaDockDbContext db, CancellationToken token) =>
        {
            var user = await currentUserContext.ResolveAsync(principal, token)
                ?? throw new ApiForbiddenException("An active linked user is required.");
            if (id <= 0) throw Invalid("id", "A valid EPG title is required.");
            await db.UserIgnoredEpgTitles.Where(item => item.UserId == user.Id && item.TitleId == id).ExecuteDeleteAsync(token);
            return TypedResults.NoContent();
        }).WithName("RestoreIgnoredEpgTitle").WithSummary("Remove an EPG title from the current user's ignore list.")
            .RequireAuthorization(AccessPolicies.OwnerScopedIgnoredMovies);

        app.MapPatch("/api/epg/titles/{id:long}/classification", async (long id, EpgClassificationRequest request,
            MediaDockDbContext db, EpgFixtureImporter importer, CancellationToken token) =>
        {
            if (request.ChannelId <= 0 || request.Type is not (null or "movie" or "series" or "show"))
                throw Invalid("type", "Invalid channel or classification.");
            if (!await db.EpgTitles.AnyAsync(title => title.Id == id, token) ||
                !await db.EpgTitleObservations.AnyAsync(item => item.TitleId == id && item.ChannelId == request.ChannelId, token))
                throw new ApiNotFoundException("EPG title was not found on this channel.");
            return new EpgClassificationResponse(await importer.ClassifyAsync(id, request.ChannelId, request.Type, token));
        }).WithName("ClassifyEpgTitle").WithSummary("Override an EPG title classification.")
            .RequireAuthorization(AccessPolicies.Administrator);

        app.MapPost("/api/epg/reclassify-existing-titles", async (EpgFixtureImporter importer, CancellationToken token) =>
            new EpgReclassifyTitlesResponse(await importer.ReclassifyExistingTitlesAsync(token)))
            .WithName("ReclassifyExistingEpgTitles")
            .WithSummary("Re-evaluate retained EPG original titles and promote automatic movie types to series.")
            .RequireAuthorization(AccessPolicies.Administrator);
        return app;
    }

    private static async Task<(DateOnly From, DateOnly To)> PeriodAsync(MediaDockDbContext db, TimeProvider clock,
        DateOnly? from, DateOnly? to, CancellationToken token)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Sofia).DateTime);
        var first = from ?? today;
        var last = to;
        if (last is null)
        {
            var latest = await db.EpgAirings.AsNoTracking().Where(item => item.Status != "replaced")
                .MaxAsync(item => (DateTimeOffset?)item.StartsAt, token);
            var horizon = latest.HasValue ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(latest.Value, Sofia).DateTime) : today;
            last = horizon > today ? horizon : today;
            if (last < first) last = first;
        }
        if (last < first || last == DateOnly.MaxValue) throw Invalid("period", "Invalid EPG date range.");
        return (first, last.Value);
    }

    private static ApiValidationException Invalid(string field, string message) => new(new Dictionary<string, string[]> { [field] = [message] });
}