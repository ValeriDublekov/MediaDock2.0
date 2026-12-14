namespace MediaDock.Infrastructure.Persistence.Entities;

public sealed class UserIgnoredEpgTitle
{
    public long UserId { get; set; }
    public long TitleId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}