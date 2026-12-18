using System.Globalization;
using System.Text;
using MediaDock.Application.Recommendations;

namespace MediaDock.Application.AwardImports;

public sealed record LegacyGlobeAward(long Id, string RawName, string CategoryKey);
public sealed record AwardCategorySeed(AwardCategory Category, bool Participates, string? WeightKey);
public sealed record GlobeAwardCategoryBinding(long AwardId, AwardCategory Category);
public sealed record AwardMigrationCategoryPlan(
    IReadOnlyList<AwardCategorySeed> Categories,
    IReadOnlyList<GlobeAwardCategoryBinding> GlobeAwards,
    IReadOnlyList<CategoryAlias> Aliases);
public sealed record AwardMigrationNomination(AwardContest Contest, AwardLegacyRow Owner, IReadOnlyList<string> LookupKeys);
public sealed record AwardMigrationPlan(AwardMigrationCategoryPlan Categories, IReadOnlyList<AwardMigrationNomination> Nominations);

public static class AwardMigrationPreflight
{
    public static AwardMigrationPlan PrepareTransfer(
        IReadOnlyCollection<LegacyGlobeAward> awards,
        IReadOnlyCollection<CategoryAlias> legacyAliases,
        IReadOnlyCollection<AwardLegacyRow> nominations,
        IReadOnlyCollection<MovieRecommendationAwardWeight> weights)
    {
        var categories = Prepare(awards, legacyAliases, nominations, weights);
        var globeCategories = categories.GlobeAwards.ToDictionary(binding => binding.AwardId, binding => binding.Category);
        var anchors = nominations.Select(row =>
        {
            var contest = row switch
            {
                OscarLegacyRow { Ceremony: > 0 } oscar => new AwardContest(
                    new(row.Source, "legacy-csv", oscar.Ceremony.ToString(CultureInfo.InvariantCulture), null, oscar.Ceremony),
                    new(row.Source, oscar.CanonicalCategory)),
                GlobeLegacyRow { Year: > 0 } globe => new AwardContest(
                    new(row.Source, "legacy-csv", globe.Year.ToString(CultureInfo.InvariantCulture), globe.Year, null),
                    globeCategories[globe.AwardId]),
                _ => throw new InvalidOperationException("Invalid legacy ceremony identity.")
            };
            if (!row.Supports(contest))
                throw new InvalidOperationException("Legacy nomination does not belong to its migration contest.");
            return new AwardMigrationNomination(contest, row, row.Aliases().Distinct(StringComparer.Ordinal).ToArray());
        }).ToArray();
        return new(categories, anchors);
    }

