using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaDock.Application.AwardImports;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Persistence;

public sealed record AwardReviewRequest(string Capture, Dictionary<string, string>? Mappings = null,
    string[]? Scope = null, string? Correction = null, bool ConfirmIdentities = false,
    string? EditionEvidence = null, Dictionary<string, long>? LegacyMatches = null);
public sealed record LegacyChoice(long Id, string Category, string Label, string? ImdbId, bool Winner);
public sealed record AwardChange(string Label, string Action, string? Before, string? After, long? Id,
    string? ImdbId = null, long? TitleId = null, int? LinkVersion = null);
public sealed record AwardSectionReview(string Label, string? Key, bool NewCategory, bool Selected,
    List<string> Conflicts, List<AwardChange> Changes)
{
    public int Added => Changes.Count(change => change.Action == "add");
    public int Updated => Changes.Count(change => change.Action == "update");
    public int Unchanged => Changes.Count(change => change.Action == "unchanged");
    public int DatabaseOnly => Changes.Count(change => change.Action == "database-only");
}
public sealed record AwardReview(string Source, string Edition, string Hash, string? Approval,
    List<AwardSectionReview> Sections, string[] Issues, string[] Keys, LegacyChoice[] Legacy)
{
    public int Added => Sections.Where(section => section.Selected).Sum(section => section.Added);
    public int Updated => Sections.Where(section => section.Selected).Sum(section => section.Updated);
    public int Unchanged => Sections.Where(section => section.Selected).Sum(section => section.Unchanged);
    public int DatabaseOnly => Sections.Sum(section => section.DatabaseOnly);
    public int NewCategories => Sections.Count(section => section.Selected && section.NewCategory);
    public int Conflicts => Issues.Length + Sections.Where(section => section.Selected).Sum(section => section.Conflicts.Count);
}

