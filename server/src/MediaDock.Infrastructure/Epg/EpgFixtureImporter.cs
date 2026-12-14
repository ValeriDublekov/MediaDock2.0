using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaDock.Application.Epg;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Epg;

public sealed class EpgFixtureImporter(MediaDockDbContext db)
{
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");

    public Task<EpgSnapshot> ImportAsync(Stream input, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        ImportCoreAsync((channels, token) => new XmltvSnapshotParser().ParseAsync(input, channels, token), now, null, null, cancellationToken);

    public Task<EpgSnapshot> ImportAsync(EpgSnapshot snapshot, DateTimeOffset now, long? jobId = null,
        CancellationToken cancellationToken = default, IReadOnlySet<string>? expectedChannels = null) =>
        ImportCoreAsync((_, _) => Task.FromResult(snapshot), now, jobId, expectedChannels, cancellationToken);

    private async Task<EpgSnapshot> ImportCoreAsync(
        Func<IReadOnlySet<string>, CancellationToken, Task<EpgSnapshot>> readSnapshot,
        DateTimeOffset now,
        long? jobId,
        IReadOnlySet<string>? expectedChannels,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var channels = await db.EpgChannels.Where(channel => channel.Source == "harrygg" && channel.IsActive)
            .ToDictionaryAsync(channel => channel.ExternalChannelId, cancellationToken);
        var snapshot = await readSnapshot(channels.Keys.ToHashSet(StringComparer.Ordinal), cancellationToken);
        if ((expectedChannels is not null && !expectedChannels.SetEquals(channels.Keys)) ||
            snapshot.Slots.Any(slot => !channels.ContainsKey(slot.ChannelId)) ||
            snapshot.Rejected.Any(slot => !channels.ContainsKey(slot.ChannelId)))
        {
            throw new InvalidDataException("Active channels changed while the snapshot was being retrieved.");
        }
        var cutoff = RetentionCutoff(now);
        snapshot = snapshot with { Slots = snapshot.Slots.Where(slot => slot.StartsAt >= cutoff).ToArray() };
        if (snapshot.Slots.Count == 0)
        {
            throw new InvalidDataException("Snapshot contains no slots within the retained period.");
        }

        var keys = await db.EpgTitleKeys.ToListAsync(cancellationToken);
        var titles = await db.EpgTitles.ToDictionaryAsync(title => title.Id, cancellationToken);
        var observations = await db.EpgTitleObservations.ToListAsync(cancellationToken);
        var episodes = await db.EpgEpisodes.ToListAsync(cancellationToken);
        var airings = await db.EpgAirings.Where(airing => channels.Values.Select(channel => channel.Id).Contains(airing.ChannelId))
            .ToListAsync(cancellationToken);

        var proposed = snapshot.Slots.Where(slot => slot.Title.IsSeries || slot.Description is not null)
            .GroupBy(slot => (channels[slot.ChannelId].Id, slot.Title.NormalizedName))
            .ToDictionary(group => group.Key, group => group.Select(slot => ConfirmedKey(slot, channels[slot.ChannelId].Id)).Distinct().Count());
        var counts = channels.Values.ToDictionary(channel => channel.Id, _ => new ImportCounts());
        var conflicts = new HashSet<(long ChannelId, string Name)>();
        var classificationReasons = new Dictionary<(long ChannelId, long TitleId, string Reason), int>();

        foreach (var slot in snapshot.Slots.OrderBy(slot => slot.Title.IsSeries || slot.Description is not null ? 0 : 1)
                     .ThenBy(slot => slot.ChannelId, StringComparer.Ordinal).ThenBy(slot => slot.StartsAt))
        {
            var channel = channels[slot.ChannelId];
            var existingAiring = airings.FirstOrDefault(airing => airing.ChannelId == channel.Id && airing.StartsAt == slot.StartsAt);
            if (existingAiring is not null && existingAiring.StartsAt <= now)
            {
                continue;
            }

            var candidates = observations.Where(item => item.ChannelId == channel.Id && item.NormalizedName == slot.Title.NormalizedName)
                .Select(item => item.TitleId).Distinct().ToArray();
            var isConfirmed = slot.Title.IsSeries || slot.Description is not null;
            if ((!isConfirmed && candidates.Length > 1) ||
                (isConfirmed && candidates.Length > 0 && proposed[(channel.Id, slot.Title.NormalizedName)] > 1))
            {
                conflicts.Add((channel.Id, slot.Title.NormalizedName));
            }
            var identity = isConfirmed ? ConfirmedKey(slot, channel.Id) : Key("temporary", channel.Id.ToString(), slot.Title.NormalizedName);
            var key = keys.FirstOrDefault(item => item.Version == 1 && item.Kind == identity.Kind && item.Value == identity.Value);
            if (!slot.Title.IsSeries && key is null)
            {
                var local = Key("series", channel.Id.ToString(), slot.Title.NormalizedName);
                key = keys.FirstOrDefault(item => item.Version == 1 && item.Kind == local.Kind && item.Value == local.Value &&
                    (titles[item.TitleId].ManualType is "series" or "show" ||
                     (!item.ManualOnly && titles[item.TitleId].ManualType is null && titles[item.TitleId].AutomaticType == "series")));
            }

            long? titleId = key?.TitleId;
            if (titleId is null && isConfirmed && candidates.Length == 1 && proposed[(channel.Id, slot.Title.NormalizedName)] == 1)
            {
                var temporary = Key("temporary", channel.Id.ToString(), slot.Title.NormalizedName);
                var temporaryKey = keys.FirstOrDefault(item => item.Kind == temporary.Kind && item.Value == temporary.Value);
                if (temporaryKey?.TitleId == candidates[0] &&
                    !keys.Any(item => item.TitleId == candidates[0] && item.Kind != "temporary"))
                {
                    titleId = candidates[0];
                }
            }

            if (titleId is null && !isConfirmed && candidates.Length == 1)
            {
                titleId = candidates[0];
            }

            if (titleId is null)
            {
                var title = new EpgTitle
                {
                    Title = slot.Title.Name,
                    NormalizedName = slot.Title.NormalizedName,
                    AutomaticType = slot.Title.IsSeries ? "series" : "movie",
                    Description = slot.Title.IsSeries ? null : slot.Description
                };
                db.EpgTitles.Add(title);
                await db.SaveChangesAsync(cancellationToken);
                titles.Add(title.Id, title);
                titleId = title.Id;
            }

            if (key is null && (isConfirmed || candidates.Length != 1))
            {
                key = new EpgTitleKey { Kind = identity.Kind, Value = identity.Value, TitleId = titleId.Value, ChannelId = identity.Kind == "description" ? null : channel.Id };
                db.EpgTitleKeys.Add(key);
                keys.Add(key);
            }

            var reason = slot.Title.EpisodeNumber.HasValue ? "episode_marker" :
                slot.Title.IsSeries ? "series_marker" : "no_series_marker";
            var classificationKey = (channel.Id, titleId.Value, reason);
            classificationReasons[classificationKey] = classificationReasons.GetValueOrDefault(classificationKey) + 1;

            if (slot.Title.IsSeries)
            {
                titles[titleId.Value].AutomaticType = "series";
                if (key is not null && key.Kind == "series")
                {
                    key.ManualOnly = false;
                }
            }

            if (!observations.Any(item => item.ChannelId == channel.Id && item.NormalizedName == slot.Title.NormalizedName && item.TitleId == titleId))
            {
                var observation = new EpgTitleObservation { ChannelId = channel.Id, NormalizedName = slot.Title.NormalizedName, TitleId = titleId.Value };
                db.EpgTitleObservations.Add(observation);
                observations.Add(observation);
            }

            long? episodeId = null;
            if (slot.Title.SeasonNumber is int season && slot.Title.EpisodeNumber is int number)
            {
                var episode = episodes.FirstOrDefault(item => item.TitleId == titleId && item.SeasonNumber == season && item.EpisodeNumber == number);
                if (episode is null)
                {
                    episode = new EpgEpisode { TitleId = titleId.Value, SeasonNumber = season, EpisodeNumber = number, Description = slot.Description };
                    db.EpgEpisodes.Add(episode);
                    await db.SaveChangesAsync(cancellationToken);
                    episodes.Add(episode);
                }

                episodeId = episode.Id;
            }

            if (existingAiring is null)
            {
                existingAiring = new EpgAiring { ChannelId = channel.Id, StartsAt = slot.StartsAt };
                db.EpgAirings.Add(existingAiring);
                airings.Add(existingAiring);
                counts[channel.Id].Created++;
            }
            else if (existingAiring.TitleId != titleId.Value || existingAiring.EpisodeId != episodeId ||
                existingAiring.EndsAt != slot.EndsAt || existingAiring.OriginalTitle != slot.OriginalTitle ||
                existingAiring.Description != slot.Description || existingAiring.Status != "active")
            {
                counts[channel.Id].Updated++;
            }

            existingAiring.TitleId = titleId.Value;
            existingAiring.EpisodeId = episodeId;
            existingAiring.EndsAt = slot.EndsAt;
            existingAiring.OriginalTitle = slot.OriginalTitle;
            existingAiring.Description = slot.Description;
            existingAiring.Status = "active";
            existingAiring.LastImportJobId = jobId;
        }

        foreach (var old in airings.Where(airing => airing.StartsAt > now && airing.EndsAt.HasValue && airing.Status != "replaced"))
        {
            var channel = channels.Values.Single(item => item.Id == old.ChannelId);
            var newSlots = snapshot.Slots.Where(slot => slot.ChannelId == channel.ExternalChannelId && slot.EndsAt.HasValue).ToArray();
            if (newSlots.Any(slot => slot.StartsAt == old.StartsAt))
            {
                continue;
            }

            var overlapping = newSlots.Where(slot => slot.StartsAt < old.EndsAt && slot.EndsAt > old.StartsAt)
                .OrderBy(slot => slot.StartsAt).ToArray();
            if (overlapping.Length == 0)
            {
                continue;
            }

            var cursor = old.StartsAt;
            foreach (var slot in overlapping)
            {
                if (slot.StartsAt > cursor)
                {
                    break;
                }

                if (slot.EndsAt > cursor)
                {
                    cursor = slot.EndsAt.Value;
                }
            }

            var firstDay = LocalDate(old.StartsAt);
            var lastDay = LocalDate(old.EndsAt!.Value.AddTicks(-1));
            var rejected = snapshot.Rejected.Any(item => item.ChannelId == channel.ExternalChannelId &&
                (item.StartsAt is null || (LocalDate(item.StartsAt.Value) >= firstDay && LocalDate(item.StartsAt.Value) <= lastDay)));
            var nextStatus = cursor >= old.EndsAt && !rejected ? "replaced" : "unconfirmed";
            if (old.Status != nextStatus)
            {
                if (nextStatus == "replaced") counts[channel.Id].Replaced++;
                else counts[channel.Id].Unconfirmed++;
            }
            old.Status = nextStatus;
        }

        await db.SaveChangesAsync(cancellationToken);
        var consolidation = await new EpgIdentityConsolidator(db).ConsolidateAsync(cancellationToken);
        conflicts.ExceptWith(consolidation.Resolved);
        foreach (var conflict in consolidation.Conflicts) conflicts.Add(conflict);
        classificationReasons = classificationReasons
            .GroupBy(item =>
            {
                var titleId = item.Key.TitleId;
                while (consolidation.TitleIds.TryGetValue(titleId, out var canonicalId)) titleId = canonicalId;
                var reason = item.Key.Reason == "no_series_marker" && consolidation.Inferred.Contains((item.Key.ChannelId, titleId))
                    ? "multiple_descriptions" : item.Key.Reason;
                return (item.Key.ChannelId, TitleId: titleId, Reason: reason);
            })
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Value));
        var availableSlots = airings.Where(airing => airing.Status == "active").Select(airing =>
            new EpgSlot(channels.Values.Single(channel => channel.Id == airing.ChannelId).ExternalChannelId,
                airing.StartsAt, airing.EndsAt, airing.OriginalTitle, airing.Description, EpgTitleParser.Parse(airing.OriginalTitle))).ToArray();
        var available = EpgCoverageCalculator.Calculate(availableSlots).ToDictionary(item => (channels[item.ChannelId].Id, item.Date));
        var latest = EpgCoverageCalculator.Calculate(snapshot.Slots).ToDictionary(item => (channels[item.ChannelId].Id, item.Date));
        var rejectedByDay = snapshot.Rejected.Where(item => item.StartsAt.HasValue)
            .GroupBy(item => (channels[item.ChannelId].Id, LocalDate(item.StartsAt!.Value)))
            .ToDictionary(group => group.Key, group => group.Count());
        var coverage = await db.EpgChannelDayCoverage.Where(item => channels.Values.Select(channel => channel.Id).Contains(item.ChannelId)).ToListAsync(cancellationToken);
        var coverageKeys = available.Keys.Concat(latest.Keys).Concat(rejectedByDay.Keys)
            .Concat(coverage.Select(item => (item.ChannelId, item.Date))).Distinct();
        foreach (var coverageKey in coverageKeys)
        {
            var day = coverage.FirstOrDefault(item => item.ChannelId == coverageKey.Item1 && item.Date == coverageKey.Item2);
            if (day is null)
            {
                day = new EpgChannelDayCoverage { ChannelId = coverageKey.Item1, Date = coverageKey.Item2 };
                db.EpgChannelDayCoverage.Add(day);
            }

            available.TryGetValue(coverageKey, out var availableDay);
            latest.TryGetValue(coverageKey, out var latestDay);
            day.AvailableIntervals = JsonSerializer.Serialize(availableDay?.Intervals ?? []);
            day.AvailableSlotCount = availableDay?.SlotCount ?? 0;
            day.LatestAttemptIntervals = JsonSerializer.Serialize(latestDay?.Intervals ?? []);
            day.LatestAttemptSlotCount = latestDay?.SlotCount ?? 0;
            day.RejectedCount = rejectedByDay.GetValueOrDefault(coverageKey);
            day.LatestAttemptJobId = jobId;
        }