    public static AwardMigrationCategoryPlan Prepare(
        IReadOnlyCollection<LegacyGlobeAward> awards,
        IReadOnlyCollection<CategoryAlias> legacyAliases,
        IReadOnlyCollection<AwardLegacyRow> nominations,
        IReadOnlyCollection<MovieRecommendationAwardWeight> weights)
    {
        var awardsById = awards.ToDictionary(award => award.Id);
        if (awards.Any(award => award.Id <= 0 || string.IsNullOrWhiteSpace(award.RawName)
            || string.IsNullOrWhiteSpace(award.CategoryKey))
            || awards.Select(award => award.RawName).Distinct(StringComparer.Ordinal).Count() != awards.Count)
            throw new InvalidOperationException("Invalid or duplicated legacy Globe award.");

        if (legacyAliases.Any(alias => alias.Adapter != "legacy" || alias.VerifiedId != null
            || alias.From != null || alias.Through != null))
            throw new InvalidOperationException("Legacy aliases must be unscoped original mappings.");
        var aliases = legacyAliases.Concat(AwardCategories.ApprovedAliases()).ToArray();
        var resolver = new AwardCategories(aliases);
        static string Normalized(string value) => new(value.Normalize(NormalizationForm.FormKC)
            .ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        if (aliases.GroupBy(alias => (alias.Target.Source, alias.Adapter, Raw: Normalized(alias.Raw)))
            .Any(group => group.Select(alias => alias.Target).Distinct().Count() > 1))
            throw new InvalidOperationException("Normalized category alias collision requires review.");
        var participation = new AwardParticipation(weights);
        var registry = new AwardNominationRegistry(nominations);
        foreach (var row in nominations)
        {
            if (row is not (OscarLegacyRow or GlobeLegacyRow) || row.Id <= 0
                || string.IsNullOrWhiteSpace(row.ImportKey) || registry.FindLegacy(row.Source, row.ImportKey) != row)
                throw new InvalidOperationException("Legacy nomination identity is ambiguous.");
        }

        var globeRows = nominations.OfType<GlobeLegacyRow>().ToArray();
        var bindings = new List<GlobeAwardCategoryBinding>();
        foreach (var award in awards)
        {
            var actualRows = globeRows.Where(row => row.AwardId == award.Id).ToArray();
            if (actualRows.Any(row => row.Award != award.RawName || row.CategoryKey != award.CategoryKey))
                throw new InvalidOperationException("Legacy Globe nomination and award disagree.");
            var target = resolver.Resolve("golden_globes", "legacy", 2026, award.RawName);
            if (target == null || award.CategoryKey != "award_other" && award.CategoryKey != target.Key)
                throw new InvalidOperationException("Legacy Globe category requires review.");
            if (award.CategoryKey == "award_other" && (actualRows.Length != 0
                || weights.Any(weight => weight.AwardSource == "golden_globes" && weight.CategoryKey == "award_other" && weight.IsOverride)))
                throw new InvalidOperationException("Legacy fallback category has facts or customized points.");
            bindings.Add(new(award.Id, target));
        }
        if (globeRows.Any(row => !awardsById.ContainsKey(row.AwardId)))
            throw new InvalidOperationException("Legacy Globe nomination has no award.");

        var oscarRows = nominations.OfType<OscarLegacyRow>().ToArray();
        foreach (var row in oscarRows)
        {
            var approved = resolver.Resolve("oscar", "legacy", row.Ceremony, row.Category);
            if (approved != null && approved.Key != row.CanonicalCategory)
                throw new InvalidOperationException("Legacy Oscar label conflicts with its canonical category.");
        }
        var factCategories = oscarRows.Select(row => new AwardCategory(row.Source, row.CanonicalCategory))
            .Concat(globeRows.Select(row => bindings.Single(binding => binding.AwardId == row.AwardId).Category));
        participation.ValidateLegacyFacts(factCategories);

        var weightKeys = weights.Select(weight => (weight.AwardSource, weight.CategoryKey)).ToHashSet();
        if (weights.Any(weight => weight.AwardSource == "oscar"
            && weight.CategoryKey is "WRITING (ADAPTED SCREENPLAY)" or "WRITING (ORIGINAL SCREENPLAY)"
            && (weight.IsOverride || weight.WinPoints != 3m || weight.NominationPoints != 1m)))
            throw new InvalidOperationException("Legacy WRITING weight values require review.");
        var seeds = participation.Categories.Select(category =>
        {
            var (_, key) = AwardParticipation.StorageKey(category);
            return new AwardCategorySeed(category, participation.Participates(category),
                weightKeys.Contains((category.Source, key)) ? key : null);
        }).ToArray();
        if (oscarRows.Any(row => row.CanonicalCategory == "WRITING (Adapted Screenplay)")
            && !weightKeys.Contains(("oscar", "WRITING (ADAPTED SCREENPLAY)"))
            || oscarRows.Any(row => row.CanonicalCategory == "WRITING (Original Screenplay)")
            && !weightKeys.Contains(("oscar", "WRITING (ORIGINAL SCREENPLAY)")))
            throw new InvalidOperationException("Legacy WRITING weight binding is missing.");
        return new(seeds, bindings, aliases);
    }
}