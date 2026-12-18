using System.Collections.Immutable;
using System.Text.Json;

namespace MediaDock.Application.AwardImports;

public sealed record AwardEdition(string Source, string EventId, string EditionId, int? CeremonyYear, int? CeremonyNumber);
public sealed record AwardContest(AwardEdition Edition, AwardCategory Category);
public sealed record AwardWork(string Label, long? VerifiedSourceTitleId, int? FilmYear, string? Episode = null);
public sealed record AwardNominee(string Kind, string Name, string? SourceId, string Role);
public sealed record AwardCredit(string Name, string? SourceId, string Role);
public sealed record AwardEntry(ImmutableArray<AwardWork> Works, ImmutableArray<AwardNominee> Nominees,
    ImmutableArray<AwardCredit> Credits, string? Detail, bool IdentityComplete)
{
    internal bool Contradicts(AwardEntry other)
    {
        var titles = Works.Select(work => work.VerifiedSourceTitleId).OfType<long>().ToHashSet();
        var otherTitles = other.Works.Select(work => work.VerifiedSourceTitleId).OfType<long>().ToHashSet();
        var people = Nominees.Select(person => person.SourceId).OfType<string>().ToHashSet();
        var otherPeople = other.Nominees.Select(person => person.SourceId).OfType<string>().ToHashSet();
        return titles.Count > 0 && otherTitles.Count > 0 && !titles.SetEquals(otherTitles)
            || people.Count > 0 && otherPeople.Count > 0 && !people.SetEquals(otherPeople)
            || !string.IsNullOrWhiteSpace(Detail) && !string.IsNullOrWhiteSpace(other.Detail) && Detail != other.Detail;
    }

    internal string? Tuple()
    {
        if (!IdentityComplete || Works.IsEmpty && Nominees.IsEmpty
            || Works.Any(work => work.VerifiedSourceTitleId is null or <= 0)
            || Nominees.Any(nominee => string.IsNullOrWhiteSpace(nominee.SourceId)
                || string.IsNullOrWhiteSpace(nominee.Kind) || string.IsNullOrWhiteSpace(nominee.Role))
            || Credits.Any(credit => string.IsNullOrWhiteSpace(credit.SourceId) || string.IsNullOrWhiteSpace(credit.Role)))
            return null;

        return JsonSerializer.Serialize(new
        {
            Version = 1,
            Works = Works.Select(work => new { work.VerifiedSourceTitleId, work.Episode })
                .OrderBy(work => work.VerifiedSourceTitleId).ThenBy(work => work.Episode, StringComparer.Ordinal),
            Nominees = Nominees.Select(nominee => new { nominee.Kind, nominee.SourceId, nominee.Role })
                .OrderBy(nominee => nominee.Kind, StringComparer.Ordinal).ThenBy(nominee => nominee.SourceId, StringComparer.Ordinal)
                .ThenBy(nominee => nominee.Role, StringComparer.Ordinal),
            Credits = Credits.Select(credit => new { credit.SourceId, credit.Role }),
            Detail
        });
    }
}

public sealed record AwardAudit(string Actor, string Evidence);
public sealed record AwardFact(Guid Id, AwardContest Contest, AwardEntry Entry, string? ExternalId, AwardOutcome Outcome,
    AwardLegacyRow? Owner = null);
public sealed record AwardTitleProjection(Guid NominationId, AwardContest Contest, long SourceTitleId, AwardOutcome Outcome);
public sealed record AwardRevision(AwardFact? Before, AwardFact After, AwardAudit Audit);

public sealed class AwardNominationRegistry
{
    private readonly Dictionary<Guid, AwardFact> facts = [];
    private readonly Dictionary<(string Source, string Id), Guid> external = [];
    private readonly Dictionary<(AwardContest Contest, string Tuple), Guid> tuples = [];
    private readonly List<AwardRevision> revisions = [];
    private readonly Dictionary<(string Table, long Id), AwardLegacyRow> rows;
    private readonly ILookup<(string Source, string Key), AwardLegacyRow> aliases;
    private readonly Dictionary<(string Table, long Id), Guid> owners = [];
    private readonly Dictionary<(string Source, string Event, string Edition), AwardEdition> editions = [];

    public AwardNominationRegistry(IEnumerable<AwardLegacyRow>? legacy = null)
    {
        rows = (legacy ?? []).ToDictionary(row => (row.Table, row.Id));
        aliases = rows.Values.SelectMany(row => row.Aliases().Distinct().Select(key => (row, key)))
            .ToLookup(pair => (pair.row.Source, pair.key), pair => pair.row);
    }