        if (jobId.HasValue)
        {
            db.BackgroundJobEvents.Add(new BackgroundJobEvent
            {
                JobId = jobId.Value,
                OccurredAt = now,
                Level = conflicts.Count > 0 ? "warning" : "information",
                EventCode = "epg_import_summary",
                Message = "EPG snapshot applied.",
                DataJson = JsonSerializer.Serialize(new
                {
                    identityConflicts = conflicts.Count,
                    channels = channels.Values.ToDictionary(channel => channel.ExternalChannelId,
                        channel => new { counts[channel.Id].Created, counts[channel.Id].Updated,
                            counts[channel.Id].Replaced, counts[channel.Id].Unconfirmed,
                            identityConflicts = conflicts.Count(item => item.ChannelId == channel.Id),
                            rejectedWithoutDate = snapshot.Rejected.Count(item => item.ChannelId == channel.ExternalChannelId && item.StartsAt is null),
                            classifications = classificationReasons.Where(item => item.Key.ChannelId == channel.Id)
                                .Select(item => new { titleId = item.Key.TitleId, reason = item.Key.Reason, slotCount = item.Value }).ToArray(),
                            coverage = coverageKeys.Where(key => key.Item1 == channel.Id).OrderBy(key => key.Item2).Select(key => new
                            {
                                date = key.Item2,
                                available = available.GetValueOrDefault(key),
                                attempt = latest.GetValueOrDefault(key),
                                rejected = rejectedByDay.GetValueOrDefault(key)
                            }).ToArray() })
                })
            });
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return snapshot;
    }

