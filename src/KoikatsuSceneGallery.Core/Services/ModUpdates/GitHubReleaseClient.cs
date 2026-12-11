using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>One repository of a GitHub owner, as the API lists it.</summary>
public sealed record GitHubRepo(string FullName, string Owner, string Name, DateTimeOffset PushedAt, bool Archived, bool Fork)
{
    public static GitHubRepo Of(JsonElement element)
    {
        var fullName = element.GetProperty("full_name").GetString() ?? string.Empty;
        var (owner, name) = SplitFullName(fullName);
        var pushedAt = element.TryGetProperty("pushed_at", out var pushed) && pushed.ValueKind == JsonValueKind.String
                       && DateTimeOffset.TryParse(pushed.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)
            ? when
            : DateTimeOffset.MinValue;
        return new GitHubRepo(
            fullName,
            owner,
            name,
            pushedAt,
            element.TryGetProperty("archived", out var archived) && archived.ValueKind == JsonValueKind.True,
            element.TryGetProperty("fork", out var fork) && fork.ValueKind == JsonValueKind.True);
    }

    private static (string Owner, string Name) SplitFullName(string fullName)
    {
        var slash = fullName.IndexOf('/');
        return slash < 0 ? (fullName, string.Empty) : (fullName[..slash], fullName[(slash + 1)..]);
    }
}

/// <summary>One download attached to a release.</summary>
public sealed record GitHubReleaseAsset(long Id, string Name, string DownloadUrl, long Size, DateTimeOffset UpdatedAt);

/// <summary>A repository's most recent release worth looking at.</summary>
public sealed record GitHubRelease(string TagName, DateTimeOffset PublishedAt, IReadOnlyList<GitHubReleaseAsset> Assets);

/// <summary>The body of a GitHub response and the validators for the next conditional request.</summary>
public sealed record GitHubCachedResponse(string Url, string? ETag, DateTimeOffset? LastModified, string Body, DateTimeOffset FetchedAt);

/// <summary>Thrown by <see cref="GitHubReleaseClient"/> to carry a classified failure up to the reader.</summary>
public sealed class SourceReadException : Exception
{
    public SourceReadException(SourceFailure failure) : base(failure.Message) => Failure = failure;

    public SourceFailure Failure { get; }
}

/// <summary>
/// Settings for <see cref="GitHubReleaseClient"/>. <paramref name="Token"/> is read on every request
/// so a token typed after the client was built takes effect on the next call without a restart.
/// </summary>
public sealed record GitHubReleaseClientOptions(Func<string?> Token, string UserAgent, TimeSpan RequestTimeout);

/// <summary>
/// The slice of the GitHub REST API the update check needs: an owner's repositories, and each
/// repository's latest non-draft, non-prerelease release. Conditional requests (ETag/Last-Modified)
/// keep the unauthenticated 60/hour quota in check, and a 304 reuses the body kept from last time.
/// Every failure is classified into a <see cref="SourceFailureKind"/>; only a confirmed 404 is
/// <see cref="SourceFailureKind.NotFound"/>.
/// </summary>
public sealed class GitHubReleaseClient : IDisposable
{
    private const string AssetsAccept = "application/vnd.github+json";

    private readonly HttpClient _client;
    private readonly Func<string?> _token;
    private readonly string _userAgent;
    private readonly TimeSpan _timeout;

    public GitHubReleaseClient(GitHubReleaseClientOptions options)
        : this(options, CreateHandler())
    {
    }

