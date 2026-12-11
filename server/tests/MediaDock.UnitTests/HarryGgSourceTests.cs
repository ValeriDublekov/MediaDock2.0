using System.IO.Compression;
using System.Net;
using System.Text;
using MediaDock.Application.Epg;
using MediaDock.Infrastructure.Epg;

namespace MediaDock.UnitTests;

public sealed class HarryGgSourceTests
{
    private static readonly IReadOnlySet<string> Channels = new HashSet<string>(["btv.bg"]);

    [Theory]
    [InlineData("http://github.com/harrygg/EPG")]
    [InlineData("https://github.com.example.com/file")]
    [InlineData("https://github.com:444/file")]
    [InlineData("https://user@github.com/file")]
    public async Task RejectsDisallowedRedirects(string location)
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri(location) }
        });
        using var source = new HarryGgSource(handler, new XmltvSnapshotParser());

        await Assert.ThrowsAsync<InvalidDataException>(() => source.DownloadAsync(Channels));
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task FollowsAllowedRedirectAndParsesSnapshot()
    {
        var handler = new StubHandler(request => request.RequestUri!.Host == "github.com"
            ? new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://release-assets.githubusercontent.com/file") } }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Compress()) });
        using var source = new HarryGgSource(handler, new XmltvSnapshotParser());

        var result = await source.DownloadAsync(Channels);

        Assert.Single(result.Snapshot.Slots);
        Assert.Equal(200, result.HttpStatus);
        Assert.Equal(Compress().Length, result.CompressedBytes);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Compress())), result.Sha256);
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task RejectsRedirectLoops()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("https://github.com/file") }
        });
        using var source = new HarryGgSource(handler, new XmltvSnapshotParser());

        await Assert.ThrowsAsync<InvalidDataException>(() => source.DownloadAsync(Channels));
        Assert.Equal(6, handler.Count);
    }

    private static byte[] Compress()
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes("<tv><programme channel='btv.bg' start='20261212003000 +0200'><title>Филм</title></programme></tv>"));
        }

        return output.ToArray();
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            return Task.FromResult(respond(request));
        }
    }
}