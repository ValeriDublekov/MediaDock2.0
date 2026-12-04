using System.Globalization;
using System.Text;
using System.Text.Json;
using ICSharpCode.SharpZipLib;
using ICSharpCode.SharpZipLib.GZip;
using MediaDock.Application.Metadata;

namespace MediaDock.Infrastructure.Metadata;

public sealed record ImdbDatasetFilters(int FromYear, int ToYear, decimal MinimumRating, long MinimumVotes);

public sealed record ImdbDatasetCandidate(
    string ImdbId, string Title, int Year, string SourceType, string MediaType, decimal Rating, long Votes);

public sealed record ImdbDatasetSnapshotResult(long RatingsRows, long BasicsRows, long RatingsMatched, long Candidates, long CandidateBytes);

public sealed record ImdbDatasetRatings(long RowsScanned, Dictionary<string, ImdbRatingDatasetValue> Matches);

public sealed record ImdbDatasetBasicsResult(long RowsScanned, long Candidates, long CandidateBytes);

public sealed class ImdbDatasetLimitException(string message) : Exception(message);

public sealed class ImdbDatasetSnapshotParser
{
    private static readonly byte[] Newline = "\n"u8.ToArray();

    public async Task<ImdbDatasetSnapshotResult> ParseAsync(
        Stream ratingsSnapshot,
        Stream basicsSnapshot,
        string candidatePath,
        ImdbDatasetFilters filters,
        int maximumRatings,
        long maximumCandidateBytes,
        CancellationToken cancellationToken = default)
    {
        var ratings = await ParseRatingsAsync(ratingsSnapshot, filters, maximumRatings, cancellationToken);
        var basics = await ParseBasicsAsync(basicsSnapshot, candidatePath, filters, ratings.Matches, maximumCandidateBytes, cancellationToken);
        return new ImdbDatasetSnapshotResult(ratings.RowsScanned, basics.RowsScanned, ratings.Matches.Count, basics.Candidates, basics.CandidateBytes);
    }

    public async Task<ImdbDatasetRatings> ParseRatingsAsync(
        Stream ratingsSnapshot, ImdbDatasetFilters filters, int maximumRatings, CancellationToken cancellationToken = default)
    {
        var ratings = new Dictionary<string, ImdbRatingDatasetValue>(StringComparer.Ordinal);
        long ratingsRows = 0;
        await ReadSnapshotAsync(ratingsSnapshot, "ratings", ["tconst", "averageRating", "numVotes"],
                async (fields, columns, lineNumber) =>
                {
                    ratingsRows++;
                    var imdbId = ReadId(fields[columns["tconst"]], "ratings", lineNumber);
                    if (!decimal.TryParse(fields[columns["averageRating"]], NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out var rating) || rating is < 0 or > 10)
                        throw InvalidRow("ratings", lineNumber, "averageRating");
                    if (!long.TryParse(fields[columns["numVotes"]], NumberStyles.None,
                            CultureInfo.InvariantCulture, out var votes) || votes < 0)
                        throw InvalidRow("ratings", lineNumber, "numVotes");
                    if (rating >= filters.MinimumRating && votes >= filters.MinimumVotes)
                    {
                        if (!ratings.TryAdd(imdbId, new ImdbRatingDatasetValue(rating, votes)))
                            throw new InvalidDataException($"IMDb ratings dataset row {lineNumber} has a duplicate qualifying tconst.");
                        if (ratings.Count > maximumRatings)
                            throw new ImdbDatasetLimitException($"IMDb ratings lookup exceeded its limit of {maximumRatings} entries.");
                    }
                    await ValueTask.CompletedTask;
                }, cancellationToken);
        return new ImdbDatasetRatings(ratingsRows, ratings);
    }

