using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MediaDock.Application.AwardImports;

public static partial class AwardImportCaptureReader
{
    public const int MaxPayloadBytes = 2 * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        MaxDepth = 16,
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public static AwardImportCapture Read(ReadOnlySpan<byte> utf8Json)
    {
        Require(utf8Json.Length <= MaxPayloadBytes, "Award capture exceeds the byte limit.");
        var capture = JsonSerializer.Deserialize<AwardImportCapture>(utf8Json, Options)
            ?? throw new JsonException("Expected an award capture object.");

        Require(capture.SchemaVersion == 1, "Unsupported award capture schema version.");
        Require(HasText(capture.EventId) && HasText(capture.EditionId) && HasText(capture.ParserVersion),
            "Event ID, edition ID and parser version are required.");
        Require(IsYear(capture.CeremonyYear) && (capture.Source switch
        {
            AwardSource.Oscars => capture.CeremonyNumber is > 0,
            AwardSource.GoldenGlobes => capture.CeremonyNumber is null or > 0,
            _ => false,
        }), "Invalid ceremony year or number.");
        Require(Uri.TryCreate(capture.SourceUrl, UriKind.Absolute, out var sourceUri) &&
            sourceUri.Scheme == Uri.UriSchemeHttps && sourceUri.Host.Length > 0 && sourceUri.UserInfo.Length == 0,
            "Expected a credential-free HTTPS source URL.");
        Require(capture.CapturedAt != default, "Capture timestamp is required.");

        var complete = capture.Completeness == AwardCaptureCompleteness.Complete;
        Require(!complete || capture.Categories.Count > 0, "A complete capture must contain categories.");
        var categoryIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var category in capture.Categories)
        {
            Require(category is not null && HasText(category.RawLabel), "Category label is required.");
            if (category!.SourceCategoryId is { } categoryId)
            {
                Require(HasText(categoryId) && categoryIds.Add(categoryId), "Blank or duplicate source category ID.");
            }

            Require(!complete || category.Completeness == AwardCaptureCompleteness.Complete,
                "A complete capture cannot contain an incomplete category.");
            ValidateCategory(category);
        }

        foreach (var diagnostic in capture.Diagnostics)
        {
            Require(diagnostic is not null && HasText(diagnostic.Code) && HasText(diagnostic.Message),
                "Diagnostic code and message are required.");
            Require(!complete || diagnostic!.Severity != AwardDiagnosticSeverity.Error,
                "A complete capture cannot contain error diagnostics.");
        }

        return capture;
    }

    public static AwardImportCapture ReadImdb(ReadOnlySpan<byte> utf8Json)
    {
        var capture = Read(utf8Json);
        var expected = capture.Source == AwardSource.Oscars ? "ev0000003" : "ev0000292";
        var url = new Uri(capture.SourceUrl);
        var parts = capture.EditionId.Split('/');
        Require(capture.EventId == expected && parts.Length == 2 &&
            parts[0] == capture.CeremonyYear.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
            int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var edition) &&
            edition > 0 && parts[1][0] != '0' && url.Host is "www.imdb.com" or "imdb.com" && url.IsDefaultPort &&
            url.Query.Length == 0 && url.Fragment.Length == 0 &&
            url.AbsolutePath.TrimEnd('/') == $"/event/{expected}/{capture.EditionId}", "IMDb event and edition must match the capture.");
        Require(capture.Categories.Select(category => category.RawLabel).Distinct().Count() == capture.Categories.Count,
            "Duplicate category label.");
        return capture;
    }

    private static void ValidateCategory(AwardCaptureCategory category)
    {
        var complete = category.Completeness == AwardCaptureCompleteness.Complete;
        Require(category.RawCardCount >= category.Nominations.Count, "Raw card count is below nomination count.");
        var nominationIds = new HashSet<string>(StringComparer.Ordinal);
        var hasWinner = false;
        foreach (var nomination in category.Nominations)
        {
            Require(nomination is not null, "Nomination cannot be null.");
            if (nomination!.SourceNominationId is { } nominationId)
            {
                Require(HasText(nominationId) && nominationIds.Add(nominationId), "Blank or duplicate source nomination ID within a category.");
            }

            Require(nomination.Work is not null || nomination.Credits.Count > 0 || HasText(nomination.Detail),
                "A nomination requires a work, credit or detail.");
            if (nomination.Work is { } work)
            {
                Require(HasText(work.Label) && (work.ImdbTitleId is null || ImdbTitleId().IsMatch(work.ImdbTitleId)) &&
                    (work.ReleaseYear is null || IsYear(work.ReleaseYear.Value)), "Invalid nomination work.");
            }

            foreach (var credit in nomination.Credits)
            {
                Require(credit is not null && HasText(credit.Name) &&
                    (credit.ImdbPersonId is null || ImdbPersonId().IsMatch(credit.ImdbPersonId)), "Invalid nomination credit.");
            }

            Require(nomination.Outcome switch
            {
                AwardOutcome.NotWon => complete && category.ResultStatus == AwardResultStatus.Final,
                AwardOutcome.Won => category.ResultStatus != AwardResultStatus.Pending,
                AwardOutcome.Pending => category.ResultStatus == AwardResultStatus.Pending,
                _ => true,
            }, "Nomination outcome contradicts the category evidence.");
            hasWinner |= nomination.Outcome == AwardOutcome.Won;
        }

        Require(category.ResultStatus != AwardResultStatus.Final || !complete || hasWinner,
            "A complete final category requires an evidenced winner.");
    }

    private static bool IsYear(int year) => year is >= 1800 and <= 9999;
    private static bool HasText(string? value) => !string.IsNullOrWhiteSpace(value);

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new JsonException(message);
        }
    }

    [GeneratedRegex(@"\Att[0-9]{7,10}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImdbTitleId();

    [GeneratedRegex(@"\Anm[0-9]{7,10}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImdbPersonId();
}