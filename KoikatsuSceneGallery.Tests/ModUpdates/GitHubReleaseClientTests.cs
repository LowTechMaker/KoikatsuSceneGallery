using System.Net;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class GitHubReleaseClientTests
{
    private static GitHubReleaseClient Create(FakeHttpHandler handler)
        => new(new GitHubReleaseClientOptions(() => null, "SceneGalleryTests/1.0", TimeSpan.FromSeconds(5)), handler);

    [Fact]
    public async Task ListsOnlyLiveRepositoriesAndReusesEtagBody()
    {
        const string body = """
            [
              {"full_name":"IllusionMods/KK_Plugins","pushed_at":"2026-11-01T10:00:00Z","archived":false,"fork":false},
              {"full_name":"IllusionMods/Old","pushed_at":"2020-01-01T00:00:00Z","archived":true,"fork":false},
              {"full_name":"Someone/Fork","pushed_at":"2021-01-01T00:00:00Z","archived":false,"fork":true}
            ]
            """;
        using var handler = new FakeHttpHandler(request =>
            request.Headers.TryGetValues("If-None-Match", out var values) && values.Contains("\"repos-1\"")
                ? TestHttp.Status(HttpStatusCode.NotModified)
                : TestHttp.Json(body, "\"repos-1\""));
        using var client = Create(handler);
        var cache = new Dictionary<string, GitHubCachedResponse>();

        var first = await client.ListOwnerReposAsync("IllusionMods", cache, CancellationToken.None);
        var second = await client.ListOwnerReposAsync("IllusionMods", cache, CancellationToken.None);

        Assert.Null(first.Failure);
        Assert.Null(second.Failure);
        var repo = Assert.Single(second.Repos);
        Assert.Equal("IllusionMods/KK_Plugins", repo.FullName);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("\"repos-1\"", handler.Requests[1].IfNoneMatch);
    }

    [Fact]
    public async Task MapsRateLimitAndNotFoundAndSchemaErrors()
    {
        using (var rateHandler = new FakeHttpHandler(request =>
               {
                   var response = TestHttp.Status(HttpStatusCode.Forbidden);
                   response.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0");
                   response.Headers.TryAddWithoutValidation("X-RateLimit-Reset", "1900000000");
                   return response;
               }))
        using (var client = Create(rateHandler))
        {
            var result = await client.ListOwnerReposAsync("a", new Dictionary<string, GitHubCachedResponse>(), CancellationToken.None);
            Assert.Equal(SourceFailureKind.RateLimited, result.Failure?.Kind);
            Assert.NotNull(result.Failure?.RetryAfter);
        }

        using (var missingHandler = new FakeHttpHandler(request => TestHttp.Status(HttpStatusCode.NotFound)))
        using (var client = Create(missingHandler))
        {
            var result = await client.GetRepoAsync("a", "b", new Dictionary<string, GitHubCachedResponse>(), CancellationToken.None);
            Assert.Equal(SourceFailureKind.NotFound, result.Failure?.Kind);
        }

        using (var badHandler = new FakeHttpHandler(request => TestHttp.Json("{not json")))
        using (var client = Create(badHandler))
        {
            var result = await client.ListOwnerReposAsync("a", new Dictionary<string, GitHubCachedResponse>(), CancellationToken.None);
            Assert.Equal(SourceFailureKind.SchemaError, result.Failure?.Kind);
        }
    }

    [Fact]
    public async Task ReadsLatestStableReleaseWithAssets()
    {
        const string body = """
            [
              {"tag_name":"draft","published_at":"2026-12-01T00:00:00Z","draft":true,"prerelease":false,"assets":[]},
              {"tag_name":"beta","published_at":"2026-12-02T00:00:00Z","draft":false,"prerelease":true,"assets":[]},
              {"tag_name":"r21","published_at":"2026-11-01T00:00:00Z","draft":false,"prerelease":false,
               "assets":[{"id":7,"name":"KK_BepisPlugins_r21.zip","browser_download_url":"https://example.test/a.zip","size":123,"updated_at":"2026-11-01T01:00:00Z"}]}
            ]
            """;
        using var handler = new FakeHttpHandler(request => TestHttp.Json(body));
        using var client = Create(handler);
        var repo = new GitHubRepo("IllusionMods/KK_BepisPlugins", "IllusionMods", "KK_BepisPlugins", DateTimeOffset.UtcNow, false, false);

        var result = await client.GetLatestReleaseAsync(repo, new Dictionary<string, GitHubCachedResponse>(), CancellationToken.None);

        Assert.Null(result.Failure);
        Assert.Equal("r21", result.Release?.TagName);
        var asset = Assert.Single(result.Release!.Assets);
        Assert.Equal(123, asset.Size);
        Assert.Equal("https://example.test/a.zip", asset.DownloadUrl);
    }

    [Fact]
    public async Task ReadsTokenPerRequestAndOmitsHeaderWhenMissing()
    {
        string? token = null;
        using var handler = new FakeHttpHandler(request => TestHttp.Json("[]"));
        using var client = new GitHubReleaseClient(
            new GitHubReleaseClientOptions(() => token, "SceneGalleryTests/1.0", TimeSpan.FromSeconds(5)), handler);
        var cache = new Dictionary<string, GitHubCachedResponse>();

        await client.ListOwnerReposAsync("a", cache, CancellationToken.None);
        token = "abc123";
        await client.ListOwnerReposAsync("a", cache, CancellationToken.None);
        token = "";
        await client.ListOwnerReposAsync("a", cache, CancellationToken.None);
        token = "second";
        await client.ListOwnerReposAsync("a", cache, CancellationToken.None);

        Assert.Equal(4, handler.Requests.Count);
        Assert.Null(handler.Requests[0].Authorization);
        Assert.Equal("abc123", handler.Requests[1].Authorization);
        Assert.Null(handler.Requests[2].Authorization);
        Assert.Equal("second", handler.Requests[3].Authorization);
    }
}
