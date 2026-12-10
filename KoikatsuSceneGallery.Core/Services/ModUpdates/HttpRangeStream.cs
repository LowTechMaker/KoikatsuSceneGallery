using System.Net;
using System.Net.Http.Headers;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>Thrown by <see cref="HttpRangeStream"/> when the server answers a whole body to a Range request, so callers can fall back to a capped whole download.</summary>
public sealed class RangeNotSupportedException : Exception
{
    public RangeNotSupportedException(Uri url)
        : base($"The server at {url} ignored the Range request.") => Url = url;

    public Uri Url { get; }
}

/// <summary>
/// A read-only, seekable view of a remote file read on demand through HTTP Range requests,
/// so a zip's central directory and a handful of entries can be read without downloading a
/// whole release asset. Blocks are cached with a small LRU, since a zip reader reads the
/// central directory, then seeks back to each entry's local header.
/// </summary>
/// <remarks>
/// The stream does not dispose the <see cref="HttpClient"/> it was opened with. Reads are
/// synchronous (backed by <see cref="HttpClient.Send(HttpRequestMessage, HttpCompletionOption)"/>)
/// so that zip readers that expect a seekable stream work; <see cref="ReadAsync(byte[], int, int, CancellationToken)"/>
/// runs the same work without blocking the caller beyond the network wait.
/// </remarks>
public sealed class HttpRangeStream : Stream
{
    private const int BlockSize = 64 * 1024;
    private const int CacheBlocks = 8;
    private const int MaxRedirects = 5;

    private readonly HttpClient _client;
    private readonly TimeSpan _timeout;
    private readonly LinkedList<(long Index, byte[] Data, int Length)> _cache = new();
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private long _position;
    private int _disposed;

    private HttpRangeStream(HttpClient client, Uri url, long length, TimeSpan timeout)
    {
        _client = client;
        Url = url;
        _length = length;
        _timeout = timeout;
    }

    /// <summary>The final URL the data is read from (after redirects).</summary>
    public Uri Url { get; }

    private readonly long _length;
    public override bool CanRead => Volatile.Read(ref _disposed) == 0;
    public override bool CanSeek => Volatile.Read(ref _disposed) == 0;
    public override bool CanWrite => false;
    public override long Length
    {
        get
        {
            ThrowIfDisposed();
            return _length;
        }
    }

    public override long Position
    {
        get => _position;
        set
        {
            ThrowIfDisposed();
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            _position = value;
        }
    }

    /// <summary>
    /// Opens the remote file. Asks the length with HEAD; when the server does not say, probes
    /// with <c>Range: bytes=0-0</c>. Throws <see cref="RangeNotSupportedException"/> when the
    /// server answers a whole body to a Range probe.
    /// </summary>
    public static Task<HttpRangeStream> OpenAsync(HttpClient client, Uri url, CancellationToken ct)
        => OpenAsync(client, url, Timeout.InfiniteTimeSpan, ct);

    /// <summary>
    /// Opens the remote file, bounding every request (probe and later block reads) by
    /// <paramref name="timeout"/> so a stalled server cannot hang a caller whose
    /// <see cref="HttpClient.Timeout"/> is infinite.
    /// </summary>
    public static async Task<HttpRangeStream> OpenAsync(HttpClient client, Uri url, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(url);

        var finalUrl = url;
        var length = await ProbeLengthAsync(client, url, timeout, ct).ConfigureAwait(false);

        // Resolve the final URL once, so every later read goes straight to the object host.
        using var head = new HttpRequestMessage(HttpMethod.Head, url);
        using var headCts = LinkedTimeout(ct, timeout);
        using var response = await client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, headCts.Token).ConfigureAwait(false);
        if (response.RequestMessage?.RequestUri is { } resolved) finalUrl = resolved;