    internal GitHubReleaseClient(GitHubReleaseClientOptions options, HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handler);
        _token = options.Token;
        _userAgent = options.UserAgent;
        _timeout = options.RequestTimeout;
        _client = new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri("https://api.github.com"),
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue(AssetsAccept));
    }

    private static HttpMessageHandler CreateHandler() => new HttpsOnlyRedirectHandler(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = false,
    });

    /// <summary>Releases this client's <see cref="HttpClient"/>. The handler passed to the internal ctor is disposed too.</summary>
    public void Dispose() => _client.Dispose();

    /// <summary>
    /// Every non-archived, non-fork repository of <paramref name="owner"/>, paging the API until it
    /// runs out. <paramref name="cache"/> maps a URL to the body kept last time; a 304 keeps it.
    /// <paramref name="onCached"/> lets the caller persist any refreshed cache entries.
    /// </summary>
    public async Task<(IReadOnlyList<GitHubRepo> Repos, SourceFailure? Failure)> ListOwnerReposAsync(
        string owner, IDictionary<string, GitHubCachedResponse> cache, CancellationToken ct)
    {
        var repos = new List<GitHubRepo>();
        SourceFailure? failure = null;
        for (var page = 1; page <= 100; page++)
        {
            ct.ThrowIfCancellationRequested();
            var url = $"/users/{Uri.EscapeDataString(owner)}/repos?per_page=100&type=owner&page={page}";
            var result = await GetJsonAsync(url, cache, ct).ConfigureAwait(false);
            if (result.Failure is { } readFailure)
            {
                failure = readFailure;
                break;
            }

            var root = result.Root;
            if (root.ValueKind != JsonValueKind.Array)
            {
                failure = new SourceFailure(SourceFailureKind.SchemaError, $"The repository list for {owner} was not an array.");
                break;
            }

            foreach (var element in root.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var repo = GitHubRepo.Of(element);
                    if (repo.Archived || repo.Fork) continue;
                    repos.Add(repo);
                }
                catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
                {
                    failure = new SourceFailure(SourceFailureKind.SchemaError, $"A repository entry for {owner} was malformed: {ex.Message}");
                }
            }

            if (root.GetArrayLength() < 100) return (repos, failure);
        }
        return (repos, failure);
    }

    /// <summary>
    /// One repository's metadata (its <c>pushed_at</c> gates re-reading its releases), or null when it
    /// does not exist. A 404 is <see cref="SourceFailureKind.NotFound"/>.
    /// </summary>
    public async Task<(GitHubRepo? Repo, SourceFailure? Failure)> GetRepoAsync(
        string owner, string name, IDictionary<string, GitHubCachedResponse> cache, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var url = $"/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(name)}";
        var result = await GetJsonAsync(url, cache, ct).ConfigureAwait(false);
        if (result.Failure is { } failure) return (null, failure);
        if (result.Root.ValueKind != JsonValueKind.Object)
            return (null, new SourceFailure(SourceFailureKind.SchemaError, $"The repository {owner}/{name} was not an object."));
        try
        {
            return (GitHubRepo.Of(result.Root), null);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return (null, new SourceFailure(SourceFailureKind.SchemaError, $"The repository {owner}/{name} was malformed: {ex.Message}"));
        }
    }

    /// <summary>
    /// The newest release of <paramref name="repo"/> that is neither a draft nor a prerelease,
    /// with its assets. Null when the repository has no such release.
    /// </summary>
    public async Task<(GitHubRelease? Release, SourceFailure? Failure)> GetLatestReleaseAsync(
        GitHubRepo repo, IDictionary<string, GitHubCachedResponse> cache, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var url = $"/repos/{repo.Owner}/{repo.Name}/releases?per_page=5";
        var result = await GetJsonAsync(url, cache, ct).ConfigureAwait(false);
        if (result.Failure is { } failure) return (null, failure);

        var root = result.Root;
        if (root.ValueKind != JsonValueKind.Array)
            return (null, new SourceFailure(SourceFailureKind.SchemaError, $"The release list for {repo.FullName} was not an array."));

        GitHubRelease? newest = null;
        DateTimeOffset newestAt = DateTimeOffset.MinValue;
        foreach (var element in root.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (IsTrue(element, "draft") || IsTrue(element, "prerelease")) continue;
                var release = ParseRelease(element);
                if (release.PublishedAt >= newestAt)
                {
                    newest = release;
                    newestAt = release.PublishedAt;
                }
            }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
            {
                return (null, new SourceFailure(SourceFailureKind.SchemaError, $"A release of {repo.FullName} was malformed: {ex.Message}"));
            }
        }
        return (newest, null);
    }

    private static GitHubRelease ParseRelease(JsonElement element)
    {
        var tag = element.GetProperty("tag_name").GetString() ?? string.Empty;
        var published = element.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String
                        && DateTimeOffset.TryParse(p.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)
            ? when
            : DateTimeOffset.MinValue;
        var assets = new List<GitHubReleaseAsset>();
        if (element.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in list.EnumerateArray())
            {
                assets.Add(new GitHubReleaseAsset(
                    asset.TryGetProperty("id", out var id) && id.TryGetInt64(out var assetId) ? assetId : 0,
                    asset.GetProperty("name").GetString() ?? string.Empty,
                    asset.TryGetProperty("browser_download_url", out var url) ? url.GetString() ?? string.Empty : string.Empty,
                    asset.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes) ? bytes : 0,
                    asset.TryGetProperty("updated_at", out var u) && u.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(u.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var updated)
                        ? updated
                        : DateTimeOffset.MinValue));
            }
        }
        return new GitHubRelease(tag, published, assets);
    }

    private static bool IsTrue(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private async Task<(JsonElement Root, SourceFailure? Failure)> GetJsonAsync(
        string url, IDictionary<string, GitHubCachedResponse> cache, CancellationToken ct)
    {
        var result = await GetJsonCoreAsync(url, cache, ct).ConfigureAwait(false);
        return (result.Root, result.Failure);
    }

    private async Task<(JsonElement Root, SourceFailure? Failure)> GetJsonCoreAsync(
        string url, IDictionary<string, GitHubCachedResponse> cache, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (_token() is { Length: > 0 } token)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        cache.TryGetValue(url, out var cached);
        if (cached?.ETag is { Length: > 0 } etag)
            request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        if (cached?.LastModified is { } lastModified)
            request.Headers.IfModifiedSince = lastModified;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_timeout);

        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (default, new SourceFailure(SourceFailureKind.TransientError, $"GitHub did not answer within {_timeout.TotalSeconds:0}s."));
        }
        catch (HttpRequestException ex)
        {
            return (default, new SourceFailure(SourceFailureKind.TransientError, ex.Message));
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
            {
                cache[url] = cached with { FetchedAt = DateTimeOffset.UtcNow };
                return TryParse(cached.Body, out var cachedRoot) ? (cachedRoot, null) : (default, new SourceFailure(SourceFailureKind.SchemaError, $"The cached answer for {url} was not valid JSON."));
            }

            if (ClassifyFailure(response) is { } failure) return (default, failure);

            if (!response.IsSuccessStatusCode)
                return (default, new SourceFailure(SourceFailureKind.TransientError, $"GitHub answered {(int)response.StatusCode} for {url}."));

            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (default, new SourceFailure(SourceFailureKind.TransientError, $"GitHub did not finish the answer for {url} within {_timeout.TotalSeconds:0}s."));
            }
            catch (HttpRequestException ex)
            {
                return (default, new SourceFailure(SourceFailureKind.TransientError, ex.Message));
            }
            var newETag = response.Headers.ETag?.Tag;
            DateTimeOffset? newLastModified = response.Content.Headers.LastModified;
            cache[url] = new GitHubCachedResponse(url, newETag, newLastModified, body, DateTimeOffset.UtcNow);

            if (!TryParse(body, out var root))
                return (default, new SourceFailure(SourceFailureKind.SchemaError, $"GitHub's answer for {url} was not valid JSON."));
            return (root, null);
        }
    }

    private static bool TryParse(string body, out JsonElement root)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            root = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            root = default;
            return false;
        }
    }

    private static SourceFailure? ClassifyFailure(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        if (response.StatusCode == HttpStatusCode.NotFound)
            return new SourceFailure(SourceFailureKind.NotFound, "Not found (404).");

        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            var retryAfter = RetryAfter(response);
            return new SourceFailure(SourceFailureKind.RateLimited, $"GitHub rate limit ({status}).", retryAfter);
        }

        if (status >= 500)
            return new SourceFailure(SourceFailureKind.TransientError, $"GitHub server error ({status}).");

        return null;
    }

    private static DateTimeOffset? RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta) return DateTimeOffset.UtcNow + delta;
        if (response.Headers.RetryAfter?.Date is { } date) return date;
        if (response.Headers.TryGetValues("X-RateLimit-Reset", out var values)
            && long.TryParse(values.FirstOrDefault(), out var resetSeconds))
            return DateTimeOffset.FromUnixTimeSeconds(resetSeconds);
        return null;
    }
}
