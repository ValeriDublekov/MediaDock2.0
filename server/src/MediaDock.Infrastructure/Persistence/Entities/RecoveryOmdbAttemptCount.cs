namespace MediaDock.Infrastructure.Persistence.Entities;

public sealed class RecoveryOmdbAttemptCount
{
    public Guid GroupId { get; set; }
    public int Attempts { get; set; }
}