    public IReadOnlyCollection<AwardFact> History => facts.Values;
    public IReadOnlyList<AwardRevision> Revisions => revisions.AsReadOnly();
    public IReadOnlyCollection<AwardLegacyRow> LegacyRows => rows.Values;
    public IEnumerable<AwardTitleProjection> TitleProjections => facts.Values.SelectMany(fact =>
        fact.Entry.Works.Select(work => work.VerifiedSourceTitleId).OfType<long>().Where(id => id > 0).Distinct()
            .Select(id => new AwardTitleProjection(fact.Id, fact.Contest, id, fact.Outcome)));

    public AwardLegacyRow? FindLegacy(string source, string key)
    {
        var matches = aliases[(source, key)].ToArray();
        return matches.Length == 1 && matches[0].Aliases().All(alias => aliases[(source, alias)].Count() == 1)
            ? matches[0] : null;
    }

    public AwardFact? Project(Guid id, AwardLegacyRow row, AwardAudit audit)
    {
        if (!facts.TryGetValue(id, out var fact) || FindLegacy(row.Source, row.ImportKey) != row) return null;
        return Resolve(fact.Contest, fact.Entry, fact.ExternalId, fact.Outcome, audit, id, legacyKey: row.ImportKey);
    }

    public AwardFact? Resolve(AwardContest contest, AwardEntry entry, string? externalId, AwardOutcome outcome,
        AwardAudit audit, Guid? reviewedEquivalent = null, bool reviewedCorrection = false, string? legacyKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(audit.Actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(audit.Evidence);
        var edition = contest.Edition;
        var editionKey = (edition.Source, edition.EventId, edition.EditionId);
        if (edition.Source != contest.Category.Source || string.IsNullOrWhiteSpace(edition.EventId)
            || string.IsNullOrWhiteSpace(edition.EditionId) || externalId != null && string.IsNullOrWhiteSpace(externalId)
            || editions.TryGetValue(editionKey, out var prior) && prior != edition)
            return null;

        var tuple = entry.Tuple();
        var candidates = new HashSet<Guid>();
        if (externalId != null && external.TryGetValue((edition.Source, externalId), out var durable)) candidates.Add(durable);
        if (reviewedEquivalent is Guid equivalent) candidates.Add(equivalent);
        AwardLegacyRow? legacy = null;
        if (legacyKey != null)
        {
            legacy = FindLegacy(edition.Source, legacyKey);
            if (legacy == null || !legacy.Supports(contest) || legacy.TitleId is not > 0
                || !entry.Works.Any(work => work.VerifiedSourceTitleId == legacy.TitleId)) return null;
            if (owners.TryGetValue((legacy.Table, legacy.Id), out var owner)) candidates.Add(owner);
            if (legacy.Winner && outcome == AwardOutcome.NotWon || !legacy.Winner && outcome == AwardOutcome.Won) return null;
            if (legacy.Winner) outcome = AwardOutcome.Won;
        }
        if (tuple != null && tuples.TryGetValue((contest, tuple), out var match)) candidates.Add(match);
        if (candidates.Count > 1) return null;

        AwardFact? before = null;
        if (candidates.Count == 1)
        {
            if (!facts.TryGetValue(candidates.Single(), out before) || before.Contest != contest
                || legacy != null && before.Owner != null && before.Owner != legacy
                || externalId != null && before.ExternalId != null && externalId != before.ExternalId
                || before.Entry.Contradicts(entry)
                || tuple != null && before.Entry.Tuple() is string previous && tuple != previous)
                return null;
            if (before.Outcome is AwardOutcome.Won or AwardOutcome.NotWon)
            {
                if (outcome is AwardOutcome.Unknown or AwardOutcome.Pending) outcome = before.Outcome;
                if (before.Outcome != outcome && !reviewedCorrection) return null;
            }
            else if (outcome == AwardOutcome.Unknown) outcome = before.Outcome;
            if ((legacy ?? before.Owner) is { } authoritative && (outcome == AwardOutcome.Won) != authoritative.Winner) return null;
        }
        else
        {
            if (tuple == null && externalId == null && legacy == null) return null;
            if (facts.Values.Any(fact => fact.Contest == contest && (externalId == null || fact.ExternalId == null)
                && (tuple == null || fact.Entry.Tuple() == null) && !fact.Entry.Contradicts(entry))) return null;
        }

        var after = new AwardFact(before?.Id ?? Guid.NewGuid(), contest,
            before == null || before.Entry.Tuple() == null && tuple != null ? entry : before.Entry,
            externalId ?? before?.ExternalId, outcome, legacy ?? before?.Owner);
        if (before == after) return before;
        editions[editionKey] = edition;
        facts[after.Id] = after;
        if (legacy != null) owners[(legacy.Table, legacy.Id)] = after.Id;
        if (externalId != null) external[(edition.Source, externalId)] = after.Id;
        if (tuple != null) tuples[(contest, tuple)] = after.Id;
        revisions.Add(new(before, after, audit));
        return after;
    }
}