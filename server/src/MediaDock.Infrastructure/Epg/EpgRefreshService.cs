using MediaDock.Application.Epg;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Epg;

public sealed class EpgRefreshService(MediaDockDbContext db, IEpgSource source, EpgFixtureImporter importer, TimeProvider? clock = null)
{
    public async Task<EpgDownloadResult> RefreshAsync(long jobId, DateTimeOffset now, CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? beforeApply = null)
    {
        var channelIds = await db.EpgChannels.AsNoTracking()
            .Where(channel => channel.Source == "harrygg" && channel.IsActive)
            .Select(channel => channel.ExternalChannelId)
            .ToArrayAsync(cancellationToken);
        var activeChannels = channelIds.ToHashSet(StringComparer.Ordinal);
        var download = await source.DownloadAsync(activeChannels, cancellationToken);
        if (beforeApply is not null) await beforeApply(cancellationToken);
        var snapshot = await importer.ImportAsync(download.Snapshot, clock?.GetUtcNow() ?? now, jobId, cancellationToken, activeChannels);
        return download with { Snapshot = snapshot };
    }
}