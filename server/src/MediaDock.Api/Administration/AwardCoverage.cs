using System.Text.Json;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Api.Administration;

internal sealed record AwardCoverage(string Status, string[] MissingCategories, int MissingNominations, int DatabaseOnly, int Unlinked)
{
    internal static async Task<Dictionary<(string, string, string), AwardCoverage>> LoadAsync(MediaDockDbContext db, CancellationToken token)
    {
        var result = new Dictionary<(string, string, string), AwardCoverage>();
        var latest = await db.AwardCaptures.AsNoTracking().GroupBy(row => row.EditionId)
            .Select(group => group.OrderByDescending(row => row.CapturedAt).ThenByDescending(row => row.Id).First()).ToListAsync(token);
        var ids = latest.Select(row => row.Id).ToArray();
        var editions = await db.AwardEditions.AsNoTracking().ToDictionaryAsync(row => row.Id, token);
        var links = await db.AwardEditionEquivalences.AsNoTracking().ToListAsync(token);
        var sections = await db.AwardSectionObservations.AsNoTracking().Where(row => ids.Contains(row.CaptureId)).ToListAsync(token);
        var facts = await db.AwardNominations.AsNoTracking().Select(row => new { row.Id, row.EditionId, row.CategoryId, row.Outcome,
            Unlinked = db.AwardNominationWorks.Any(work => work.NominationId == row.Id && work.OscarMovieId == null && work.GoldenGlobeTitleId == null) }).ToListAsync(token);
        var aliases = await db.AwardCategoryAliasRevisions.AsNoTracking().Where(row => row.Adapter == "imdb-event-v1").ToListAsync(token);
        var reviewed = await db.AwardNominationRevisions.AsNoTracking().Where(row => row.Evidence.StartsWith("{")).Select(row => new { row.NominationId, row.Evidence }).ToListAsync(token);
        var cards = await (from card in db.AwardCardObservations join section in db.AwardSectionObservations on card.SectionId equals section.Id
            where ids.Contains(section.CaptureId) select new { section.CaptureId, card.NominationId }).ToListAsync(token);
        foreach (var capture in latest)
        {
            var edition = editions[capture.EditionId];
            var year = edition.CeremonyYear;
            var link = links.Find(row => row.LegacyEditionId == edition.Id);
            if (year == null && int.TryParse(link?.CaptureEditionId.Split('/')[0], out var verifiedYear)) year = verifiedYear;
            var stored = facts.Where(row => row.EditionId == edition.Id).ToArray();
            var observed = sections.Where(row => row.CaptureId == capture.Id).ToArray();
            var missing = new HashSet<string>();
            foreach (var section in observed)
            {
                var alias = aliases.Find(row => row.Source == edition.Source && row.RawName == section.RawLabel &&
                    row.FromEdition == year && row.ThroughEdition == year);
                if (alias == null || !stored.Any(row => row.CategoryId == alias.CategoryId)) missing.Add(section.RawLabel);
            }
            using var diagnostics = JsonDocument.Parse(capture.Diagnostics);
            if (diagnostics.RootElement.ValueKind == JsonValueKind.Object && diagnostics.RootElement.TryGetProperty("Diagnostics", out var messages))
                foreach (var message in messages.EnumerateArray())
                    if (message.GetProperty("Code").GetString() == "navigation-only-category" && message.GetProperty("CategoryLabel").GetString() is string label)
                        missing.Add(label);
            var linked = cards.Where(card => card.CaptureId == capture.Id && card.NominationId.HasValue).Select(card => card.NominationId!.Value).ToHashSet();
            linked.UnionWith(reviewed.Where(row => row.Evidence.Contains(capture.InputSha256, StringComparison.Ordinal)).Select(row => row.NominationId));
            var matched = stored.Count(row => linked.Contains(row.Id));
            var missingCount = Math.Max(0, observed.Sum(row => row.RawCardCount) - matched);
            var unlinked = stored.Count(row => row.Unlinked);
            var status = capture.Completeness != "complete" || observed.Any(row => row.State != "complete") ? "incomplete" :
                missing.Count > 0 ? "missing categories" : missingCount > 0 ? "missing nominations" :
                stored.Length != matched || unlinked > 0 ? "unresolved" : stored.Any(row => row.Outcome is "pending" or "unknown") ||
                observed.Any(row => row.ResultStatus != "final") ? "pending results" : "reconciled";
            result[(edition.Source, edition.EventId, edition.EditionId)] = new(status, missing.ToArray(), missingCount, stored.Length - matched, unlinked);
        }
        return result;
    }
}