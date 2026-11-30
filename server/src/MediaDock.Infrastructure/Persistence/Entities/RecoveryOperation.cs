namespace MediaDock.Infrastructure.Persistence.Entities;

public sealed class RecoveryOperation
{
    public Guid Id { get; set; }
    public string EvidenceFingerprint { get; set; } = string.Empty;
    public long SourceId { get; set; }
    public string SourceItemKey { get; set; } = string.Empty;
    public long OriginalLogId { get; set; }
    public long? BackgroundJobId { get; set; }
    public string State { get; set; } = "pending";
    public long Version { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}