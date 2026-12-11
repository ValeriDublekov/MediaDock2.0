namespace MediaDock.Application.Epg;

public sealed record EpgCoverageInterval(DateTimeOffset StartsAt, DateTimeOffset EndsAt);

public sealed record EpgDayCoverage(
    string ChannelId,
    DateOnly Date,
    IReadOnlyList<EpgCoverageInterval> Intervals,
    long CoveredSeconds,
    long DaySeconds,
    int SlotCount);

public static class EpgCoverageCalculator
{
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");

    public static IReadOnlyList<EpgDayCoverage> Calculate(IEnumerable<EpgSlot> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var days = new Dictionary<(string Channel, DateOnly Date), List<EpgCoverageInterval>>();
        var counts = new Dictionary<(string Channel, DateOnly Date), int>();
        foreach (var slot in slots)
        {
            var startDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(slot.StartsAt, Sofia).DateTime);
            var startKey = (slot.ChannelId, startDay);
            counts[startKey] = counts.GetValueOrDefault(startKey) + 1;
            days.TryAdd(startKey, []);
            if (slot.EndsAt is not { } end || end <= slot.StartsAt)
            {
                continue;
            }

            var cursor = slot.StartsAt;
            while (cursor < end)
            {
                var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(cursor, Sofia).DateTime);
                var boundary = LocalMidnightUtc(day.AddDays(1));
                var intervalEnd = end < boundary ? end : boundary;
                var key = (slot.ChannelId, day);
                if (!days.TryGetValue(key, out var intervals))
                {
                    intervals = [];
                    days.Add(key, intervals);
                }

                intervals.Add(new EpgCoverageInterval(cursor, intervalEnd));
                cursor = intervalEnd;
            }
        }

        return days.Select(entry =>
        {
            var merged = new List<EpgCoverageInterval>();
            foreach (var interval in entry.Value.OrderBy(item => item.StartsAt).ThenBy(item => item.EndsAt))
            {
                if (merged.Count == 0 || interval.StartsAt > merged[^1].EndsAt)
                {
                    merged.Add(interval);
                }
                else if (interval.EndsAt > merged[^1].EndsAt)
                {
                    merged[^1] = merged[^1] with { EndsAt = interval.EndsAt };
                }
            }

            var date = entry.Key.Date;
            return new EpgDayCoverage(entry.Key.Channel, date, merged,
                merged.Sum(interval => (long)(interval.EndsAt - interval.StartsAt).TotalSeconds),
                (long)(LocalMidnightUtc(date.AddDays(1)) - LocalMidnightUtc(date)).TotalSeconds,
                counts.GetValueOrDefault(entry.Key));
        }).OrderBy(entry => entry.ChannelId, StringComparer.Ordinal).ThenBy(entry => entry.Date).ToArray();
    }

    private static DateTimeOffset LocalMidnightUtc(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, Sofia), TimeSpan.Zero);
    }
}