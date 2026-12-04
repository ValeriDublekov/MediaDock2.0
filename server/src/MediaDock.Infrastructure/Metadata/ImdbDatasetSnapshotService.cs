using System.Net;
using System.Net.Http.Headers;

namespace MediaDock.Infrastructure.Metadata;

public sealed record ImdbDatasetSnapshotOptions(string StagingDirectory);

public sealed class ImdbDatasetSnapshotService(HttpClient httpClient, ImdbDatasetSnapshotParser parser, ImdbDatasetSnapshotOptions options)
{
    public const int MaximumRatings = 3_500_000;
    public const long MaximumCandidateBytes = 256L * 1024 * 1024;
    private const int MaximumAttempts = 3;
    private static readonly TimeSpan DownloadTimeLimit = TimeSpan.FromMinutes(20);
    private static readonly Uri RatingsUri = new("https://datasets.imdbws.com/title.ratings.tsv.gz");
    private static readonly Uri BasicsUri = new("https://datasets.imdbws.com/title.basics.tsv.gz");
    private const string FilePrefix = "mediadock-imdb-dataset-";

    public void RemoveAbandonedFiles()
    {
        if (!Directory.Exists(options.StagingDirectory)) return;
        foreach (var path in Directory.EnumerateFiles(options.StagingDirectory, FilePrefix + "*.jsonl"))
            File.Delete(path);
    }

    public async Task<ImdbDatasetStagedSnapshot> StageAsync(
        long jobId, ImdbDatasetFilters filters, Func<string, CancellationToken, Task>? onStage = null,
        CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DownloadTimeLimit);
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(options.StagingDirectory);
        else
            Directory.CreateDirectory(options.StagingDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = Path.Combine(options.StagingDirectory, $"{FilePrefix}{jobId}-{Guid.NewGuid():N}.jsonl");
        try
        {
            if (onStage is not null) await onStage("ratings", timeout.Token);
            var ratings = await DownloadAsync("ratings", RatingsUri,
                (stream, token) => parser.ParseRatingsAsync(stream, filters, MaximumRatings, token), timeout.Token);
            if (onStage is not null) await onStage("basics", timeout.Token);
            var basics = await DownloadAsync("basics", BasicsUri,
                (stream, token) => parser.ParseBasicsAsync(stream, path, filters, ratings.Matches, MaximumCandidateBytes, token), timeout.Token);
            return new ImdbDatasetStagedSnapshot(path, new ImdbDatasetSnapshotResult(
                ratings.RowsScanned, basics.RowsScanned, ratings.Matches.Count, basics.Candidates, basics.CandidateBytes));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"IMDb dataset scan exceeded its {DownloadTimeLimit.TotalMinutes:0}-minute time limit.");
        }
    }

    private async Task<T> DownloadAsync<T>(string dataset, Uri uri, Func<Stream, CancellationToken, Task<T>> parse, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= MaximumAttempts; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/gzip"));
                using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"IMDb {dataset} download failed with HTTP {(int)response.StatusCode} on attempt {attempt}.", null, response.StatusCode);
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var transport = new TransportReadStream(stream, cancellationToken);
                return await parse(transport, cancellationToken);
            }
            catch (HttpRequestException exception) when (IsTransient(exception) && attempt < MaximumAttempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
            catch (HttpRequestException exception)
            {
                throw new HttpRequestException($"IMDb {dataset} download failed on attempt {attempt}"
                    + (exception.StatusCode is { } status ? $" with HTTP {(int)status}." : " due to a network error."), exception, exception.StatusCode);
            }
        }
        throw new InvalidOperationException("IMDb download attempts exhausted.");
    }

    private static bool IsTransient(HttpRequestException exception) =>
        exception.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
        || (int)exception.StatusCode >= 500;

    private sealed class TransportReadStream(Stream inner, CancellationToken cancellationToken) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask().GetAwaiter().GetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            try { return await inner.ReadAsync(buffer, token); }
            catch (IOException exception) { throw new HttpRequestException("IMDb snapshot download was interrupted.", exception); }
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public sealed class ImdbDatasetStagedSnapshot(string path, ImdbDatasetSnapshotResult result) : IAsyncDisposable
{
    public string Path { get; } = path;
    public ImdbDatasetSnapshotResult Result { get; } = result;
    public ValueTask DisposeAsync()
    {
        File.Delete(Path);
        return ValueTask.CompletedTask;
    }
}