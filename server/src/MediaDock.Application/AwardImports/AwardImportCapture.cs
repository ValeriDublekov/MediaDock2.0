namespace MediaDock.Application.AwardImports;

public enum AwardSource { Oscars, GoldenGlobes }
public enum AwardCaptureCompleteness { Incomplete, Complete }
public enum AwardResultStatus { Unknown, Pending, Final }
public enum AwardOutcome { Unknown, Pending, Won, NotWon }
public enum AwardMediaType { Unknown, Movie, Series, Other }
public enum AwardDiagnosticSeverity { Info, Warning, Error }

public sealed record AwardImportCapture(
    int SchemaVersion,
    AwardSource Source,
    string EventId,
    string EditionId,
    int CeremonyYear,
    int? CeremonyNumber,
    string SourceUrl,
    DateTimeOffset CapturedAt,
    string ParserVersion,
    AwardCaptureCompleteness Completeness,
    IReadOnlyList<AwardCaptureCategory> Categories,
    IReadOnlyList<AwardCaptureDiagnostic> Diagnostics);

public sealed record AwardCaptureCategory(
    string RawLabel,
    string? SourceCategoryId,
    AwardCaptureCompleteness Completeness,
    AwardResultStatus ResultStatus,
    int RawCardCount,
    IReadOnlyList<AwardCaptureNomination> Nominations);

public sealed record AwardCaptureNomination(
    string? SourceNominationId,
    AwardOutcome Outcome,
    AwardCaptureWork? Work,
    IReadOnlyList<AwardCaptureCredit> Credits,
    string? Detail);

public sealed record AwardCaptureWork(string Label, string? ImdbTitleId, AwardMediaType MediaType, int? ReleaseYear);
public sealed record AwardCaptureCredit(string Name, string? ImdbPersonId, string? Role);
public sealed record AwardCaptureDiagnostic(AwardDiagnosticSeverity Severity, string Code, string? CategoryLabel, string Message);