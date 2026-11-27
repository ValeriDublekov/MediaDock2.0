namespace MediaDock.Application.Ingestion;

public sealed record RecoveryCandidate(
    long LogId,
    long SourceId,
    string SourceItemKey,
    string TorrentUrl,
    string RawTitle,
    string FeedType,
    string FailureReason,
    int? ParsedYear,
    IReadOnlyList<string> LookupTitles);