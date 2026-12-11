namespace MediaDock.Infrastructure.Persistence.Entities;

public sealed class EpgChannel
{
    public long Id { get; set; }
    public string Source { get; set; } = "harrygg";
    public string ExternalChannelId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class EpgTitle
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string NormalizedName { get; set; } = string.Empty;
    public string AutomaticType { get; set; } = "movie";
    public string? ManualType { get; set; }
    public string? Description { get; set; }
}

public sealed class EpgTitleKey
{
    public long Id { get; set; }
    public int Version { get; set; } = 1;
    public string Kind { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public long TitleId { get; set; }
    public long? ChannelId { get; set; }
    public bool ManualOnly { get; set; }
}

public sealed class EpgTitleObservation
{
    public long ChannelId { get; set; }
    public string NormalizedName { get; set; } = string.Empty;
    public long TitleId { get; set; }
}

public sealed class EpgEpisode
{
    public long Id { get; set; }
    public long TitleId { get; set; }
    public int SeasonNumber { get; set; }
    public int EpisodeNumber { get; set; }
    public string? Description { get; set; }
}

public sealed class EpgAiring
{
    public long Id { get; set; }
    public long ChannelId { get; set; }
    public long TitleId { get; set; }
    public long? EpisodeId { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public string OriginalTitle { get; set; } = string.Empty;
    public string? Description { get; set; }
    public long? LastImportJobId { get; set; }
    public string Status { get; set; } = "active";
}

public sealed class EpgChannelDayCoverage
{
    public long ChannelId { get; set; }
    public DateOnly Date { get; set; }
    public string AvailableIntervals { get; set; } = "[]";
    public string LatestAttemptIntervals { get; set; } = "[]";
    public int AvailableSlotCount { get; set; }
    public int LatestAttemptSlotCount { get; set; }
    public int RejectedCount { get; set; }
    public long? LatestAttemptJobId { get; set; }
}