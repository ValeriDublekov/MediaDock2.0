using System.Text.Json;

namespace MediaDock.Application.Ingestion;

public sealed record RecoveryRecommendationInput(
    string Id,
    IReadOnlyList<RecoveryTitleQuery> TriedQueries,
    int PreviousNovelQueryCount);

public sealed record RecoveryRecommendationResult(
    IReadOnlyList<RecoveryTitleQuery> Queries,
    string? Reason,
    string? Error);

public sealed record RecoveryRecommendationValidation(
    bool EnvelopeValid,
    IReadOnlyDictionary<string, RecoveryRecommendationResult> Items);

public sealed record RecoverySelectionInput(
    string Id,
    IReadOnlyList<string> CandidateIds,
    IReadOnlyList<RecoveryTitleQuery> TriedQueries,
    int PreviousNovelQueryCount);

public sealed record RecoverySelectionResult(string? CandidateId, RecoveryTitleQuery? Query, string? Reason, string? Error);

public sealed record RecoverySelectionValidation(bool EnvelopeValid, IReadOnlyDictionary<string, RecoverySelectionResult> Items);

public static class RecoveryRecommendations
{
    private const int MaximumResponseLength = 65536;
    private const int MaximumGroups = 12;

    public static RecoverySelectionValidation ValidateSelections(string? json, IReadOnlyList<RecoverySelectionInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count is < 1 or > MaximumGroups ||
            inputs.Any(input => string.IsNullOrWhiteSpace(input.Id) || input.PreviousNovelQueryCount < 0 ||
                input.CandidateIds.Count > 5 || input.CandidateIds.Any(string.IsNullOrWhiteSpace) ||
                input.CandidateIds.Distinct(StringComparer.Ordinal).Count() != input.CandidateIds.Count) ||
            inputs.Select(input => input.Id).Distinct(StringComparer.Ordinal).Count() != inputs.Count)
        {
            throw new ArgumentException("Invalid recovery groups.", nameof(inputs));
        }

        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumResponseLength)
        {
            return InvalidSelectionEnvelope();
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!HasProperties(root, "items") || root.GetProperty("items").ValueKind != JsonValueKind.Array)
            {
                return InvalidSelectionEnvelope();
            }

            var groups = inputs.ToDictionary(input => input.Id, StringComparer.Ordinal);
            var results = new Dictionary<string, RecoverySelectionResult>(StringComparer.Ordinal);
            foreach (var item in root.GetProperty("items").EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    item.EnumerateObject().Count(property => property.NameEquals("id")) != 1 ||
                    !item.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String ||
                    idElement.GetString() is not { } id || !groups.TryGetValue(id, out var input) || results.ContainsKey(id))
                {
                    return InvalidSelectionEnvelope();
                }

                results[id] = ValidateSelection(item, input);
            }

            foreach (var input in inputs)
            {
                results.TryAdd(input.Id, InvalidSelection("missing_result"));
            }

            return new RecoverySelectionValidation(true, results);
        }
        catch (JsonException)
        {
            return InvalidSelectionEnvelope();
        }
    }

    private static RecoverySelectionResult ValidateSelection(JsonElement item, RecoverySelectionInput input)
    {
        if (!HasProperties(item, "id", "candidateId", "query", "reason") ||
            item.GetProperty("reason").ValueKind != JsonValueKind.String)
        {
            return InvalidSelection("invalid_result");
        }

        var reason = item.GetProperty("reason").GetString();
        if (reason is not ("alias_director_year" or "alias_year" or "year_conflict" or "insufficient"))
        {
            return InvalidSelection("invalid_reason");
        }

        var candidateElement = item.GetProperty("candidateId");
        var queryElement = item.GetProperty("query");
        if (candidateElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Null) ||
            (candidateElement.ValueKind != JsonValueKind.Null && queryElement.ValueKind != JsonValueKind.Null))
        {
            return InvalidSelection("invalid_selection");
        }

        var candidateId = candidateElement.ValueKind == JsonValueKind.String ? candidateElement.GetString() : null;
        if (candidateId is not null && !input.CandidateIds.Contains(candidateId, StringComparer.Ordinal))
        {
            return InvalidSelection("unknown_candidate");
        }

        RecoveryTitleQuery? query = null;
        if (queryElement.ValueKind != JsonValueKind.Null)
        {
            if (input.PreviousNovelQueryCount >= RecoveryQueryPlanner.MaximumNovelQueries)
            {
                return InvalidSelection("query_limit");
            }

            var seen = input.TriedQueries.Select(RecoveryQueryPlanner.QueryKey).ToHashSet();
            var error = ValidateQuery(queryElement, seen, out query);
            if (error is not null)
            {
                return InvalidSelection(error);
            }
        }

        return new RecoverySelectionResult(candidateId, query, reason, null);
    }

    public static RecoveryRecommendationValidation Validate(
        string? json,
        IReadOnlyList<RecoveryRecommendationInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count is < 1 or > MaximumGroups ||
            inputs.Any(input => string.IsNullOrWhiteSpace(input.Id) || input.PreviousNovelQueryCount < 0) ||
            inputs.Select(input => input.Id).Distinct(StringComparer.Ordinal).Count() != inputs.Count)
        {
            throw new ArgumentException("Invalid recovery groups.", nameof(inputs));
        }

        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumResponseLength)
        {
            return InvalidEnvelope();
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!HasProperties(root, "items") || root.GetProperty("items").ValueKind != JsonValueKind.Array)
            {
                return InvalidEnvelope();
            }

            var groups = inputs.ToDictionary(input => input.Id, StringComparer.Ordinal);
            var results = new Dictionary<string, RecoveryRecommendationResult>(StringComparer.Ordinal);
            foreach (var item in root.GetProperty("items").EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    item.EnumerateObject().Count(property => property.NameEquals("id")) != 1 ||
                    !item.TryGetProperty("id", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String || idElement.GetString() is not { } id ||
                    !groups.TryGetValue(id, out var input) || results.ContainsKey(id))
                {
                    return InvalidEnvelope();
                }

                results[id] = ValidateItem(item, input);
            }

            foreach (var input in inputs)
            {
                results.TryAdd(input.Id, InvalidItem("missing_result"));
            }

            return new RecoveryRecommendationValidation(true, results);
        }
        catch (JsonException)
        {
            return InvalidEnvelope();
        }
    }

    private static RecoveryRecommendationResult ValidateItem(JsonElement item, RecoveryRecommendationInput input)
    {
        if (!HasProperties(item, "id", "queries", "reason") ||
            item.GetProperty("queries").ValueKind != JsonValueKind.Array ||
            item.GetProperty("reason").ValueKind != JsonValueKind.String)
        {
            return InvalidItem("invalid_result");
        }

        var reason = item.GetProperty("reason").GetString();
        if (reason is not ("alias" or "parse" or "year" or "insufficient"))
        {
            return InvalidItem("invalid_reason");
        }

        var queriesElement = item.GetProperty("queries");
        if (queriesElement.GetArrayLength() > 2 ||
            queriesElement.GetArrayLength() > Math.Max(0, RecoveryQueryPlanner.MaximumNovelQueries - input.PreviousNovelQueryCount))
        {
            return InvalidItem("query_limit");
        }

        var seen = input.TriedQueries.Select(RecoveryQueryPlanner.QueryKey).ToHashSet();
        var queries = new List<RecoveryTitleQuery>();
        foreach (var element in queriesElement.EnumerateArray())
        {
            var error = ValidateQuery(element, seen, out var query);
            if (error is not null)
            {
                return InvalidItem(error);
            }

            queries.Add(query!);
        }

        return new RecoveryRecommendationResult(queries, reason, null);
    }

    private static string? ValidateQuery(
        JsonElement element,
        HashSet<(string Title, int? Year)> seen,
        out RecoveryTitleQuery? query)
    {
        query = null;
        if (!HasProperties(element, "title", "year") ||
            element.GetProperty("title").ValueKind != JsonValueKind.String ||
            element.GetProperty("title").GetString() is not { } title ||
            string.IsNullOrWhiteSpace(title) || title.Length > 160)
        {
            return "invalid_query";
        }

        var yearElement = element.GetProperty("year");
        int? year = null;
        if (yearElement.ValueKind != JsonValueKind.Null)
        {
            if (yearElement.ValueKind != JsonValueKind.Number || !yearElement.TryGetInt32(out var value) ||
                value < 1888 || value > DateTime.UtcNow.Year + 10)
            {
                return "invalid_query";
            }

            year = value;
        }

        query = new RecoveryTitleQuery(title.Trim(), year);
        return seen.Add(RecoveryQueryPlanner.QueryKey(query)) ? null : "repeated_query";
    }

    private static bool HasProperties(JsonElement element, params string[] expected)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var properties = element.EnumerateObject().Select(property => property.Name).ToArray();
        return properties.Length == expected.Length &&
            properties.Distinct(StringComparer.Ordinal).Count() == expected.Length &&
            expected.All(property => properties.Contains(property, StringComparer.Ordinal));
    }

    private static RecoveryRecommendationResult InvalidItem(string error) => new([], null, error);

    private static RecoveryRecommendationValidation InvalidEnvelope() => new(false, new Dictionary<string, RecoveryRecommendationResult>());

    private static RecoverySelectionResult InvalidSelection(string error) => new(null, null, null, error);

    private static RecoverySelectionValidation InvalidSelectionEnvelope() => new(false, new Dictionary<string, RecoverySelectionResult>());
}