using System.Globalization;
using System.Text;
using MediaDock.Infrastructure.Metadata;
using Microsoft.VisualBasic.FileIO;
using MediaDock.Application.AwardImports;
using MediaDock.Application.Metadata;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.GoldenGlobes;

public sealed record GoldenGlobeImportSummary(
    int RowsRead,
    int RowsSkippedByYear,
    int RowsSkippedByType,
    int RowsSkippedWithoutTitle,
    int AwardsCreated,
    int NominationsCreated,
    int ImdbLinksPinned = 0);

internal sealed record GoldenGlobeRow(int Year, bool Winner, string Award, string Title, string NomineeType, string? ImdbId);

public sealed class GoldenGlobeDatasetImporter(MediaDockDbContext db)
{
    public async Task<GoldenGlobeImportSummary> ImportAsync(string path, int yearAfter = 1980, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Golden Globes dataset file was not found.", path);
        return await ImportAsync(await File.ReadAllBytesAsync(path, cancellationToken), yearAfter, cancellationToken);
    }

    public async Task<GoldenGlobeImportSummary> ImportAsync(byte[] content, int yearAfter = 1980, CancellationToken cancellationToken = default)
    {
        using var stream = new MemoryStream(content, writable: false);
        using var parser = new TextFieldParser(stream, Encoding.UTF8, true) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        parser.SetDelimiters(Encoding.UTF8.GetString(content).Split(['\r', '\n'], 2)[0].Count(c => c == '\t') > Encoding.UTF8.GetString(content).Split(['\r', '\n'], 2)[0].Count(c => c == ',') ? "\t" : ",");
        var rawHeaders = parser.ReadFields() ?? throw new InvalidDataException("Golden Globes dataset has no header row.");
        var headers = rawHeaders.Select(x => x.Trim().TrimStart('\uFEFF')).ToArray();
        var indexes = headers.Select((x, i) => (x, i)).ToDictionary(x => x.x, x => x.i, StringComparer.OrdinalIgnoreCase);
        var hasImdbIdColumn = indexes.TryGetValue("imdb_id", out var imdbIdIndex);
        var hasIdColumn = !hasImdbIdColumn && indexes.TryGetValue("id", out imdbIdIndex);
        foreach (var required in new[] { "nominee_type", "year", "winner", "award", "title" })
            if (!indexes.ContainsKey(required)) throw new InvalidDataException($"Golden Globes dataset is missing required column: {required}.");

        var rows = new List<GoldenGlobeRow>(); var read = 0; var skippedYear = 0; var skippedType = 0; var skippedTitle = 0;
        while (!parser.EndOfData)
        {
            cancellationToken.ThrowIfCancellationRequested(); var fields = parser.ReadFields(); if (fields is null) continue; read++;
            if (fields.Length != headers.Length) throw new InvalidDataException($"Golden Globes dataset row {parser.LineNumber} has an invalid field count.");
            string Field(string name) => fields[indexes[name]].Trim();
            if (!int.TryParse(Field("year"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var year) || year <= yearAfter) { skippedYear++; continue; }
            var type = Field("nominee_type").ToLowerInvariant();
            if (type is not ("tv-show" or "film" or "movie" or "series")) { skippedType++; continue; }
            var title = Field("title"); if (string.IsNullOrWhiteSpace(title)) { skippedTitle++; continue; }
            var nomineeType = type is "tv-show" or "series" ? "series" : "movie";
            var rawImdbId = hasImdbIdColumn || hasIdColumn ? fields[imdbIdIndex].Trim() : string.Empty;
            var normalizedImdbId = ImdbIdNormalizer.Normalize(rawImdbId);
            if (hasImdbIdColumn && rawImdbId.Length > 0 && !ImdbIdNormalizer.IsValid(normalizedImdbId))
                throw new InvalidDataException($"Golden Globes dataset row {parser.LineNumber} has an invalid IMDb ID.");
            var imdbId = ImdbIdNormalizer.IsValid(normalizedImdbId) ? normalizedImdbId : null;
            rows.Add(new(year, ParseBool(Field("winner")), Field("award"), title, nomineeType, imdbId));
        }

        var importedImdbIds = new Dictionary<(string Title, int Year, string NomineeType), string>();
        foreach (var row in rows.Where(row => row.ImdbId is not null))
        {
            var identity = (row.Title, row.Year, row.NomineeType);
            if (importedImdbIds.TryGetValue(identity, out var existingImdbId)
                && !string.Equals(existingImdbId, row.ImdbId, StringComparison.Ordinal))
                throw new InvalidDataException($"Golden Globes title group '{row.Title}' in {row.Year} has conflicting IMDb IDs.");
            importedImdbIds[identity] = row.ImdbId!;
        }

        var importGroupIdentities = rows
            .Select(row => (row.Title, row.Year, row.NomineeType))
            .Distinct()
            .ToArray();
        var groupTitles = rows.Select(x => x.Title).Distinct(StringComparer.Ordinal).ToArray();
        var groupTypes = rows.Select(x => x.NomineeType).Distinct(StringComparer.Ordinal).ToArray();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await AwardLegacyTransfer.LockForLegacyImportAsync(db, cancellationToken);
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE golden_globe_awards, golden_globe_titles, golden_globe_nominations IN SHARE ROW EXCLUSIVE MODE;
            """, cancellationToken);
        var nominationGroups = rows.GroupBy(row => (row.Year, row.Award, row.Title)).ToArray();
        var keys = nominationGroups.SelectMany(group => new[] { Key(group.First(), true), Key(group.First(), false) })
            .Distinct(StringComparer.Ordinal).ToArray();
        var existing = await db.GoldenGlobeNominations.Where(item => keys.Contains(item.ImportKey))
            .Include(item => item.GoldenGlobeTitle)
            .ToDictionaryAsync(item => item.ImportKey, StringComparer.Ordinal, cancellationToken);
        foreach (var group in nominationGroups)
        {
            var first = group.First();
            if (group.Any(row => row.Winner != first.Winner) || existing.ContainsKey(Key(first, !first.Winner))
                || existing.TryGetValue(Key(first, first.Winner), out var prior) && prior.Winner != first.Winner)
                throw new InvalidDataException($"Golden Globes nomination '{first.Award}' / '{first.Title}' in {first.Year} has conflicting outcomes; review is required.");
        }
        var existingManualLinks = await db.GoldenGlobeTitles.AsNoTracking()
            .Where(group => groupTitles.Contains(group.Title)
                && groupTypes.Contains(group.NomineeType)
                && group.IsImdbIdManual
                && group.ImdbId != null)
            .Select(group => new { group.Title, group.NomineeType, group.ImdbId })
            .ToListAsync(cancellationToken);
        var manualIdsByTitleAndType = existingManualLinks
            .Select(link => new
            {
                link.Title,
                link.NomineeType,
                ImdbId = ImdbIdNormalizer.Normalize(link.ImdbId)
            })
            .Where(link => ImdbIdNormalizer.IsValid(link.ImdbId))
            .GroupBy(link => (link.Title, link.NomineeType))
            .ToDictionary(
                group => group.Key,
                group => group.Select(link => link.ImdbId!).Distinct(StringComparer.Ordinal).ToArray());

        foreach (var identity in importGroupIdentities)
        {
            if (!importedImdbIds.ContainsKey(identity)
                && manualIdsByTitleAndType.TryGetValue((identity.Title, identity.NomineeType), out var manualIds)
                && manualIds.Length == 1)
                importedImdbIds.Add(identity, manualIds[0]);
        }

        await ImdbTitleMetadataMapper.EnsureAsync(
            db, importedImdbIds.Values, DateTimeOffset.UtcNow, cancellationToken);
        var awardNames = rows.Select(x => x.Award).Distinct(StringComparer.Ordinal).ToArray();
        var awards = await db.GoldenGlobeAwards.Where(x => awardNames.Contains(x.Name)).ToDictionaryAsync(x => x.Name, StringComparer.Ordinal, cancellationToken);
        var categoryAliases = await db.AwardCategoryAliases
            .AsNoTracking()
            .Where(alias => alias.AwardSource == "golden_globes")
            .ToDictionaryAsync(alias => alias.RawName, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var groupYears = rows.Select(x => x.Year).Distinct().ToArray();
        var groups = await db.GoldenGlobeTitles
            .Where(x => groupTitles.Contains(x.Title) && groupYears.Contains(x.Year) && groupTypes.Contains(x.NomineeType))
            .ToDictionaryAsync(x => (x.Title, x.Year, x.NomineeType), cancellationToken);
        foreach (var nomination in existing.Values)
        {
            if (nomination.GoldenGlobeTitle is { } title)
                groups.TryAdd((title.Title, title.Year, title.NomineeType), title);
        }

        var pinnedGroups = new HashSet<(string Title, int Year, string NomineeType)>();
        foreach (var (identity, imdbId) in importedImdbIds)
        {
            if (groups.TryGetValue(identity, out var group)
                && group.ImdbId is { } existingImdbId
                && !string.Equals(ImdbIdNormalizer.Normalize(existingImdbId), imdbId, StringComparison.Ordinal))
                throw new InvalidDataException($"Golden Globes title group '{identity.Title}' in {identity.Year} already has a different IMDb ID.");
        }

        void PinImportedImdbId(GoldenGlobeTitle group, string imdbId)
        {
            if (group.IsImdbIdManual
                && string.Equals(ImdbIdNormalizer.Normalize(group.ImdbId), imdbId, StringComparison.Ordinal))
                return;

            group.ImdbId = imdbId;
            group.IsImdbIdManual = true;
            group.ImdbIdVersion = checked(group.ImdbIdVersion + 1);
            group.EnrichmentStatus = "pending";
            group.EnrichmentAttemptCount = 0;
            group.LastEnrichmentAttemptAt = null;
            group.NextEnrichmentAttemptAt = null;
            group.LastEnrichmentError = null;
            pinnedGroups.Add((group.Title, group.Year, group.NomineeType));
        }

        GoldenGlobeTitle GetGroup(GoldenGlobeRow row, int initialVersion = 0)
        {
            var identity = (row.Title, row.Year, row.NomineeType);
            if (!groups.TryGetValue(identity, out var group))
            {
                group = new GoldenGlobeTitle
                {
                    Title = row.Title,
                    Year = row.Year,
                    NomineeType = row.NomineeType,
                    ImdbIdVersion = initialVersion
                };
                db.GoldenGlobeTitles.Add(group);
                groups.Add(identity, group);
            }

            if (importedImdbIds.TryGetValue(identity, out var imdbId))
                PinImportedImdbId(group, imdbId);
            return group;
        }

        foreach (var (identity, imdbId) in importedImdbIds)
        {
            if (groups.TryGetValue(identity, out var group))
                PinImportedImdbId(group, imdbId);
        }

        var seenKeys = new HashSet<string>(existing.Keys, StringComparer.Ordinal);
        var displacedGroups = new HashSet<GoldenGlobeTitle>();
        var awardsCreated = 0; var nominationsCreated = 0;
        foreach (var row in rows)
        {
            var categoryKey = categoryAliases.TryGetValue(row.Award, out var categoryAlias)
                ? categoryAlias.CategoryKey
                : "award_other";
            if (!awards.TryGetValue(row.Award, out var award))
            {
                award = new GoldenGlobeAward { Name = row.Award, CategoryKey = categoryKey };
                db.GoldenGlobeAwards.Add(award);
                awards.Add(row.Award, award);
                awardsCreated++;
            }
            else if (award.CategoryKey != categoryKey)
            {
                award.CategoryKey = categoryKey;
            }

            var key = Key(row, row.Winner);
            if (!seenKeys.Add(key))
            {
                if (existing.TryGetValue(key, out var existingNomination)
                    && existingNomination.GoldenGlobeTitle is { } currentGroup
                    && currentGroup.NomineeType != row.NomineeType)
                {
                    var hasVerifiedAutomaticLink = !currentGroup.IsImdbIdManual
                        && currentGroup.EnrichmentStatus == "enriched"
                        && ImdbIdNormalizer.IsValid(currentGroup.ImdbId);
                    if (!hasVerifiedAutomaticLink)
                    {
                        existingNomination.GoldenGlobeTitle = GetGroup(row, checked(currentGroup.ImdbIdVersion + 1));
                        displacedGroups.Add(currentGroup);
                    }
                }

                continue;
            }

            db.GoldenGlobeNominations.Add(new GoldenGlobeNomination
            {
                ImportKey = key,
                Winner = row.Winner,
                Award = award,
                GoldenGlobeTitle = GetGroup(row)
            });
            nominationsCreated++;
        }
        // Keep the import responsive and avoid one very large EF change-detection pass.
        // Awards are shared tracked entities, so only nominations are flushed in batches.
        var pending = 0;
        foreach (var nomination in db.ChangeTracker.Entries<GoldenGlobeNomination>().Where(x => x.State == EntityState.Added).ToArray())
        {
            pending++;
            if (pending % 500 == 0)
            {
                await db.SaveChangesAsync(cancellationToken);
                foreach (var entry in db.ChangeTracker.Entries<GoldenGlobeNomination>().Where(x => x.State == EntityState.Unchanged).ToArray())
                    entry.State = EntityState.Detached;
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var group in displacedGroups)
        {
            if (!await db.GoldenGlobeNominations.AnyAsync(x => x.GoldenGlobeTitleId == group.Id, cancellationToken))
                db.GoldenGlobeTitles.Remove(group);
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(read, skippedYear, skippedType, skippedTitle, awardsCreated, nominationsCreated, pinnedGroups.Count);
    }

    private static string Key(GoldenGlobeRow row, bool winner) => GlobeLegacyRow.ImportKeyFor(row.Year, winner, row.Award, row.Title);
    private static bool ParseBool(string value) => value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value == "1";
}
