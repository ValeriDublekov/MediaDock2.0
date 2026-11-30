namespace MediaDock.Infrastructure.Persistence.Entities;

public sealed class GeminiQuotaReservationEntity
{
    public long Id { get; set; }
    public DateTimeOffset ReservedAt { get; set; }
    public int InputTokens { get; set; }
    public DateTimeOffset? ProviderBlockedUntil { get; set; }
}