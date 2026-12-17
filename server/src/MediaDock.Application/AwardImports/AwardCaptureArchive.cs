using System.Collections.Immutable;
using System.Security.Cryptography;

namespace MediaDock.Application.AwardImports;

public enum AwardSectionState { NavigationOnly, RenderedEmpty, Partial, Complete }

public sealed record AwardSectionObservation(string RawLabel, string? SourceCategoryId, AwardSectionState State,
    AwardResultStatus ResultStatus, int RawCardCount, ImmutableArray<AwardCaptureNomination> Cards);

public sealed record AwardCaptureArchive(AwardEdition Edition, string InputSha256, string Adapter, int SchemaVersion,
    string ParserVersion, string SourceUrl, DateTimeOffset CapturedAt, AwardCaptureCompleteness Completeness,
    ImmutableArray<AwardSectionObservation> Sections, ImmutableArray<AwardCaptureDiagnostic> Diagnostics)
{
    public static AwardCaptureArchive Read(ReadOnlySpan<byte> input, string adapter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(adapter);
        var capture = AwardImportCaptureReader.Read(input);
        var edition = new AwardEdition(capture.Source == AwardSource.Oscars ? "oscar" : "golden_globes",
            capture.EventId, capture.EditionId, capture.CeremonyYear, capture.CeremonyNumber);
        var sections = ImmutableArray.CreateBuilder<AwardSectionObservation>();
        foreach (var category in capture.Categories)
        {
            var state = category.RawCardCount == 0 ? AwardSectionState.RenderedEmpty
                : category.Completeness == AwardCaptureCompleteness.Incomplete || category.RawCardCount != category.Nominations.Count
                    ? AwardSectionState.Partial : AwardSectionState.Complete;
            sections.Add(new(category.RawLabel, category.SourceCategoryId, state, category.ResultStatus,
                category.RawCardCount, [.. category.Nominations.Select(card => card with { Credits = card.Credits.ToImmutableArray() })]));
        }
        foreach (var diagnostic in capture.Diagnostics)
        {
            if (diagnostic.Code is "navigation-only-category" or "missing-section" && diagnostic.CategoryLabel is string label)
                sections.Add(new(label, null, AwardSectionState.NavigationOnly, AwardResultStatus.Unknown, 0, []));
        }
        return new(edition, Convert.ToHexStringLower(SHA256.HashData(input)), adapter, capture.SchemaVersion,
            capture.ParserVersion, capture.SourceUrl, capture.CapturedAt, capture.Completeness,
            sections.ToImmutable(), [.. capture.Diagnostics]);
    }
}