public sealed class AwardImportReview(MediaDockDbContext db)
{
    private const string Adapter = "imdb-event-v1";
    private static readonly byte[] ApprovalKey = RandomNumberGenerator.GetBytes(32);
    private static string Sign(object state) => Convert.ToHexStringLower(HMACSHA256.HashData(ApprovalKey, JsonSerializer.SerializeToUtf8Bytes(state)));
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public async Task<AwardReview> RunAsync(AwardReviewRequest request, string actor, string? approval, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrEmpty(request.Capture)) throw new JsonException();
        var input = AwardImportCaptureReader.ReadImdb(Encoding.UTF8.GetBytes(request.Capture));
        var source = input.Source == AwardSource.Oscars ? "oscar" : "golden_globes";
        var hash = Hash(request.Capture);
        var issues = new List<string>();
        var labels = input.Categories.Select(section => section.RawLabel).ToHashSet();
        if (labels.Count == 0 || request.Scope is { Length: 0 } || request.Scope?.Any(label => !labels.Contains(label)) == true ||
            request.Mappings?.Keys.Any(label => !labels.Contains(label)) == true || input.ParserVersion.Length > 128)
            throw new JsonException();
        if (input.Completeness != AwardCaptureCompleteness.Complete && request.Scope == null) issues.Add("Choose complete sections explicitly.");
        if (!request.ConfirmIdentities) issues.Add("Review and confirm nomination identities.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (approval != null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({Adapter}), hashtext({source}))", token);
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE oscar_movies, golden_globe_titles IN SHARE MODE", token);
        }
        var edition = await db.AwardEditions.SingleOrDefaultAsync(row => row.Source == source && row.EventId == input.EventId && row.EditionId == input.EditionId, token);
        if (edition != null && (edition.CeremonyYear != input.CeremonyYear || edition.CeremonyNumber != input.CeremonyNumber)) issues.Add("Edition mismatch.");
        var legacy = await db.AwardEditions.SingleOrDefaultAsync(row => row.Source == source && row.EventId == "legacy-csv" &&
            (source == "oscar" ? row.CeremonyNumber == input.CeremonyNumber : row.CeremonyYear == input.CeremonyYear), token);
        var equivalence = await db.AwardEditionEquivalences.SingleOrDefaultAsync(row => row.Source == source &&
            row.CaptureEventId == input.EventId && row.CaptureEditionId == input.EditionId, token);
        if (equivalence != null && equivalence.LegacyEditionId != legacy?.Id) issues.Add("Conflicting edition evidence.");
        if (legacy != null)
        {
            if (edition != null || await db.AwardEditionEquivalences.AnyAsync(row => row.LegacyEditionId == legacy.Id &&
                (row.CaptureEventId != input.EventId || row.CaptureEditionId != input.EditionId), token)) issues.Add("Conflicting legacy edition.");
            if (equivalence == null && string.IsNullOrWhiteSpace(request.EditionEvidence)) issues.Add("Legacy edition requires reviewed reconciliation.");
            edition = legacy;
        }
        if (!await db.AwardCategories.AnyAsync(token) && (await db.OscarNominations.AnyAsync(token) || await db.GoldenGlobeNominations.AnyAsync(token)))
            issues.Add("Legacy transfer required.");
        var editionId = edition?.Id ?? 0;
        var categories = await db.AwardCategories.Where(row => row.Source == source).OrderBy(row => row.Id).ToListAsync(token);
        var aliases = await db.AwardCategoryAliasRevisions.Where(row => row.Source == source && row.Adapter == Adapter &&
            (row.FromEdition == null || row.FromEdition <= input.CeremonyYear) && (row.ThroughEdition == null || row.ThroughEdition >= input.CeremonyYear))
            .OrderBy(row => row.Id).ToListAsync(token);
        var facts = await db.AwardNominations.Where(row => row.EditionId == editionId).OrderBy(row => row.Id).ToListAsync(token);
        var choices = await (from fact in db.AwardNominations
            join category in db.AwardCategories on fact.CategoryId equals category.Id
            join oscar in db.OscarNominations on fact.OscarNominationId equals oscar.Id into oscars
            from oscar in oscars.DefaultIfEmpty()
            join globe in db.GoldenGlobeNominations on fact.GoldenGlobeNominationId equals globe.Id into globes
            from globe in globes.DefaultIfEmpty()
            where fact.EditionId == editionId && fact.Outcome == null
            orderby fact.Id
            select new LegacyChoice(fact.Id, category.StableKey,
                oscar != null ? oscar.OscarMovie!.FilmTitle + " / " + oscar.Name + " / " + oscar.Detail : globe.GoldenGlobeTitle!.Title,
                oscar != null ? oscar.OscarMovie!.ImdbId : globe.GoldenGlobeTitle!.ImdbId, oscar != null ? oscar.IsWinner : globe.Winner)).ToArrayAsync(token);
        var captures = await db.AwardCaptures.Where(row => row.EditionId == editionId).OrderBy(row => row.Id).ToListAsync(token);
        var external = input.Categories.SelectMany(section => section.Nominations).Select(card => card.SourceNominationId).OfType<string>().ToArray();
        if (external.Distinct().Count() != external.Length || await db.AwardNominations.AnyAsync(row => row.Source == source &&
            row.EditionId != editionId && row.ExternalId != null && external.Contains(row.ExternalId), token)) issues.Add("Conflicting nomination ID.");
        var sections = new List<AwardSectionReview>();
        var ids = input.Categories.SelectMany(section => section.Nominations).Select(card => card.Work?.ImdbTitleId).OfType<string>().Distinct().ToArray();
        var titles = source == "oscar"
            ? await db.OscarMovies.Where(movie => movie.ImdbId != null && ids.Contains(movie.ImdbId) && movie.ImdbTitle!.MediaType == "movie")
                .Select(movie => new TitleLink(movie.Id, movie.ImdbId!, movie.FilmTitle, movie.FilmYear, "movie", 0, false)).ToListAsync(token)
            : await db.GoldenGlobeTitles.Where(title => title.ImdbId != null && ids.Contains(title.ImdbId) && title.Year == input.CeremonyYear &&
                title.ImdbTitle!.MediaType == title.NomineeType).Select(title => new TitleLink(title.Id, title.ImdbId!, title.Title, title.Year,
                    title.NomineeType, title.ImdbIdVersion, title.IsImdbIdManual)).ToListAsync(token);
        var targets = new HashSet<string>();
        foreach (var section in input.Categories)
        {
            var matches = aliases.Where(alias => alias.RawName == section.RawLabel ||
                section.SourceCategoryId != null && alias.VerifiedId == section.SourceCategoryId).ToList();
            var mapped = request.Mappings?.GetValueOrDefault(section.RawLabel);
            var key = matches.Count == 1 ? categories.Single(row => row.Id == matches[0].CategoryId).StableKey : mapped;
            var category = categories.SingleOrDefault(row => row.StableKey == key);
            var review = new AwardSectionReview(section.RawLabel, key, category == null && key != null,
                request.Scope == null || request.Scope.Contains(section.RawLabel), [], []);
            sections.Add(review);
            if (matches.Count > 1 || matches.Any(alias => alias.RawName != section.RawLabel || alias.VerifiedId != section.SourceCategoryId) ||
                mapped != null && mapped != key || string.IsNullOrWhiteSpace(key) || key.Length > 128 || key.Trim() != key || key == "award_other" ||
                section.RawLabel.Length > 500 || section.SourceCategoryId?.Length > 255 || !targets.Add(key)) review.Conflicts.Add("Review category mapping.");
            if (section.Completeness != AwardCaptureCompleteness.Complete || section.RawCardCount != section.Nominations.Count ||
                section.RawCardCount == 0 || input.Diagnostics.Any(item => item.Severity == AwardDiagnosticSeverity.Error &&
                    (item.CategoryLabel == null || item.CategoryLabel == section.RawLabel))) review.Conflicts.Add("Incomplete evidence.");
            var current = facts.Where(row => category != null && row.CategoryId == category.Id).ToList();
            var workContest = source == "golden_globes" && request.ConfirmIdentities && IsWorkContest(section);
            Compare(section, current, review, request, choices, captures.Any(row => row.CapturedAt > input.CapturedAt), workContest);
            foreach (var (ordinal, card) in section.Nominations.Index())
            {
                if (card.Work is not { } work) continue;
                var links = titles.Where(title => title.ImdbId == work.ImdbTitleId && title.Label == work.Label &&
                    (title.Type == work.MediaType.ToString().ToLowerInvariant() ||
                        source == "golden_globes" && request.ConfirmIdentities && title.Pinned && work.MediaType == AwardMediaType.Unknown) &&
                    (source != "oscar" || title.Year == work.ReleaseYear)).ToArray();
                var link = links.Length == 1 ? links[0] : null;
                review.Changes[ordinal] = review.Changes[ordinal] with { ImdbId = work.ImdbTitleId ?? "unlinked", TitleId = link?.Id, LinkVersion = link?.Version };
            }
        }
        foreach (var category in categories.Where(row => !targets.Contains(row.StableKey)))
        {
            var missing = facts.Where(row => row.CategoryId == category.Id).Select(Missing).ToList();
            if (missing.Count > 0) sections.Add(new(category.StableKey, category.StableKey, false, false, [], missing));
        }
        var result = new AwardReview(source, input.EditionId, hash, null, sections, issues.ToArray(), categories.Select(row => row.StableKey).ToArray(), choices);
        if (result.Conflicts == 0)
            result = result with { Approval = Sign(new { actor, hash, request.Scope, request.Mappings, request.Correction,
                request.ConfirmIdentities, request.EditionEvidence, request.LegacyMatches, equivalence, choices,
                edition, categories, aliases, facts, captures = captures.Select(row => row.Id), sections }) };
        if (approval == null) return result;
        if (result.Approval == null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(result.Approval), Encoding.UTF8.GetBytes(approval)))
            throw new AwardReviewConflictException();
        if (legacy != null && equivalence == null)
            db.AwardEditionEquivalences.Add(new() { Source = source, CaptureEventId = input.EventId, CaptureEditionId = input.EditionId,
                LegacyEditionId = legacy.Id, Actor = actor, Evidence = request.EditionEvidence!, RecordedAt = DateTimeOffset.UtcNow });
        await StoreAsync(input, request, result, actor, edition, categories, aliases, facts, captures.SingleOrDefault(row => row.InputSha256 == hash), token);
        await transaction.CommitAsync(token);
        return result;
    }

    private sealed record TitleLink(long Id, string ImdbId, string Label, int Year, string Type, int Version, bool Pinned);
    private static AwardChange Missing(AwardNominationEntity row) => new(row.Detail ?? $"#{row.Id}", "database-only", row.Outcome, null, row.Id);
    private static string Identity(AwardCaptureNomination card) => JsonSerializer.Serialize(new { card.Work, card.Credits, card.Detail });

    private static bool IsWorkContest(AwardCaptureCategory section)
    {
        if (section.RawLabel is not ("Best Motion Picture - Drama" or "Best Motion Picture - Musical or Comedy" or
            "Best Motion Picture - Animated" or "Best Motion Picture - Non-English Language" or
            "Cinematic and Box Office Achievement" or "Best Television Series - Drama" or
            "Best Television Series - Musical or Comedy" or
            "Best Television Limited Series, Anthology Series, or Motion Picture Made for Television" or "Podcast of the Year"))
            return false;

        var titles = new HashSet<string>();
        return section.Nominations.All(card => card.Work?.ImdbTitleId is string id && titles.Add(id) &&
            card.Credits.Count == 0 && string.IsNullOrWhiteSpace(card.Detail));
    }

    private static void Compare(AwardCaptureCategory section, List<AwardNominationEntity> facts, AwardSectionReview review,
        AwardReviewRequest request, LegacyChoice[] choices, bool older, bool workContest)
    {
        var seen = new HashSet<string>();
        foreach (var card in section.Nominations)
        {
            var tuple = Identity(card);
            var key = Hash(tuple);
            var label = string.Join(" / ", new[] { card.Work?.Label, card.Detail }.Concat(card.Credits.Select(credit => credit.Name)).Where(value => value != null));
            var row = facts.SingleOrDefault(item => item.IdentityNamespace == Adapter && item.IdentityKey == key);
            var match = request.LegacyMatches?.GetValueOrDefault($"{section.RawLabel}:{review.Changes.Count}");
            if (match is > 0)
            {
                var candidate = facts.SingleOrDefault(item => item.Id == match && item.Outcome == null);
                if (candidate == null || candidate.IdentityKey != null && candidate != row || row != null && row != candidate ||
                    review.Changes.Any(change => change.Id == match)) review.Conflicts.Add($"Conflicting legacy match: {label}");
                else row = candidate;
            }
            var owner = choices.SingleOrDefault(choice => choice.Id == row?.Id);
            if (owner != null && (owner.ImdbId == null || owner.ImdbId != card.Work?.ImdbTitleId)) review.Conflicts.Add($"Check source link: {label}");
            if (!seen.Add(key) || card.SourceNominationId?.Length > 255 || card.SourceNominationId == null &&
                (card.Work is { ImdbTitleId: null } || card.Credits.Any(credit => credit.ImdbPersonId == null) ||
                card.Credits.Count == 0 && (card.Work == null || !workContest && string.IsNullOrWhiteSpace(card.Detail))) ||
                row?.IdentityKey != null && (!System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(row.IdentityTuple!),
                    System.Text.Json.Nodes.JsonNode.Parse(tuple)) || row.ExternalId != card.SourceNominationId) ||
                card.SourceNominationId != null && facts.Any(item => item != row && item.ExternalId == card.SourceNominationId))
                review.Conflicts.Add($"Unresolved identity: {label}");
            var before = owner == null ? row?.Outcome : owner.Winner ? "won" : "unknown";
            var after = JsonNamingPolicy.SnakeCaseLower.ConvertName(card.Outcome.ToString());
            if (before != null && (older || after == "unknown" || after == "pending" && before != "unknown")) after = before;
            if (owner != null && after != "won" && !owner.Winner) after = before!;
            if ((before is "won" or "not_won" || owner != null) && before != after && string.IsNullOrWhiteSpace(request.Correction)) review.Conflicts.Add($"Explain corrected result: {label}");
            review.Changes.Add(new(label, row == null ? "add" : before == after && row.IdentityKey != null ? "unchanged" : "update", before, after, row?.Id));
        }
        var missing = facts.Where(row => !review.Changes.Any(change => change.Id == row.Id)).ToArray();
        if (missing.Length > 0 && review.Added > 0) review.Conflicts.Add("Review changed or missing nominees.");
        review.Changes.AddRange(missing.Select(Missing));
    }

    private async Task StoreAsync(AwardImportCapture input, AwardReviewRequest request, AwardReview result, string actor,
        AwardEditionEntity? edition, List<AwardCategoryDefinition> categories, List<AwardCategoryAliasRevisionEntity> aliases,
        List<AwardNominationEntity> facts, AwardCaptureEntity? previous, CancellationToken token)
    {
        var source = result.Source;
        var now = DateTimeOffset.UtcNow;
        if (edition == null)
        {
            edition = new() { Source = source, EventId = input.EventId, EditionId = input.EditionId, CeremonyNumber = input.CeremonyNumber, CeremonyYear = input.CeremonyYear };
            db.AwardEditions.Add(edition);
            await db.SaveChangesAsync(token);
        }
        var audit = JsonSerializer.Serialize(new { actor, result.Hash, result.Source, request.Scope, request.Correction,
            result.Added, result.Updated, result.Unchanged, result.DatabaseOnly, result.NewCategories, now });
        var capture = previous ?? new AwardCaptureEntity { Source = source, EditionId = edition.Id, InputSha256 = result.Hash, Adapter = Adapter,
            SchemaVersion = 1, ParserVersion = input.ParserVersion, SourceUrl = input.SourceUrl, CapturedAt = input.CapturedAt.ToUniversalTime(),
            Completeness = input.Completeness.ToString().ToLowerInvariant(), Diagnostics = JsonSerializer.Serialize(new { input.Diagnostics, audit }) };
        if (previous == null) db.AwardCaptures.Add(capture);
        for (var index = 0; index < input.Categories.Count; index++)
        {
            var section = input.Categories[index];
            var plan = result.Sections[index];
            var category = categories.SingleOrDefault(row => row.StableKey == plan.Key);
            if (plan.Selected && category == null)
            {
                category = new() { Source = source, StableKey = plan.Key! };
                db.AwardCategories.Add(category);
                await db.SaveChangesAsync(token);
                db.AwardCategoryParticipation.Add(new() { CategoryId = category.Id, Enabled = false });
            }
            if (plan.Selected && !aliases.Any(alias => alias.RawName == section.RawLabel))
                db.AwardCategoryAliasRevisions.Add(new() { Source = source, CategoryId = category!.Id, Adapter = Adapter, RawName = section.RawLabel,
                    VerifiedId = section.SourceCategoryId, FromEdition = input.CeremonyYear, ThroughEdition = input.CeremonyYear, Decision = audit, RecordedAt = now });
            await db.SaveChangesAsync(token);
            var observation = new AwardSectionObservationEntity { CaptureId = capture.Id, Source = source, EditionId = edition.Id, Ordinal = index,
                RawLabel = section.RawLabel, SourceCategoryId = section.SourceCategoryId, RawCardCount = section.RawCardCount,
                ResultStatus = section.ResultStatus.ToString().ToLowerInvariant(), State = section.RawCardCount == 0 ? "rendered_empty" :
                    section.Completeness == AwardCaptureCompleteness.Complete ? "complete" : "partial" };
            if (previous == null) db.AwardSectionObservations.Add(observation);
            var rows = new List<AwardNominationEntity?>();
            for (var ordinal = 0; ordinal < section.Nominations.Count; ordinal++)
            {
                var card = section.Nominations[ordinal];
                var change = plan.Changes[ordinal];
                var row = plan.Selected ? facts.SingleOrDefault(item => item.Id == change.Id) : null;
                if (plan.Selected && row == null)
                {
                    var tuple = Identity(card);
                    row = new() { Source = source, EditionId = edition.Id, CategoryId = category!.Id, IdentityNamespace = Adapter,
                        IdentityKey = Hash(tuple), IdentityTuple = tuple, Detail = card.Detail, ExternalId = card.SourceNominationId };
                    db.AwardNominations.Add(row);
                }
                if (row?.Outcome == null && row != null && change.Id != null)
                {
                    row.IdentityTuple = Identity(card);
                    row.IdentityKey = Hash(row.IdentityTuple);
                    row.IdentityNamespace = Adapter;
                    row.ExternalId = card.SourceNominationId;
                    if (change.Before != change.After)
                    {
                        if (row.OscarNominationId is long oscarId)
                            (await db.OscarNominations.SingleAsync(item => item.Id == oscarId, token)).IsWinner = change.After == "won";
                        else (await db.GoldenGlobeNominations.SingleAsync(item => item.Id == row.GoldenGlobeNominationId, token)).Winner = change.After == "won";
                    }
                }
                else if (row != null) row.Outcome = change.After;
                rows.Add(row);
            }
            await db.SaveChangesAsync(token);
            for (var ordinal = 0; ordinal < rows.Count; ordinal++)
            {
                var card = section.Nominations[ordinal];
                var row = rows[ordinal];
                var change = plan.Changes[ordinal];
                if (previous == null) db.AwardCardObservations.Add(new() { SectionId = observation.Id, EditionId = edition.Id, Source = source,
                    Ordinal = ordinal, NominationId = row?.Id, Evidence = JsonSerializer.Serialize(card) });
                if (row == null || change.Action == "unchanged") continue;
                db.AwardNominationRevisions.Add(new() { NominationId = row.Id, Actor = actor, Evidence = audit, RecordedAt = now,
                    Before = change.Before == null ? null : JsonSerializer.Serialize(change.Before), After = JsonSerializer.Serialize(change.After) });
                if (change.Action != "add") continue;
                if (card.Work is { } work) db.AwardNominationWorks.Add(new() { NominationId = row.Id, Source = source, Label = work.Label, FilmYear = work.ReleaseYear,
                    OscarMovieId = source == "oscar" ? change.TitleId : null, GoldenGlobeTitleId = source == "golden_globes" ? change.TitleId : null });
                foreach (var (position, credit) in card.Credits.Index())
                    db.AwardCredits.Add(new() { NominationId = row.Id, Ordinal = position, Name = credit.Name, SourceId = credit.ImdbPersonId, Role = credit.Role });
            }
        }
        await db.SaveChangesAsync(token);
    }
}

public sealed class AwardReviewConflictException : Exception;