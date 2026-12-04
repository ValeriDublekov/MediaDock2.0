using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MediaDock.Infrastructure.Metadata;

namespace MediaDock.UnitTests;

public sealed class ImdbDatasetSnapshotParserTests
{
    [Fact]
    public async Task ParseAsyncFiltersAndStagesUniqueCandidatesWithoutAssumingOrder()
    {
        using var ratings = Compress("tconst\taverageRating\tnumVotes\n"
            + "tt0000002\t8.0\t100\ntt0000001\t8.0\t100\ntt0000003\t8.1\t101\n"
            + "tt0000004\t8.5\t200\ntt0000005\t7.9\t200\ntt0000006\t9.0\t99\n"
            + "tt0000007\t9.0\t200\ntt0000008\t9.0\t200\n");
        using var basics = Compress("tconst\ttitleType\tprimaryTitle\tstartYear\n"
            + "tt0000001\tmovie\tFirst\t2000\ntt0000002\ttvMovie\tSecond\t2020\n"
            + "tt0000003\ttvSeries\tThird\t2010\ntt0000004\ttvMiniSeries\tFourth\t2010\n"
            + "tt0000001\tmovie\tDuplicate\t2000\ntt0000005\tmovie\tLow rating\t2010\n"
            + "tt0000006\tmovie\tLow votes\t2010\ntt0000007\tmovie\tUnknown year\t\\N\n"
            + "tt0000008\tshort\tUnsupported\t2010\ntt0000009\tmovie\tUnrated\t2010\n"
            + "tt0000008\tmovie\tOut of range\t2021\n");
        var path = CandidatePath();
        try
        {
            var result = await new ImdbDatasetSnapshotParser().ParseAsync(ratings, basics, path,
                new ImdbDatasetFilters(2000, 2020, 8m, 100), 100, 100000);
            var candidates = (await File.ReadAllLinesAsync(path))
                .Select(line => JsonSerializer.Deserialize<ImdbDatasetCandidate>(line)!).ToArray();
            Assert.Equal(8, result.RatingsRows);
            Assert.Equal(11, result.BasicsRows);
            Assert.Equal(6, result.RatingsMatched);
            Assert.Equal(4, result.Candidates);
            Assert.Equal(new[] { "movie", "tvMovie", "tvSeries", "tvMiniSeries" }, candidates.Select(item => item.SourceType));
            Assert.Equal(new[] { "movie", "movie", "series", "series" }, candidates.Select(item => item.MediaType));
            Assert.Equal(new FileInfo(path).Length, result.CandidateBytes);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ParseAsyncReportsBadBasicsAndRemovesPartialOutput()
    {
        using var ratings = Compress("tconst\taverageRating\tnumVotes\ntt0000001\t8.0\t100\n");
        using var basics = Compress("tconst\ttitleType\tprimaryTitle\tstartYear\ntt0000001\tmovie\tTitle\t2000\ntt0000002\tmovie\n");
        var path = CandidatePath();
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => new ImdbDatasetSnapshotParser().ParseAsync(
            ratings, basics, path, new ImdbDatasetFilters(1, 9999, 0, 0), 100, 100000));
        Assert.Contains("basics dataset row 3", exception.Message);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public async Task ParseAsyncRejectsTruncatedBasicsAndCleansOutput(int bytesRemoved)
    {
        using var ratings = Compress("tconst\taverageRating\tnumVotes\ntt0000001\t8.0\t100\n");
        using var valid = Compress("tconst\ttitleType\tprimaryTitle\tstartYear\ntt0000001\tmovie\tTitle\t2000\n");
        var bytes = valid.ToArray();
        using var basics = new MemoryStream(bytes, 0, bytes.Length - bytesRemoved);
        var path = CandidatePath();
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => new ImdbDatasetSnapshotParser().ParseAsync(
            ratings, basics, path, new ImdbDatasetFilters(1, 9999, 0, 0), 100, 100000));
        Assert.Contains("basics snapshot", exception.Message);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(0, 100000, "ratings lookup")]
    [InlineData(100, 1, "candidate file")]
    public async Task ParseAsyncReportsLimitsAndCleansOutput(int ratingsLimit, long byteLimit, string expected)
    {
        using var ratings = Compress("tconst\taverageRating\tnumVotes\ntt0000001\t8.0\t100\n");
        using var basics = Compress("tconst\ttitleType\tprimaryTitle\tstartYear\ntt0000001\tmovie\tTitle\t2000\n");
        var path = CandidatePath();
        var exception = await Assert.ThrowsAsync<ImdbDatasetLimitException>(() => new ImdbDatasetSnapshotParser().ParseAsync(
            ratings, basics, path, new ImdbDatasetFilters(1, 9999, 0, 0), ratingsLimit, byteLimit));
        Assert.Contains(expected, exception.Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task ParseBasicsAsyncDoesNotDeleteExistingFile()
    {
        using var basics = Compress("tconst\ttitleType\tprimaryTitle\tstartYear\ntt0000001\tmovie\tTitle\t2000\n");
        var path = CandidatePath();
        await File.WriteAllTextAsync(path, "keep");
        try
        {
            await Assert.ThrowsAsync<IOException>(() => new ImdbDatasetSnapshotParser().ParseBasicsAsync(
                basics, path, new ImdbDatasetFilters(1, 9999, 0, 0), new Dictionary<string, ImdbRatingDatasetValue>(), 100));
            Assert.Equal("keep", await File.ReadAllTextAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ParseBasicsAsyncCleansOutputOnCancellation()
    {
        using var basics = Compress("tconst\ttitleType\tprimaryTitle\tstartYear\ntt0000001\tmovie\tTitle\t2000\n");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var path = CandidatePath();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ImdbDatasetSnapshotParser().ParseBasicsAsync(
            basics, path, new ImdbDatasetFilters(1, 9999, 0, 0), new Dictionary<string, ImdbRatingDatasetValue>(), 100, cancellation.Token));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task ParseAsyncRejectsOversizedRows()
    {
        using var ratings = Compress("tconst\taverageRating\tnumVotes\ntt0000001\t8.0\t100\n");
        using var basics = Compress("tconst\ttitleType\tprimaryTitle\tstartYear\ntt0000001\tmovie\t"
            + new string('a', 1024 * 1024) + "\t2000\n");
        var path = CandidatePath();
        var exception = await Assert.ThrowsAsync<ImdbDatasetLimitException>(() => new ImdbDatasetSnapshotParser().ParseAsync(
            ratings, basics, path, new ImdbDatasetFilters(1, 9999, 0, 0), 100, 100000));
        Assert.Contains("basics dataset row", exception.Message);
        Assert.False(File.Exists(path));
    }

    private static MemoryStream Compress(string contents)
    {
        var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Optimal, leaveOpen: true))
        using (var writer = new StreamWriter(gzip, new UTF8Encoding(false)))
            writer.Write(contents);
        stream.Position = 0;
        return stream;
    }

    private static string CandidatePath()
    {
        var root = Path.GetFullPath("../../../../../..", AppContext.BaseDirectory);
        var directory = Path.Combine(root, ".test-tmp");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"imdb-candidates-{Guid.NewGuid():N}.jsonl");
    }
}