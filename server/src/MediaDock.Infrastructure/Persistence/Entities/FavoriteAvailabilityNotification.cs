namespace MediaDock.Infrastructure.Persistence.Entities;

public sealed class FavoriteAvailabilityNotification
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public long TorrentReleaseId { get; set; }
    public string ImdbId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public User User { get; set; } = null!;
    public ImdbTitle ImdbTitle { get; set; } = null!;
    public TorrentRelease TorrentRelease { get; set; } = null!;
}