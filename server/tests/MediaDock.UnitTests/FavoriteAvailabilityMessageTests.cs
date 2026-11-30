using MediaDock.Application.Ingestion;

namespace MediaDock.UnitTests;

public sealed class FavoriteAvailabilityMessageTests
{
    [Fact]
    public void BodyContainsOnlyMovieDetails()
    {
        var body = FavoriteAvailabilityMessage.CreateBody(
        [
            new FavoriteAvailableMovie("The Matrix", 1999, 8.7m),
            new FavoriteAvailableMovie("Another\nMovie", null, null)
        ]);

        Assert.Contains("- The Matrix (1999) - IMDb: 8.7", body);
        Assert.Contains("- Another Movie", body);
        Assert.DoesNotContain("http", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("torrent", body, StringComparison.OrdinalIgnoreCase);
    }
}