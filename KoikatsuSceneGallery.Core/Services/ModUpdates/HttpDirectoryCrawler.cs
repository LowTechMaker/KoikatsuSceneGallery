using System.Net;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>One file found by <see cref="HttpDirectoryCrawler"/>.</summary>
public sealed record DirectoryFile(Uri Url, string Name, long? Size, DateTimeOffset? LastModified);

/// <summary>One directory listing's cached parse: the validators for the next conditional request and the entries.</summary>
public sealed record DirectoryCacheEntry(string Url, string? ETag, DateTimeOffset? LastModified, string Body, DateTimeOffset FetchedAt);

public sealed record DirectoryCrawlResult(IReadOnlyList<DirectoryFile> Files, SourceFailure? Failure);

/// <summary>The outcome of reading one directory: the parse and whether the server said it was unchanged.</summary>
internal sealed record DirectoryRead(string Body, string? ETag, DateTimeOffset? LastModified, bool NotModified);

/// <summary>
/// Walks an HTTP server's directory listing (Apache or nginx autoindex) below a start URL, staying on
/// the same host and under the start's path, collecting the mod files it finds. Breadth-first with a
/// small bound on concurrency, depth and the number of folders; a folder that cannot be read does not
/// stop the rest — its first failure is reported alongside the files that were found.
/// </summary>
public sealed class HttpDirectoryCrawler
{
    private const int MaxDepth = 6;
    private const int MaxDirectories = 2000;
    private const int Concurrency = 4;

    private readonly HttpClient _client;
    private readonly TimeSpan _timeout;

    public HttpDirectoryCrawler(HttpClient client, TimeSpan timeout)
    {
        _client = client;
        _timeout = timeout;
    }

    public async Task<DirectoryCrawlResult> CrawlAsync(
        Uri start, IDictionary<string, DirectoryCacheEntry> cache, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(cache);

        if (!HttpsOnlyRedirectHandler.IsHttps(start))
            return new DirectoryCrawlResult([], new SourceFailure(SourceFailureKind.SchemaError,
                $"The source location '{start}' must use HTTPS."));

        if (!start.AbsoluteUri.EndsWith('/'))
            start = new Uri(start.AbsoluteUri + "/");
        var prefix = start.AbsolutePath;

        var files = new List<DirectoryFile>();
        SourceFailure? failure = null;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { start.AbsoluteUri };
        var frontier = new Queue<(Uri Url, int Depth)>();
        frontier.Enqueue((start, 0));

        while (frontier.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var batch = new List<(Uri Url, int Depth)>();
            while (batch.Count < Concurrency && frontier.Count > 0)
                batch.Add(frontier.Dequeue());

            var results = await Task.WhenAll(batch.Select(item => ReadDirectoryAsync(item.Url, start, cache, ct))).ConfigureAwait(false);
            for (var i = 0; i < results.Length; i++)
            {
                var (url, depth) = batch[i];
                var result = results[i];
                if (result.Failure is { } readFailure)
                {
                    // A dead link to a subfolder is not a broken source; a missing root or any other
                    // failure is reported while the rest of the listing is still used.
                    if (readFailure.Kind != SourceFailureKind.NotFound || url == start)
                        failure ??= readFailure;
                    continue;
                }
                if (result.Read is not { } read) continue;

                foreach (var entry in AutoIndexParser.Parse(read.Body, url))
                {
                    ct.ThrowIfCancellationRequested();
                    Uri target;
                    try { target = new Uri(url, entry.Href); }
                    catch (UriFormatException) { continue; }

                    if (!SameOrigin(target, start) || !target.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (entry.IsDirectory)
                    {
                        if (depth + 1 > MaxDepth) continue;
                        if (visited.Count >= MaxDirectories) continue;
                        if (!target.AbsoluteUri.EndsWith('/')) target = new Uri(target.AbsoluteUri + "/");
                        if (visited.Add(target.AbsoluteUri)) frontier.Enqueue((target, depth + 1));
                    }
                    else if (IsModFile(entry.Name))
                    {
                        files.Add(new DirectoryFile(target, entry.Name, entry.Size ?? EntrySize(read.Body, entry), entry.LastModified));
                    }
                }
            }
        }

        return new DirectoryCrawlResult(files, failure);
    }

    private static long? EntrySize(string body, AutoIndexEntry entry)
    {
        // Re-derive the size from the raw row: the Apache/nginx listing puts the size in the <td> after the link.
        var marker = $"href=\"{WebUtility.HtmlEncode(entry.Href)}\"";
        var index = body.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            marker = $"href=\"{entry.Href}\"";
            index = body.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        }
        if (index < 0) return null;
        var rowEnd = body.IndexOf("</tr>", index, StringComparison.OrdinalIgnoreCase);
        var row = rowEnd < 0 ? body[index..] : body[index..rowEnd];
        var cells = System.Text.RegularExpressions.Regex.Matches(row, @">(?<v>[^<]+)<");
        // The last text cell of an autoindex row is the size (Apache) or "-"/bytes (nginx).
        for (var c = cells.Count - 1; c >= 0; c--)
        {
            var text = cells[c].Groups["v"].Value.Trim();
            if (text.Length == 0) continue;
            if (char.IsDigit(text[0]) || text == "-")
                return AutoIndexParser.ParseSize(text);
        }
        return null;
    }