    public async Task<ImdbDatasetBasicsResult> ParseBasicsAsync(
        Stream basicsSnapshot, string candidatePath, ImdbDatasetFilters filters,
        IReadOnlyDictionary<string, ImdbRatingDatasetValue> ratings, long maximumCandidateBytes,
        CancellationToken cancellationToken = default)
    {
        long basicsRows = 0;
        long candidates = 0;
        long candidateBytes = 0;
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        var created = false;
        try
        {
            var fileOptions = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 65536,
                Options = FileOptions.Asynchronous
            };
            if (!OperatingSystem.IsWindows())
                fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using var output = new FileStream(candidatePath, fileOptions);
            created = true;
            await ReadSnapshotAsync(basicsSnapshot, "basics", ["tconst", "titleType", "primaryTitle", "startYear"],
                async (fields, columns, lineNumber) =>
                {
                    basicsRows++;
                    var imdbId = ReadId(fields[columns["tconst"]], "basics", lineNumber);
                    var yearText = fields[columns["startYear"]];
                    int? year = null;
                    if (yearText != "\\N")
                    {
                        if (!int.TryParse(yearText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedYear)
                            || parsedYear is < 1 or > 9999)
                            throw InvalidRow("basics", lineNumber, "startYear");
                        year = parsedYear;
                    }
                    var sourceType = fields[columns["titleType"]];
                    var mediaType = sourceType switch
                    {
                        "movie" or "tvMovie" => "movie",
                        "tvSeries" or "tvMiniSeries" => "series",
                        _ => null
                    };
                    if (mediaType is null || year is null || year < filters.FromYear || year > filters.ToYear
                        || !ratings.TryGetValue(imdbId, out var value) || !emitted.Add(imdbId))
                        return;
                    var title = fields[columns["primaryTitle"]];
                    if (string.IsNullOrWhiteSpace(title) || title == "\\N")
                        throw InvalidRow("basics", lineNumber, "primaryTitle");
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(new ImdbDatasetCandidate(
                        imdbId, title, year.Value, sourceType, mediaType, value.Rating, value.Votes));
                    if (bytes.LongLength + 1 > maximumCandidateBytes - candidateBytes)
                        throw new ImdbDatasetLimitException($"IMDb candidate file exceeded its limit of {maximumCandidateBytes} bytes.");
                    await output.WriteAsync(bytes, cancellationToken);
                    await output.WriteAsync(Newline, cancellationToken);
                    candidateBytes += bytes.LongLength + 1;
                    candidates++;
                }, cancellationToken);
            return new ImdbDatasetBasicsResult(basicsRows, candidates, candidateBytes);
        }
        catch
        {
            if (created) File.Delete(candidatePath);
            throw;
        }
    }

    private static async Task ReadSnapshotAsync(
        Stream snapshot, string dataset, string[] requiredColumns,
        Func<string[], Dictionary<string, int>, long, ValueTask> processRow,
        CancellationToken cancellationToken)
    {
        try
        {
            using var gzip = new GZipInputStream(snapshot) { IsStreamOwner = false };
            using var reader = new StreamReader(gzip, new UTF8Encoding(false, true), true, 16384, leaveOpen: true);
            var lines = new BoundedLineReader(reader, dataset);
            var header = await lines.ReadLineAsync(cancellationToken)
                ?? throw new InvalidDataException($"IMDb {dataset} dataset has no header row.");
            var headers = header.Split('\t');
            headers[0] = headers[0].TrimStart('\uFEFF');
            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < headers.Length; index++)
                if (!columns.TryAdd(headers[index], index))
                    throw new InvalidDataException($"IMDb {dataset} dataset has a duplicate column: {headers[index]}.");
            foreach (var column in requiredColumns)
                if (!columns.ContainsKey(column))
                    throw new InvalidDataException($"IMDb {dataset} dataset is missing required column: {column}.");
            long lineNumber = 1;
            while (await lines.ReadLineAsync(cancellationToken) is { } line)
            {
                lineNumber++;
                var fields = line.Split('\t');
                if (fields.Length != headers.Length)
                    throw new InvalidDataException($"IMDb {dataset} dataset row {lineNumber} has {fields.Length} fields; expected {headers.Length}.");
                await processRow(fields, columns, lineNumber);
            }
            if (lineNumber == 1)
                throw new InvalidDataException($"IMDb {dataset} dataset contains no data rows.");
        }
        catch (SharpZipBaseException exception)
        {
            throw new InvalidDataException($"IMDb {dataset} snapshot is not a valid, complete gzip file.", exception);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException($"IMDb {dataset} snapshot is not a valid, complete gzip file.", exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"IMDb {dataset} snapshot contains invalid UTF-8.", exception);
        }
    }

    private sealed class BoundedLineReader(StreamReader reader, string dataset)
    {
        private const int MaximumLineCharacters = 1024 * 1024;
        private readonly char[] _buffer = new char[16384];
        private int _position;
        private int _length;

        public async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            var line = new StringBuilder();
            while (true)
            {
                if (_position == _length)
                {
                    _length = await reader.ReadAsync(_buffer.AsMemory(), cancellationToken);
                    _position = 0;
                    if (_length == 0) return line.Length == 0 ? null : line.ToString().TrimEnd('\r');
                }
                var newline = Array.IndexOf(_buffer, '\n', _position, _length - _position);
                var end = newline < 0 ? _length : newline;
                if (line.Length + end - _position > MaximumLineCharacters)
                    throw new ImdbDatasetLimitException($"IMDb {dataset} dataset row exceeded its limit of {MaximumLineCharacters} characters.");
                line.Append(_buffer, _position, end - _position);
                _position = newline < 0 ? _length : newline + 1;
                if (newline >= 0) return line.ToString().TrimEnd('\r');
            }
        }
    }

    private static string ReadId(string value, string dataset, long lineNumber)
    {
        var imdbId = value.Trim().ToLowerInvariant();
        return ImdbIdNormalizer.IsValid(imdbId) ? imdbId : throw InvalidRow(dataset, lineNumber, "tconst");
    }

    private static InvalidDataException InvalidRow(string dataset, long lineNumber, string column) =>
        new($"IMDb {dataset} dataset row {lineNumber} has an invalid {column}.");
}