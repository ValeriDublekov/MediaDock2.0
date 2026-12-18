using MediaDock.Application.AwardImports;
using MediaDock.Application.Recommendations;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Persistence;

public static class AwardLegacyTransfer
{
    internal static async Task LockForLegacyImportAsync(MediaDockDbContext context, CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlRawAsync("LOCK TABLE award_categories IN SHARE MODE", cancellationToken);
        if (await context.AwardCategories.AnyAsync(cancellationToken))
            throw new InvalidDataException("Legacy award CSV import is disabled after the award archive transfer.");
    }

    public static async Task<int> PopulateEmptyArchiveAsync(DbContextOptions<MediaDockDbContext> options,
        AwardAudit audit, DateTimeOffset recordedAt, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(audit.Actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(audit.Evidence);
        await using var context = new MediaDockDbContext(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""
            LOCK TABLE award_categories, award_editions, award_nominations IN SHARE ROW EXCLUSIVE MODE;
            LOCK TABLE award_category_aliases, recommendation_award_weights, oscar_movies, oscar_nominations,
                golden_globe_awards, golden_globe_titles, golden_globe_nominations IN SHARE MODE;
            """, cancellationToken);
        if (await context.AwardCategories.AnyAsync(cancellationToken) || await context.AwardEditions.AnyAsync(cancellationToken))
            throw new InvalidOperationException("Legacy transfer requires an empty award archive.");

        var awards = await context.GoldenGlobeAwards.Select(award => new LegacyGlobeAward(award.Id, award.Name, award.CategoryKey))
            .ToArrayAsync(cancellationToken);
        var aliases = await context.AwardCategoryAliases.Select(alias => new CategoryAlias(
            new AwardCategory(alias.AwardSource, alias.CategoryKey), "legacy", alias.RawName, "original legacy mapping", null, null, null))
            .ToArrayAsync(cancellationToken);
        var storedWeights = await context.RecommendationAwardWeights.AsNoTracking().ToArrayAsync(cancellationToken);
        var weights = storedWeights.Select(weight => new MovieRecommendationAwardWeight(weight.AwardSource,
            weight.CategoryKey, weight.WinPoints, weight.NominationPoints, weight.IsOverride)).ToArray();
        var oscarRows = await context.OscarNominations.Select(row => new OscarLegacyRow(row.Id, row.ImportKey, row.OscarMovieId,
            row.IsWinner, row.Ceremony, row.Class, row.Category, row.CanonicalCategory, row.Name, row.Nominees, row.NomineeIds,
            row.Detail, row.OscarMovie == null ? "" : row.OscarMovie.StableKey, row.OscarMovie == null ? "" : row.OscarMovie.FilmTitle,
            row.OscarMovie == null ? 0 : row.OscarMovie.FilmYear, row.OscarMovie == null ? null : row.OscarMovie.ImdbId))
            .ToArrayAsync(cancellationToken);
        var globeRows = await context.GoldenGlobeNominations.Select(row => new GlobeLegacyRow(row.Id, row.ImportKey,
            row.GoldenGlobeTitleId, row.Winner, row.AwardId, row.Award.Name, row.Award.CategoryKey,
            row.GoldenGlobeTitle == null ? "" : row.GoldenGlobeTitle.Title, row.GoldenGlobeTitle == null ? 0 : row.GoldenGlobeTitle.Year,
            row.GoldenGlobeTitle == null ? "" : row.GoldenGlobeTitle.NomineeType)).ToArrayAsync(cancellationToken);
        var plan = AwardMigrationPreflight.PrepareTransfer(awards, aliases, [.. oscarRows, .. globeRows], weights);

        var categories = plan.Categories.Categories.ToDictionary(seed => seed.Category, seed => new AwardCategoryDefinition
        {
            Source = seed.Category.Source, StableKey = seed.Category.Key
        });
        var editions = plan.Nominations.Select(item => item.Contest.Edition).Distinct().ToDictionary(edition => edition,
            edition => new AwardEditionEntity { Source = edition.Source, EventId = edition.EventId, EditionId = edition.EditionId,
                CeremonyYear = edition.CeremonyYear, CeremonyNumber = edition.CeremonyNumber });
        context.AwardCategories.AddRange(categories.Values);
        context.AwardEditions.AddRange(editions.Values);
        await context.SaveChangesAsync(cancellationToken);

        var weightIds = storedWeights.ToDictionary(weight => (weight.AwardSource, weight.CategoryKey), weight => weight.Id);
        foreach (var seed in plan.Categories.Categories)
        {
            var category = categories[seed.Category];
            context.AwardCategoryParticipation.Add(new() { CategoryId = category.Id, Enabled = seed.Participates });
            if (seed.WeightKey != null)
                context.AwardCategoryWeightBindings.Add(new() { CategoryId = category.Id, Source = category.Source,
                    WeightId = weightIds[(category.Source, seed.WeightKey)] });
        }
        context.AwardCategoryAliasRevisions.AddRange(plan.Categories.Aliases.Select(alias => new AwardCategoryAliasRevisionEntity
        {
            CategoryId = categories[alias.Target].Id, Source = alias.Target.Source, Adapter = alias.Adapter, RawName = alias.Raw,
            VerifiedId = alias.VerifiedId, FromEdition = alias.From, ThroughEdition = alias.Through,
            Decision = alias.Decision, RecordedAt = recordedAt
        }));
        var anchors = plan.Nominations.Select(item => (Plan: item, Entity: new AwardNominationEntity
        {
            Source = item.Owner.Source, CategoryId = categories[item.Contest.Category].Id, EditionId = editions[item.Contest.Edition].Id,
            OscarNominationId = item.Owner is OscarLegacyRow ? item.Owner.Id : null,
            GoldenGlobeNominationId = item.Owner is GlobeLegacyRow ? item.Owner.Id : null
        })).ToArray();
        context.AwardNominations.AddRange(anchors.Select(anchor => anchor.Entity));
        await context.SaveChangesAsync(cancellationToken);

        foreach (var (item, entity) in anchors)
        {
            context.AwardNominationAliases.AddRange(item.LookupKeys.Select(key => new AwardNominationAliasEntity
            {
                NominationId = entity.Id, Source = entity.Source, Namespace = "legacy-csv-v1", Key = key
            }));
            if (item.Owner.TitleId is > 0)
                context.AwardNominationWorks.Add(new() { NominationId = entity.Id, Source = entity.Source,
                    Label = item.Owner is OscarLegacyRow oscar ? oscar.FilmTitle : ((GlobeLegacyRow)item.Owner).Title,
                    FilmYear = item.Owner is OscarLegacyRow { FilmYear: > 0 } movie ? movie.FilmYear : null,
                    OscarMovieId = item.Owner is OscarLegacyRow ? item.Owner.TitleId : null,
                    GoldenGlobeTitleId = item.Owner is GlobeLegacyRow ? item.Owner.TitleId : null });
            context.AwardNominationRevisions.Add(new() { NominationId = entity.Id, Actor = audit.Actor,
                Evidence = audit.Evidence, RecordedAt = recordedAt,
                After = System.Text.Json.JsonSerializer.Serialize(new { item.Owner.Table, item.Owner.Id, item.Owner.ImportKey }) });
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return anchors.Length;
    }
}