using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace MediaDock.Api.BackgroundJobs;

public sealed record BackgroundJobResponse(
    long Id,
    string JobType,
    string Trigger,
    string Status,
    DateTimeOffset EnqueuedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    string? CurrentStage,
    string? CurrentSource,
    DateTimeOffset? ProgressUpdatedAt,
    string? ErrorCode,
    JsonElement? ResultSummary,
    long? ScanRunId,
    string? InputFileName,
    JsonElement? Input = null);

public sealed record BackgroundJobAcceptedResponse(long Id, string Status, string StatusUrl);

public sealed record BackgroundJobEventResponse(
    long Id,
    DateTimeOffset OccurredAt,
    string Level,
    string EventCode,
    string Message,
    JsonElement? Data);

public sealed record BackgroundJobEventsResponse(
    IReadOnlyList<BackgroundJobEventResponse> Items,
    long NextAfterId);

public sealed record BackgroundJobEventQuery
{
    [Range(0, long.MaxValue)]
    public long AfterId { get; init; }

    [Range(1, 100)]
    public int PageSize { get; init; } = 50;
}

public sealed class OscarImportForm
{
    public IFormFile? File { get; init; }

    [Range(0, 9998)]
    public int YearAfter { get; init; } = 1980;
}

public sealed class GoldenGlobeImportForm
{
    public IFormFile? File { get; init; }

    [Range(0, 9998)]
    public int YearAfter { get; init; } = 1980;
}

/// <summary>Multipart form for importing a tab-separated IMDb title dataset.</summary>
public sealed record ImdbTitleImportForm
{
    public IFormFile? File { get; init; }
}

/// <summary>Filters and mode for a manual IMDb dataset import.</summary>
public sealed record ImdbDatasetImportRequest
{
    [Required, Range(1, 9999)]
    public int? FromYear { get; init; }

    [Required, Range(1, 9999)]
    public int? ToYear { get; init; }

    [Required, Range(typeof(decimal), "0", "10")]
    public decimal? MinimumRating { get; init; }

    [Required, Range(0, int.MaxValue)]
    public int? MinimumVotes { get; init; }

    [Required]
    public bool? DryRun { get; init; }
}

internal sealed record EnqueuedBackgroundJob(BackgroundJobResponse Job, bool Accepted);
