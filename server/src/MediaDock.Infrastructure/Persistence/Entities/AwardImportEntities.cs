namespace MediaDock.Infrastructure.Persistence.Entities;

public sealed class AwardCategoryDefinition
{
    public long Id { get; set; }
    public string Source { get; set; } = string.Empty;
    public string StableKey { get; set; } = string.Empty;
}

public sealed class AwardCategoryParticipation
{
    public long CategoryId { get; set; }
    public bool Enabled { get; set; }
}

public sealed class AwardCategoryWeightBinding
{
    public long CategoryId { get; set; }
    public long WeightId { get; set; }
    public string Source { get; set; } = string.Empty;
}

public sealed class AwardCategoryAliasRevisionEntity
{
    public long Id { get; set; }
    public long CategoryId { get; set; }
    public string Source { get; set; } = string.Empty;
    public string Adapter { get; set; } = string.Empty;
    public string RawName { get; set; } = string.Empty;
    public string? VerifiedId { get; set; }
    public int? FromEdition { get; set; }
    public int? ThroughEdition { get; set; }
    public string Decision { get; set; } = string.Empty;
    public DateTimeOffset RecordedAt { get; set; }
}

public sealed class AwardEditionEntity
{
    public long Id { get; set; }
    public string Source { get; set; } = string.Empty;
    public string EventId { get; set; } = string.Empty;
    public string EditionId { get; set; } = string.Empty;
    public int? CeremonyYear { get; set; }
    public int? CeremonyNumber { get; set; }
    public int? FilmYear { get; set; }
}

public sealed class AwardEditionEquivalenceEntity
{
    public string Source { get; set; } = string.Empty;
    public string CaptureEventId { get; set; } = string.Empty;
    public string CaptureEditionId { get; set; } = string.Empty;
    public long LegacyEditionId { get; set; }
    public string Actor { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
    public DateTimeOffset RecordedAt { get; set; }
}

public sealed class AwardNominationEntity
{
    public long Id { get; set; }
    public string Source { get; set; } = string.Empty;
    public long EditionId { get; set; }
    public long? CategoryId { get; set; }
    public string? IdentityNamespace { get; set; }
    public string? IdentityKey { get; set; }
    public string? IdentityTuple { get; set; }
    public string? Detail { get; set; }
    public string? ExternalId { get; set; }
    public string? Outcome { get; set; }
    public long? OscarNominationId { get; set; }
    public long? GoldenGlobeNominationId { get; set; }
}

public sealed class AwardCaptureEntity
{
    public long Id { get; set; }
    public string Source { get; set; } = string.Empty;
    public long EditionId { get; set; }
    public string InputSha256 { get; set; } = string.Empty;
    public string Adapter { get; set; } = string.Empty;
    public int SchemaVersion { get; set; }
    public string ParserVersion { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public DateTimeOffset CapturedAt { get; set; }
    public string Completeness { get; set; } = string.Empty;
    public string Diagnostics { get; set; } = "[]";
}

public sealed class AwardSectionObservationEntity
{
    public long Id { get; set; }
    public long CaptureId { get; set; }
    public long EditionId { get; set; }
    public string Source { get; set; } = string.Empty;
    public int Ordinal { get; set; }
    public string RawLabel { get; set; } = string.Empty;
    public string? SourceCategoryId { get; set; }
    public string State { get; set; } = string.Empty;
    public string ResultStatus { get; set; } = string.Empty;
    public int RawCardCount { get; set; }
}

public sealed class AwardCardObservationEntity
{
    public long Id { get; set; }
    public long SectionId { get; set; }
    public long EditionId { get; set; }
    public string Source { get; set; } = string.Empty;
    public int Ordinal { get; set; }
    public long? NominationId { get; set; }
    public string Evidence { get; set; } = "{}";
}

public sealed class AwardNominationWorkEntity
{
    public long Id { get; set; }
    public long NominationId { get; set; }
    public string Source { get; set; } = string.Empty;
    public int Ordinal { get; set; }
    public string Label { get; set; } = string.Empty;
    public int? FilmYear { get; set; }
    public string? Episode { get; set; }
    public long? OscarMovieId { get; set; }
    public long? GoldenGlobeTitleId { get; set; }
}

public sealed class AwardNomineeEntity
{
    public long Id { get; set; }
    public long NominationId { get; set; }
    public int Ordinal { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? SourceId { get; set; }
    public string? Role { get; set; }
}

public sealed class AwardCreditEntity
{
    public long Id { get; set; }
    public long NominationId { get; set; }
    public int Ordinal { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? SourceId { get; set; }
    public string? Role { get; set; }
}

public sealed class AwardNominationRevisionEntity
{
    public long Id { get; set; }
    public long NominationId { get; set; }
    public string Actor { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
    public DateTimeOffset RecordedAt { get; set; }
    public string? Before { get; set; }
    public string After { get; set; } = "{}";
}

public sealed class AwardNominationAliasEntity
{
    public long Id { get; set; }
    public long NominationId { get; set; }
    public string Source { get; set; } = string.Empty;
    public string Namespace { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
}