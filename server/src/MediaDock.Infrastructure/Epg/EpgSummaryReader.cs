using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Epg;

public sealed record EpgSummaryRow(long ChannelId, long TitleId, string Title, string Type, int AiringCount, bool HasUnconfirmed);
public sealed record EpgTitleSummaryRow(long ChannelId, long TitleId, string Title, string Type, int AiringCount,
    bool HasUnconfirmed, DateTimeOffset NextStartsAt);
public sealed record EpgAiringDetail(long Id, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, int? SeasonNumber,
    int? EpisodeNumber, string? Description, string Status, long ChannelId);

public sealed class EpgSummaryReader(MediaDockDbContext db)
{
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");

    public async Task<IReadOnlyList<EpgSummaryRow>> ReadAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await Query(from, to, null, null, null).ToArrayAsync(cancellationToken);

    public async Task<(IReadOnlyList<EpgSummaryRow> Items, int TotalCount)> ReadPageAsync(DateOnly from, DateOnly to,
        long? channelId, string? type, string? search, int page, int pageSize, CancellationToken cancellationToken = default,
        long? userId = null, bool ignoredOnly = false)
    {
        var query = Query(from, to, channelId, type, search, userId, ignoredOnly);
        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(cancellationToken);
        return (items, total);
    }

    public async Task<(IReadOnlyList<EpgTitleSummaryRow> Items, int TotalCount)> ReadTitlePageAsync(DateOnly from, DateOnly to,
        long? channelId, string? type, string? search, int page, int pageSize, DateTimeOffset now, CancellationToken cancellationToken = default,
        long? userId = null, bool ignoredOnly = false)
    {
        var (start, end) = Period(from, to);
        var titles = FilterTitles(type, search, userId, ignoredOnly);
        var groupedTitles = from airing in db.EpgAirings.AsNoTracking()
                    join title in titles on airing.TitleId equals title.Id
                    where airing.StartsAt >= start && airing.StartsAt < end && airing.Status != "replaced" &&
                        (!channelId.HasValue || airing.ChannelId == channelId.Value)
                    group airing by new { title.Id, title.Title, title.AutomaticType, title.ManualType } into grouped
                    select new
                    {
                        grouped.Key.Id, grouped.Key.Title, grouped.Key.AutomaticType, grouped.Key.ManualType,
                        AiringCount = grouped.Count(airing => airing.Status == "active"),
                        HasUnconfirmed = grouped.Any(airing => airing.Status == "unconfirmed"),
                        NextStartsAt = grouped.Where(airing => airing.StartsAt >= now).Min(airing => (DateTimeOffset?)airing.StartsAt)
                            ?? grouped.Min(airing => airing.StartsAt)
                    };
        var query = from title in groupedTitles
                    orderby title.NextStartsAt < now, title.NextStartsAt, title.Title, title.Id
                    select new EpgTitleSummaryRow(
                        db.EpgAirings.Where(airing => airing.TitleId == title.Id && airing.StartsAt == title.NextStartsAt &&
                            airing.Status != "replaced" && (!channelId.HasValue || airing.ChannelId == channelId.Value))
                            .OrderBy(airing => airing.Id).Select(airing => airing.ChannelId).First(),
                        title.Id, title.Title, title.ManualType ?? title.AutomaticType,
                        title.AiringCount, title.HasUnconfirmed, title.NextStartsAt);
        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(cancellationToken);
        return (items, total);
    }

    private IQueryable<EpgSummaryRow> Query(DateOnly from, DateOnly to, long? channelId, string? type, string? search,
        long? userId = null, bool ignoredOnly = false)
    {
        var (start, end) = Period(from, to);
        var titles = FilterTitles(type, search, userId, ignoredOnly);
        return from airing in db.EpgAirings.AsNoTracking()
                      join title in titles on airing.TitleId equals title.Id
                      where airing.StartsAt >= start && airing.StartsAt < end && airing.Status != "replaced" &&
                          (!channelId.HasValue || airing.ChannelId == channelId.Value)
                      group airing by new { airing.ChannelId, title.Id, title.Title, title.AutomaticType, title.ManualType } into grouped
                      orderby grouped.Key.ChannelId, grouped.Key.Title, grouped.Key.Id
                      select new EpgSummaryRow(grouped.Key.ChannelId, grouped.Key.Id, grouped.Key.Title,
                          grouped.Key.ManualType ?? grouped.Key.AutomaticType,
                          grouped.Count(airing => airing.Status == "active"),
                          grouped.Any(airing => airing.Status == "unconfirmed"));
    }

    private IQueryable<Persistence.Entities.EpgTitle> FilterTitles(string? type, string? search, long? userId, bool ignoredOnly)
    {
        var titles = db.EpgTitles.AsNoTracking();
        if (userId.HasValue)
            titles = titles.Where(title => db.UserIgnoredEpgTitles.Any(ignored => ignored.UserId == userId.Value && ignored.TitleId == title.Id) == ignoredOnly);
        else if (ignoredOnly)
            titles = titles.Where(_ => false);
        if (type is not null) titles = titles.Where(title => (title.ManualType ?? title.AutomaticType) == type);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var escaped = search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            titles = titles.Where(title => EF.Functions.ILike(title.Title, $"%{escaped}%", "\\"));
        }

        return titles;
    }

    public async Task<IReadOnlyList<EpgAiringDetail>> ReadAiringsAsync(long titleId, long? channelId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = Period(from, to);
        return await (from airing in db.EpgAirings.AsNoTracking()
                      join episode in db.EpgEpisodes.AsNoTracking() on airing.EpisodeId equals episode.Id into episodes
                      from episode in episodes.DefaultIfEmpty()
                      where (!channelId.HasValue || airing.ChannelId == channelId.Value) && airing.TitleId == titleId && airing.StartsAt >= start &&
                          airing.StartsAt < end && airing.Status != "replaced"
                      orderby airing.StartsAt, airing.Id
                      select new EpgAiringDetail(airing.Id, airing.StartsAt, airing.EndsAt,
                          episode == null ? null : episode.SeasonNumber, episode == null ? null : episode.EpisodeNumber,
                          airing.Description, airing.Status, airing.ChannelId)).ToArrayAsync(cancellationToken);
    }

    private static (DateTimeOffset Start, DateTimeOffset End) Period(DateOnly from, DateOnly to)
    {
        if (to < from || to == DateOnly.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(to));
        }

        return (LocalMidnight(from), LocalMidnight(to.AddDays(1)));
    }

    private static DateTimeOffset LocalMidnight(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, Sofia), TimeSpan.Zero);
    }
}