    private static DateOnly LocalDate(DateTimeOffset timestamp) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timestamp, Sofia).DateTime);

    private sealed class ImportCounts
    {
        public int Created { get; set; }
        public int Updated { get; set; }
        public int Replaced { get; set; }
        public int Unconfirmed { get; set; }
    }

    public async Task<int> ReclassifyExistingTitlesAsync(CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var consolidation = await new EpgIdentityConsolidator(db).ConsolidateAsync(cancellationToken);
        var parsedAirings = await db.EpgAirings.AsNoTracking()
            .Select(airing => new { airing.TitleId, airing.OriginalTitle })
            .ToArrayAsync(cancellationToken);
        var seriesTitleIds = parsedAirings
            .Where(airing => EpgTitleParser.Parse(airing.OriginalTitle).IsSeries)
            .Select(airing => airing.TitleId)
            .Distinct()
            .ToArray();
        if (seriesTitleIds.Length == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return consolidation.ReclassifiedCount;
        }

        var updated = await db.EpgTitles
            .Where(title => seriesTitleIds.Contains(title.Id) && title.AutomaticType == "movie")
            .ExecuteUpdateAsync(updates => updates.SetProperty(title => title.AutomaticType, "series"), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return consolidation.ReclassifiedCount + updated;
    }

    public async Task<bool> ClassifyAsync(long titleId, long channelId, string? manualType, CancellationToken cancellationToken = default)
    {
        if (manualType is not (null or "movie" or "series" or "show"))
        {
            throw new ArgumentOutOfRangeException(nameof(manualType));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var title = await db.EpgTitles.SingleAsync(item => item.Id == titleId, cancellationToken);
        var observed = await db.EpgTitleObservations.AnyAsync(item => item.TitleId == titleId && item.ChannelId == channelId &&
            item.NormalizedName == title.NormalizedName, cancellationToken);
        if (!observed)
        {
            throw new InvalidOperationException("The title was not observed on this channel.");
        }

        title.ManualType = manualType;
        var conflict = false;
        if (manualType is "series" or "show")
        {
            var identity = Key("series", channelId.ToString(), title.NormalizedName);
            var existing = await db.EpgTitleKeys.SingleOrDefaultAsync(item => item.Version == 1 && item.Kind == identity.Kind && item.Value == identity.Value, cancellationToken);
            conflict = (existing is not null && existing.TitleId != titleId) ||
                await db.EpgTitleObservations.AnyAsync(item => item.ChannelId == channelId && item.NormalizedName == title.NormalizedName && item.TitleId != titleId, cancellationToken);
            if (!conflict && existing is null)
            {
                db.EpgTitleKeys.Add(new EpgTitleKey { Kind = identity.Kind, Value = identity.Value, ChannelId = channelId, TitleId = titleId, ManualOnly = true });
            }
        }
        else
        {
            var manualKeys = await db.EpgTitleKeys.Where(item => item.TitleId == titleId && item.ManualOnly).ToListAsync(cancellationToken);
            db.EpgTitleKeys.RemoveRange(manualKeys);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return conflict;
    }

    public async Task CleanupAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var cutoff = RetentionCutoff(now);
        var cutoffDate = LocalDate(now).AddMonths(-1);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.EpgAirings.Where(airing => airing.StartsAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await db.EpgChannelDayCoverage.Where(day => day.Date < cutoffDate).ExecuteDeleteAsync(cancellationToken);
        var airings = await db.EpgAirings.AsNoTracking().Where(airing => airing.Status == "active").ToListAsync(cancellationToken);
        var slots = airings.Select(airing => new EpgSlot(airing.ChannelId.ToString(), airing.StartsAt, airing.EndsAt,
            airing.OriginalTitle, airing.Description, EpgTitleParser.Parse(airing.OriginalTitle)));
        var available = EpgCoverageCalculator.Calculate(slots).ToDictionary(item => (item.ChannelId, item.Date));
        var coverage = await db.EpgChannelDayCoverage.ToListAsync(cancellationToken);
        foreach (var day in coverage)
        {
            available.TryGetValue((day.ChannelId.ToString(), day.Date), out var availableDay);
            day.AvailableIntervals = JsonSerializer.Serialize(availableDay?.Intervals ?? []);
            day.AvailableSlotCount = availableDay?.SlotCount ?? 0;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static DateTimeOffset RetentionCutoff(DateTimeOffset now)
    {
        var local = LocalDate(now).AddMonths(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, Sofia), TimeSpan.Zero);
    }

    private static (string Kind, string Value) ConfirmedKey(EpgSlot slot, long channelId) => slot.Title.IsSeries
        ? Key("series", channelId.ToString(), slot.Title.NormalizedName)
        : Key("description", "harrygg", slot.Title.NormalizedName, EpgTitleParser.Normalize(slot.Description!));

    internal static (string Kind, string Value) Key(string kind, params string[] parts)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts));
        return (kind, Convert.ToHexString(SHA256.HashData(bytes)));
    }
}