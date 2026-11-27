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
}