        return new HttpRangeStream(client, finalUrl, length, timeout);
    }

    private static CancellationTokenSource LinkedTimeout(CancellationToken ct, TimeSpan timeout)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout != Timeout.InfiniteTimeSpan) cts.CancelAfter(timeout);
        return cts;
    }

    private static async Task<long> ProbeLengthAsync(HttpClient client, Uri url, TimeSpan timeout, CancellationToken ct)
    {
        using (var head = new HttpRequestMessage(HttpMethod.Head, url))
        using (var headCts = LinkedTimeout(ct, timeout))
        using (var headResponse = await SendFollowingRedirectsAsync(client, head, headCts.Token).ConfigureAwait(false))
        {
            if (headResponse.IsSuccessStatusCode)
            {
                var headLength = headResponse.Content.Headers.ContentLength;
                if (headLength is { } h) return h;
            }
            else if (headResponse.StatusCode == HttpStatusCode.OK)
            {
                // 2xx without length handled above; anything else falls through to a range probe.
            }
        }

        using var range = new HttpRequestMessage(HttpMethod.Get, url);
        range.Headers.Range = new RangeHeaderValue(0, 0);
        using var rangeCts = LinkedTimeout(ct, timeout);
        using var response = await SendFollowingRedirectsAsync(client, range, rangeCts.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.PartialContent)
            return response.Content.Headers.ContentRange?.Length
                   ?? throw new RangeNotSupportedException(url);
        if (response.StatusCode == HttpStatusCode.OK)
            throw new RangeNotSupportedException(url);
        throw new HttpRequestException($"The server answered {(int)response.StatusCode} to a Range probe for {url}.", null, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendFollowingRedirectsAsync(HttpClient client, HttpRequestMessage request, CancellationToken ct)
    {
        var current = request;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            var response = await client.SendAsync(current, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                var next = location.IsAbsoluteUri ? location : new Uri(current.RequestUri!, location);
                response.Dispose();
                var follow = new HttpRequestMessage(current.Method, next);
                if (current.Method != HttpMethod.Head) follow.Headers.Range = current.Headers.Range;
                if (current.Content is not null) follow.Content = current.Content;
                if (!ReferenceEquals(current, request)) current.Dispose();
                current = follow;
                continue;
            }

            if (!ReferenceEquals(current, request)) current.Dispose();
            return response;
        }
        throw new HttpRequestException($"Too many redirects for {request.RequestUri}.");
    }

    public override int Read(byte[] buffer, int offset, int count)
        => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (offset + count > buffer.Length) throw new ArgumentException("The offset and count exceed the buffer.");
        ThrowIfDisposed();
        if (count == 0 || _position >= _length) return 0;

        var remaining = _length - _position;
        var toRead = (int)Math.Min(count, remaining);
        var read = 0;
        while (read < toRead)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var blockIndex = _position / BlockSize;
            var blockOffset = (int)(_position % BlockSize);
            var (data, length) = await GetBlockAsync(blockIndex, cancellationToken).ConfigureAwait(false);
            var available = Math.Min(length - blockOffset, toRead - read);
            if (available <= 0) break;
            Buffer.BlockCopy(data, blockOffset, buffer, offset + read, available);
            read += available;
            _position += available;
        }
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ThrowIfDisposed();
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0) throw new IOException("Cannot seek before the start of the stream.");
        _position = target;
        return _position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private async Task<(byte[] Data, int Length)> GetBlockAsync(long blockIndex, CancellationToken cancellationToken)
    {
        if (TryGetCached(blockIndex, out var cached)) return cached;

        var block = await FetchBlockAsync(blockIndex, cancellationToken).ConfigureAwait(false);
        _cache.AddFirst((blockIndex, block.Data, block.Length));
        while (_cache.Count > CacheBlocks) _cache.RemoveLast();
        return block;
    }

    private bool TryGetCached(long blockIndex, out (byte[] Data, int Length) block)
    {
        for (var node = _cache.First; node is not null; node = node.Next)
        {
            if (node.Value.Index != blockIndex) continue;
            _cache.Remove(node);
            _cache.AddFirst(node);
            block = (node.Value.Data, node.Value.Length);
            return true;
        }
        block = default;
        return false;
    }

    private async Task<(byte[] Data, int Length)> FetchBlockAsync(long blockIndex, CancellationToken cancellationToken)
    {
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var start = blockIndex * BlockSize;
            var end = Math.Min(start + BlockSize, _length) - 1;
            if (end < start) return (Array.Empty<byte>(), 0);

            using var request = new HttpRequestMessage(HttpMethod.Get, Url);
            request.Headers.Range = new RangeHeaderValue(start, end);
            using var cts = LinkedTimeout(cancellationToken, _timeout);
            // Read the headers first: a 200 (server ignored Range) is rejected before the whole body is
            // buffered into memory, keeping the request bounded by the timeout and the caller's token.
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
                throw new RangeNotSupportedException(Url);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"The server answered {(int)response.StatusCode} reading bytes {start}-{end} of {Url}.", null, response.StatusCode);

            return await ReadBodyAsync(response, cts.Token).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    private static async Task<(byte[] Data, int Length)> ReadBodyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await body.CopyToAsync(buffer, ct).ConfigureAwait(false);
        var bytes = buffer.ToArray();
        return (bytes, bytes.Length);
    }

    // A 206 gives exactly the requested bytes; a 200 (server ignores Range on the block GET too)
    // gives the whole body, which is still correct to slice from the block's start.
    private static (byte[] Data, int Length) ReadBody(HttpResponseMessage response)
    {
        using var body = response.Content.ReadAsStream();
        using var buffer = new MemoryStream();
        body.CopyTo(buffer);
        var bytes = buffer.ToArray();
        return (bytes, bytes.Length);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    protected override void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            if (disposing) _ioGate.Dispose();
            _cache.Clear();
        }
        base.Dispose(disposing);
    }
}
