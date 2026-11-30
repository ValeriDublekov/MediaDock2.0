namespace MediaDock.Infrastructure.Persistence.Entities;

public sealed class RecoveryAiDecision
{
    public Guid OperationId { get; set; }
    public string Stage { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string ContractVersion { get; set; } = string.Empty;
    public Guid ReservationLeaseId { get; set; }
    public long ReservationVersion { get; set; }
    public DateTimeOffset ReservedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? DecisionJson { get; set; }
}