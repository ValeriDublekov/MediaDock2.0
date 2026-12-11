using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Epg;

public sealed record EpgSummaryRow(long ChannelId, long TitleId, string Title, string Type, int AiringCount, bool HasUnconfirmed);
public sealed record EpgAiringDetail(long Id, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, int? SeasonNumber,
    int? EpisodeNumber, string? Description, string Status);

public sealed class EpgSummaryReader(MediaDockDbContext db)
{
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");

    public async Task<IReadOnlyList<EpgSummaryRow>> ReadAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await Query(from, to, null, null, null).ToArrayAsync(cancellationToken);

    public async Task<(IReadOnlyList<EpgSummaryRow> Items, int TotalCount)> ReadPageAsync(DateOnly from, DateOnly to,
        long? channelId, string? type, string? search, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var query = Query(from, to, channelId, type, search);
        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(cancellationToken);
        return (items, total);
    }

    private IQueryable<EpgSummaryRow> Query(DateOnly from, DateOnly to, long? channelId, string? type, string? search)
    {
        if (to < from || to == DateOnly.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(to));
        }

        var start = LocalMidnight(from);
        var end = LocalMidnight(to.AddDays(1));
        var titles = db.EpgTitles.AsNoTracking();
        if (type is not null) titles = titles.Where(title => (title.ManualType ?? title.AutomaticType) == type);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var escaped = search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            titles = titles.Where(title => EF.Functions.ILike(title.Title, $"%{escaped}%", "\\"));
        }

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

    public async Task<IReadOnlyList<EpgAiringDetail>> ReadAiringsAsync(long titleId, long channelId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default)
    {
        if (to < from || to == DateOnly.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(to));
        }

        var start = LocalMidnight(from);
        var end = LocalMidnight(to.AddDays(1));
        return await (from airing in db.EpgAirings.AsNoTracking()
                      join episode in db.EpgEpisodes.AsNoTracking() on airing.EpisodeId equals episode.Id into episodes
                      from episode in episodes.DefaultIfEmpty()
                      where airing.ChannelId == channelId && airing.TitleId == titleId && airing.StartsAt >= start &&
                          airing.StartsAt < end && airing.Status != "replaced"
                      orderby airing.StartsAt, airing.Id
                      select new EpgAiringDetail(airing.Id, airing.StartsAt, airing.EndsAt,
                          episode == null ? null : episode.SeasonNumber, episode == null ? null : episode.EpisodeNumber,
                          airing.Description, airing.Status)).ToArrayAsync(cancellationToken);
    }

    private static DateTimeOffset LocalMidnight(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, Sofia), TimeSpan.Zero);
    }
}