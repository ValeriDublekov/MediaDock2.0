using System.Net;
using System.Security.Cryptography;
using MediaDock.Application.Epg;

namespace MediaDock.Infrastructure.Epg;

public sealed record EpgDownloadResult(EpgSnapshot Snapshot, int HttpStatus, long CompressedBytes, string Sha256);

public interface IEpgSource
{
    Task<EpgDownloadResult> DownloadAsync(IReadOnlySet<string> activeChannelIds, CancellationToken cancellationToken = default);
}

public sealed class HarryGgSource : IEpgSource, IDisposable
{
    private static readonly Uri SourceUri = new("https://github.com/harrygg/EPG/releases/latest/download/epg.xml.gz");
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com",
        "github-releases.githubusercontent.com"
    };
    private readonly HttpClient _client;
    private readonly XmltvSnapshotParser _parser;

    public HarryGgSource()
        : this(new HttpClientHandler { AllowAutoRedirect = false }, new XmltvSnapshotParser())
    {
    }

    internal HarryGgSource(HttpMessageHandler handler, XmltvSnapshotParser parser)
    {
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _parser = parser;
    }

    public async Task<EpgDownloadResult> DownloadAsync(IReadOnlySet<string> activeChannelIds, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var uri = SourceUri;
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
                HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (redirects == 5 || response.Headers.Location is not { } location ||
                    !Uri.TryCreate(uri, location, out var next) || !IsAllowed(next))
                {
                    throw new InvalidDataException("HarryGG returned an invalid or disallowed redirect.");
                }

                uri = next;
                continue;
            }

            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var hashing = new HashingReadStream(stream);
            var snapshot = await _parser.ParseAsync(hashing, activeChannelIds, timeout.Token);
            return new EpgDownloadResult(snapshot, (int)response.StatusCode, hashing.BytesRead, hashing.GetHash());
        }

        throw new InvalidDataException("HarryGG redirect limit exceeded.");
    }

    public void Dispose() => _client.Dispose();

    private static bool IsAllowed(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        string.IsNullOrEmpty(uri.UserInfo) && AllowedHosts.Contains(uri.IdnHost);

    private sealed class HashingReadStream(Stream inner) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long BytesRead { get; private set; }
        public string GetHash() => Convert.ToHexString(_hash.GetHashAndReset());
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            _hash.AppendData(buffer, offset, read);
            BytesRead += read;
            return read;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            _hash.AppendData(buffer.Span[..read]);
            BytesRead += read;
            return read;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) _hash.Dispose();
            base.Dispose(disposing);
        }
    }
}