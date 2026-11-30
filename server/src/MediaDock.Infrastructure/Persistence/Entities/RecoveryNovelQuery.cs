namespace MediaDock.Infrastructure.Persistence.Entities;

public sealed class RecoveryNovelQuery
{
    public long Id { get; set; }
    public Guid GroupId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string NormalizedTitle { get; set; } = string.Empty;
    public int? Year { get; set; }
    public int YearKey { get; set; }
    public DateTimeOffset ReservedAt { get; set; }
    public string Outcome { get; set; } = "unknown";
    public DateTimeOffset? CompletedAt { get; set; }
    public string? ResultImdbId { get; set; }
    public string? ResultMetadataJson { get; set; }
    public int? HttpAttempts { get; set; }
}