    private async Task<(Uri Url, DirectoryRead? Read, SourceFailure? Failure)> ReadDirectoryAsync(
        Uri url, Uri start, IDictionary<string, DirectoryCacheEntry> cache, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        cache.TryGetValue(url.AbsoluteUri, out var cached);
        if (cached?.ETag is { Length: > 0 } etag) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        if (cached?.LastModified is { } lastModified) request.Headers.IfModifiedSince = lastModified;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_timeout);
        var (message, fetchFailure) = await SendAsync(request, timeout.Token, ct, url);
        if (fetchFailure is not null || message is null) return (url, null, fetchFailure);
        using (message)
        {
        // A redirect that left the source's origin must not feed foreign content into the results.
        if (message.RequestMessage?.RequestUri is { } finalUri && !SameOrigin(finalUri, start))
            return (url, null, new SourceFailure(SourceFailureKind.TransientError, $"{url} redirected off-origin to {finalUri}."));

        if (message.StatusCode == HttpStatusCode.NotModified && cached is not null)
        {
            cache[url.AbsoluteUri] = cached with { FetchedAt = DateTimeOffset.UtcNow };
            return (url, new DirectoryRead(cached.Body, cached.ETag, cached.LastModified, NotModified: true), null);
        }
        if (message.StatusCode == HttpStatusCode.NotFound)
            return (url, null, new SourceFailure(SourceFailureKind.NotFound, $"{url} was not found (404)."));
        if (message.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            return (url, null, new SourceFailure(SourceFailureKind.RateLimited, $"{url} refused ({message.StatusCode})."));
        if (!message.IsSuccessStatusCode)
            return (url, null, new SourceFailure(SourceFailureKind.TransientError, $"{url} answered {(int)message.StatusCode}."));

        string body;
        try
        {
            body = await message.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (url, null, new SourceFailure(SourceFailureKind.TransientError, $"{url} did not answer within {_timeout.TotalSeconds:0}s."));
        }
        catch (HttpRequestException ex)
        {
            return (url, null, new SourceFailure(SourceFailureKind.TransientError, ex.Message));
        }

        var freshETag = message.Headers.ETag?.Tag;
        DateTimeOffset? lm = message.Content.Headers.LastModified;
        cache[url.AbsoluteUri] = new DirectoryCacheEntry(url.AbsoluteUri, freshETag, lm, body, DateTimeOffset.UtcNow);
        return (url, new DirectoryRead(body, freshETag, lm, NotModified: false), null);
        }
    }

    // Sends the request; the connection/handshake failures and stalling-server timeout become a failure
    // value instead of escaping, so one bad folder never throws out of the crawl.
    private async Task<(HttpResponseMessage? Message, SourceFailure? Failure)> SendAsync(
        HttpRequestMessage request, CancellationToken boundedToken, CancellationToken ct, Uri url)
    {
        try
        {
            var message = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, boundedToken).ConfigureAwait(false);
            return (message, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, new SourceFailure(SourceFailureKind.TransientError, $"{url} did not answer within {_timeout.TotalSeconds:0}s."));
        }
        catch (HttpRequestException ex)
        {
            return (null, new SourceFailure(SourceFailureKind.TransientError, ex.Message));
        }
    }

    private static bool SameOrigin(Uri target, Uri start)
        => string.Equals(target.Scheme, start.Scheme, StringComparison.OrdinalIgnoreCase)
           && string.Equals(target.Host, start.Host, StringComparison.OrdinalIgnoreCase)
           && target.Port == start.Port;

    private static bool IsModFile(string name)
        => name.EndsWith(".zipmod", StringComparison.OrdinalIgnoreCase)
           || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
           || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
}
