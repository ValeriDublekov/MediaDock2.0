using MediaDock.Application.Epg;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Epg;

internal sealed record EpgConsolidationResult(
    Dictionary<long, long> TitleIds,
    HashSet<(long ChannelId, string Name)> Conflicts,
    HashSet<(long ChannelId, string Name)> Resolved,
    HashSet<(long ChannelId, long TitleId)> Inferred,
    int ReclassifiedCount);

internal sealed class EpgIdentityConsolidator(MediaDockDbContext db)
{
    public async Task<EpgConsolidationResult> ConsolidateAsync(CancellationToken cancellationToken)
    {
        var titles = await db.EpgTitles.ToDictionaryAsync(item => item.Id, cancellationToken);
        var observations = await db.EpgTitleObservations.ToListAsync(cancellationToken);
        var keys = await db.EpgTitleKeys.ToListAsync(cancellationToken);
        var airings = await db.EpgAirings.ToListAsync(cancellationToken);
        var descriptionsByName = airings.Where(item => !string.IsNullOrWhiteSpace(item.Description))
            .ToLookup(item => (item.ChannelId, EpgTitleParser.Parse(item.OriginalTitle).NormalizedName));
        var episodes = await db.EpgEpisodes.ToListAsync(cancellationToken);
        var ignored = await db.UserIgnoredEpgTitles.ToListAsync(cancellationToken);
        var result = new EpgConsolidationResult([], [], [], [], 0);
        var reclassified = 0;

        foreach (var group in observations.GroupBy(item => (item.ChannelId, item.NormalizedName)).ToArray())
        {
            var titleIds = group.Select(item => item.TitleId).Distinct().Order().ToArray();
            if (titleIds.Any(id => !titles.ContainsKey(id))) continue;
            var descriptions = descriptionsByName[group.Key].Where(item => titleIds.Contains(item.TitleId))
                .Select(item => item.Description)
                .Where(description => !string.IsNullOrWhiteSpace(description))
                .Select(description => EpgTitleParser.Normalize(description!)).Distinct().Take(2).Count();
            if (descriptions < 2) continue;

            var groupEpisodes = episodes.Where(item => titleIds.Contains(item.TitleId)).ToArray();
            var localKey = EpgFixtureImporter.Key("series", group.Key.ChannelId.ToString(), group.Key.NormalizedName);
            var existingKey = keys.FirstOrDefault(item => item.Version == 1 && item.Kind == localKey.Kind && item.Value == localKey.Value);
            var manualTypes = titleIds.Select(id => titles[id].ManualType).Where(type => type is not null).Distinct().ToArray();
            var conflictingEpisodes = groupEpisodes.GroupBy(item => (item.SeasonNumber, item.EpisodeNumber))
                .Any(items => items.Select(item => item.Description).Where(description => !string.IsNullOrWhiteSpace(description))
                    .Distinct(StringComparer.Ordinal).Skip(1).Any());
            var unpreservedDescription = titleIds.Skip(1).Any(id => titles[id].Description is { Length: > 0 } description &&
                !airings.Any(airing => airing.TitleId == id && airing.Description == description));
            if (manualTypes.Length > 1 || manualTypes.Contains("movie") || conflictingEpisodes || unpreservedDescription ||
                (existingKey is not null && !titleIds.Contains(existingKey.TitleId)) ||
                (titleIds.Length > 1 && observations.Any(item => titleIds.Contains(item.TitleId) && item.ChannelId != group.Key.ChannelId)))
            {
                result.Conflicts.Add((group.Key.ChannelId, group.Key.NormalizedName));
                continue;
            }

            var canonicalId = titleIds[0];
            var canonical = titles[canonicalId];
            if (canonical.AutomaticType != "series") reclassified++;
            canonical.AutomaticType = "series";
            canonical.ManualType = manualTypes.SingleOrDefault();

            var episodeMap = new Dictionary<long, long>();
            foreach (var episodeGroup in groupEpisodes.GroupBy(item => (item.SeasonNumber, item.EpisodeNumber)))
            {
                var canonicalEpisode = episodeGroup.FirstOrDefault(item => item.TitleId == canonicalId);
                var description = episodeGroup.Select(item => item.Description).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
                if (canonicalEpisode is null)
                {
                    canonicalEpisode = new EpgEpisode { TitleId = canonicalId, SeasonNumber = episodeGroup.Key.SeasonNumber,
                        EpisodeNumber = episodeGroup.Key.EpisodeNumber, Description = description };
                    db.EpgEpisodes.Add(canonicalEpisode);
                    await db.SaveChangesAsync(cancellationToken);
                    episodes.Add(canonicalEpisode);
                }
                else if (string.IsNullOrWhiteSpace(canonicalEpisode.Description)) canonicalEpisode.Description = description;
                foreach (var episode in episodeGroup) episodeMap[episode.Id] = canonicalEpisode.Id;
            }

            foreach (var aliasId in titleIds.Skip(1))
            {
                result.TitleIds[aliasId] = canonicalId;
                foreach (var key in keys.Where(item => item.TitleId == aliasId)) key.TitleId = canonicalId;
                foreach (var airing in airings.Where(item => item.TitleId == aliasId))
                {
                    airing.TitleId = canonicalId;
                    if (airing.EpisodeId is long episodeId) airing.EpisodeId = episodeMap[episodeId];
                }
                foreach (var observation in observations.Where(item => item.TitleId == aliasId).ToArray())
                {
                    if (!observations.Any(item => item.TitleId == canonicalId && item.ChannelId == observation.ChannelId &&
                        item.NormalizedName == observation.NormalizedName))
                    {
                        var transferred = new EpgTitleObservation { ChannelId = observation.ChannelId, NormalizedName = observation.NormalizedName, TitleId = canonicalId };
                        db.EpgTitleObservations.Add(transferred);
                        observations.Add(transferred);
                    }
                    db.EpgTitleObservations.Remove(observation);
                    observations.Remove(observation);
                }
                foreach (var entry in ignored.Where(item => item.TitleId == aliasId).ToArray())
                {
                    var target = ignored.FirstOrDefault(item => item.TitleId == canonicalId && item.UserId == entry.UserId);
                    if (target is null)
                    {
                        target = new UserIgnoredEpgTitle { UserId = entry.UserId, TitleId = canonicalId, CreatedAt = entry.CreatedAt };
                        db.UserIgnoredEpgTitles.Add(target);
                        ignored.Add(target);
                    }
                    else if (entry.CreatedAt < target.CreatedAt) target.CreatedAt = entry.CreatedAt;
                    db.UserIgnoredEpgTitles.Remove(entry);
                    ignored.Remove(entry);
                }
            }

            if (existingKey is null)
            {
                existingKey = new EpgTitleKey { Kind = localKey.Kind, Value = localKey.Value, ChannelId = group.Key.ChannelId, TitleId = canonicalId };
                db.EpgTitleKeys.Add(existingKey);
                keys.Add(existingKey);
            }
            else existingKey.ManualOnly = false;

            await db.SaveChangesAsync(cancellationToken);
            foreach (var episode in groupEpisodes.Where(item => item.TitleId != canonicalId))
            {
                db.EpgEpisodes.Remove(episode);
                episodes.Remove(episode);
            }
            foreach (var aliasId in titleIds.Skip(1))
            {
                db.EpgTitles.Remove(titles[aliasId]);
                titles.Remove(aliasId);
            }
            await db.SaveChangesAsync(cancellationToken);
            result.Resolved.Add((group.Key.ChannelId, group.Key.NormalizedName));
            result.Inferred.Add((group.Key.ChannelId, canonicalId));
        }

        return result with { ReclassifiedCount = reclassified };
    }
}