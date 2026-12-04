using System.Text.Json;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Metadata;

public sealed record ImdbDatasetCatalogResult(
    bool DryRun, long Candidates, long ExistingOrSkipped, long WouldInsert, long Inserted,
    IReadOnlyDictionary<string, long> WouldInsertBySourceType);

public sealed class ImdbDatasetCatalogImporter(MediaDockDbContext dbContext)
{
    private const int BatchSize = 500;

    public async Task<ImdbDatasetCatalogResult> ApplyAsync(
        string candidatePath, bool dryRun, CancellationToken cancellationToken = default)
    {
        var breakdown = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["movie"] = 0, ["tvMovie"] = 0, ["tvSeries"] = 0, ["tvMiniSeries"] = 0
        };
        long candidates = 0;
        long inserted = 0;
        long wouldInsert = 0;
        await using var transaction = dryRun ? null : await dbContext.Database.BeginTransactionAsync(cancellationToken);
        using var reader = new StreamReader(candidatePath);
        var batch = new List<ImdbDatasetCandidate>(BatchSize);
        var updatedAt = DateTimeOffset.UtcNow;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            var candidate = JsonSerializer.Deserialize<ImdbDatasetCandidate>(line)
                ?? throw new InvalidDataException("IMDb staged candidate is invalid.");
            batch.Add(candidate);
            if (batch.Count == BatchSize)
                await ApplyBatchAsync();
        }
        if (batch.Count > 0)
            await ApplyBatchAsync();
        if (transaction is not null)
            await transaction.CommitAsync(cancellationToken);
        return new ImdbDatasetCatalogResult(dryRun, candidates, candidates - (dryRun ? wouldInsert : inserted),
            wouldInsert, inserted, breakdown);

        async Task ApplyBatchAsync()
        {
            var imdbIds = batch.Select(candidate => candidate.ImdbId).ToArray();
            candidates += batch.Count;
            if (dryRun)
            {
                var existing = await dbContext.ImdbTitles.AsNoTracking()
                    .Where(title => imdbIds.Contains(title.ImdbId))
                    .Select(title => title.ImdbId).ToListAsync(cancellationToken);
                var existingIds = existing.ToHashSet(StringComparer.Ordinal);
                foreach (var candidate in batch)
                {
                    if (existingIds.Contains(candidate.ImdbId)) continue;
                    wouldInsert++;
                    breakdown[candidate.SourceType]++;
                }
            }
            else
            {
                var titles = batch.Select(candidate => candidate.Title).ToArray();
                var years = batch.Select(candidate => candidate.Year).ToArray();
                var mediaTypes = batch.Select(candidate => candidate.MediaType).ToArray();
                var ratings = batch.Select(candidate => candidate.Rating).ToArray();
                var votes = batch.Select(candidate => candidate.Votes).ToArray();
                inserted += await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO imdb_titles
                        (imdb_id, title, year, media_type, imdb_rating, imdb_votes,
                         metadata_status, enrichment_attempt_count, updated_at)
                    SELECT seed.imdb_id, seed.title, seed.year, seed.media_type,
                           seed.imdb_rating, seed.imdb_votes, 'pending', 0, {updatedAt}
                    FROM unnest(
                        {imdbIds}::text[], {titles}::text[], {years}::integer[],
                        {mediaTypes}::text[], {ratings}::numeric[], {votes}::bigint[]
                    ) AS seed(imdb_id, title, year, media_type, imdb_rating, imdb_votes)
                    ON CONFLICT (imdb_id) DO NOTHING
                    """, cancellationToken);
            }
            batch.Clear();
        }
    }
}