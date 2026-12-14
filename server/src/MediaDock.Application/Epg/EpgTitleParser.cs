using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MediaDock.Application.Epg;

public sealed record EpgParsedTitle(
    string Name,
    string NormalizedName,
    bool IsSeries,
    int? SeasonNumber,
    int? EpisodeNumber);

public static partial class EpgTitleParser
{
    public static EpgParsedTitle Parse(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var trimmed = title.Trim();
        var withoutRepeatMarker = RepeatMarker().Replace(trimmed, string.Empty).Trim();
        if (withoutRepeatMarker.Length > 0)
        {
            trimmed = withoutRepeatMarker;
        }

        var episode = EpisodeMarker().Match(trimmed);
        if (episode.Success &&
            int.TryParse(episode.Groups["season"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var season) &&
            int.TryParse(episode.Groups["episode"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            var name = trimmed[..episode.Index].Trim();
            if (name.Length > 0)
            {
                return new EpgParsedTitle(name, Normalize(name), true, season, number);
            }
        }

        var series = SeriesMarker().Match(trimmed);
        var seriesName = series.Success ? trimmed[..series.Index].Trim() : trimmed;
        if (seriesName.Length == 0)
        {
            seriesName = trimmed;
        }

        return new EpgParsedTitle(seriesName, Normalize(seriesName), series.Success, null, null);
    }

    public static string Normalize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var normalized = value.Normalize(NormalizationForm.FormKC).ToLowerInvariant()
            .Replace('\u2013', '-').Replace('\u2014', '-').Replace('\u2010', '-');
        return Whitespace().Replace(normalized.Trim(), " ");
    }

    [GeneratedRegex(@"\s*[-\u2010\u2013\u2014,]\s*сезон\s+(?<season>\d+)\s*,?\s*епизод\s+(?<episode>\d+)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EpisodeMarker();

    [GeneratedRegex(@"\s*/\s*п\s*/\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RepeatMarker();

    [GeneratedRegex(@"\s*[-\u2010\u2013\u2014]\s*(?:сериал(?:\s*,\s*сезон\s+\d+)?|сериен\s+филм)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeriesMarker();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}