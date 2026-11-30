using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Ingestion;

public sealed class PostgresRecoveryCandidateSelector(MediaDockDbContext dbContext)
{
    public async Task<RecoveryCandidate?> GetAsync(long logId, CancellationToken cancellationToken = default)
    {
        var log = await dbContext.ParseLogs.AsNoTracking()
            .Where(item => item.Id == logId && item.SourceId != null && item.SourceItemKey != null &&
                item.Source != null && item.RetryState == "terminal" && item.EventKind != "feed" &&
                (item.IgnoreReason == "metadata_not_found" || item.IgnoreReason == "ambiguous_title_match" ||
                 item.IgnoreReason == "movie_release_year_mismatch"))
            .Where(item => !dbContext.ParseLogs.Any(newer => newer.SourceId == item.SourceId &&
                newer.SourceItemKey == item.SourceItemKey && (newer.ProcessedAt > item.ProcessedAt ||
                (newer.ProcessedAt == item.ProcessedAt && newer.Id > item.Id))))
            .Where(item => !dbContext.RssItemStates.Any(state => state.SourceId == item.SourceId &&
                state.SourceItemKey == item.SourceItemKey && state.Disposition == "resolved"))
            .Where(item => !dbContext.TorrentReleases.Any(release => release.SourceId == item.SourceId &&
                release.SourceItemKey == item.SourceItemKey && release.TorrentMovie.ImdbId != null))
            .Select(item => new
            {
                item.Id, item.SourceId, item.SourceItemKey, item.TorrentUrl, item.RawTitle,
                FeedType = item.FeedType ?? item.Source!.FeedType, item.IgnoreReason, item.ParsedYear, item.LookupTitles
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (log is null || string.IsNullOrWhiteSpace(log.SourceItemKey) || string.IsNullOrWhiteSpace(log.RawTitle) ||
            log.RawTitle.Length > 2048 || log.FeedType is not ("movie" or "series_complete" or "series_ongoing") ||
            !Uri.TryCreate(log.TorrentUrl, UriKind.Absolute, out var torrentUri) ||
            torrentUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(torrentUri.UserInfo))
        {
            return null;
        }

        var normalizedUrl = TorrentUrlIdentity.Normalize(log.TorrentUrl!);
        if (await dbContext.TorrentReleases.AsNoTracking().AnyAsync(
            release => release.TorrentUrl == normalizedUrl, cancellationToken))
        {
            return null;
        }

        return new RecoveryCandidate(log.Id, log.SourceId!.Value, log.SourceItemKey, log.TorrentUrl!, log.RawTitle,
            log.FeedType, log.IgnoreReason!, log.ParsedYear, log.LookupTitles);
    }
}