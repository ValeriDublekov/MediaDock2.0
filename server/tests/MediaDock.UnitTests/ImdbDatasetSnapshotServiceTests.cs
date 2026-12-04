using System.IO.Compression;
using System.Net;
using System.Text;
using MediaDock.Infrastructure.Metadata;

namespace MediaDock.UnitTests;

public sealed class ImdbDatasetSnapshotServiceTests
{
    [Fact]
    public async Task StageAsyncRetriesInterruptedBasicsFromTheBeginning()
    {
        var directory = Path.Combine(Path.GetFullPath("../../../../../../.test-tmp", AppContext.BaseDirectory), $"imdb-service-{Guid.NewGuid():N}");
        var handler = new FixtureHandler();
        using var client = new HttpClient(handler);
        var service = new ImdbDatasetSnapshotService(client, new ImdbDatasetSnapshotParser(), new ImdbDatasetSnapshotOptions(directory));
        try
        {
            await using (var result = await service.StageAsync(42, new ImdbDatasetFilters(1, 9999, 0, 0)))
            {
                Assert.Equal(1, result.Result.Candidates);
                Assert.Single(await File.ReadAllLinesAsync(result.Path));
            }
            Assert.Equal(1, handler.RatingsRequests);
            Assert.Equal(2, handler.BasicsRequests);
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class FixtureHandler : HttpMessageHandler
    {
        public int RatingsRequests { get; private set; }
        public int BasicsRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var ratings = request.RequestUri!.AbsolutePath.EndsWith("title.ratings.tsv.gz", StringComparison.Ordinal);
            if (ratings) RatingsRequests++; else BasicsRequests++;
            var content = ratings
                ? "tconst\taverageRating\tnumVotes\ntt0000001\t8.0\t100\n"
                : "tconst\ttitleType\tprimaryTitle\tstartYear\ntt0000001\tmovie\tTitle\t2000\n";
            using var compressed = new MemoryStream();
            using (var gzip = new GZipStream(compressed, CompressionMode.Compress, leaveOpen: true))
            using (var writer = new StreamWriter(gzip, new UTF8Encoding(false))) writer.Write(content);
            Stream stream = !ratings && BasicsRequests == 1
                ? new InterruptedStream(compressed.ToArray())
                : new MemoryStream(compressed.ToArray());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        }
    }

    private sealed class InterruptedStream(byte[] bytes) : MemoryStream(bytes)
    {
        private bool _read;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_read) throw new IOException("Simulated transport interruption.");
            _read = true;
            return base.ReadAsync(buffer[..Math.Min(buffer.Length, bytes.Length / 2)], cancellationToken);
        }
    }
}