using System.Text;

namespace MediaDock.Application.Ingestion;

public sealed record FavoriteAvailableMovie(string Title, int? Year, decimal? ImdbRating);

public static class FavoriteAvailabilityMessage
{
    public const string Subject = "MediaDock: favorite movies available";

    public static string CreateBody(IEnumerable<FavoriteAvailableMovie> movies)
    {
        var body = new StringBuilder("The following favorite movies are available to download:\n\n");
        foreach (var movie in movies)
        {
            body.Append("- ").Append(movie.Title.Replace('\r', ' ').Replace('\n', ' '));
            if (movie.Year is not null)
            {
                body.Append(" (").Append(movie.Year).Append(')');
            }

            if (movie.ImdbRating is not null)
            {
                body.Append(" - IMDb: ").Append(movie.ImdbRating.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            }

            body.Append('\n');
        }

        return body.ToString();
    }
}