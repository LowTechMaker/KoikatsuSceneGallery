using System.Net;
using System.Net.Http.Headers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class HttpsEnforcementTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scg-https", Guid.NewGuid().ToString("N"));

    public HttpsEnforcementTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task DirectorySourceReaderRefusesHttpSourceWithoutRequests()
    {
        using var handler = new FakeHttpHandler(_ => TestHttp.Status(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var reader = new HttpDirectorySourceReader(
            new HttpDirectoryCrawler(client, TimeSpan.FromSeconds(5)),
            new RemoteArchiveInspector(client, 1024 * 1024, TimeSpan.FromSeconds(5)));

        var result = await reader.ScanAsync(
            new ModUpdateSource("s", ModUpdateSourceKind.HttpDirectory, "http://example.test/mods/"),
            new InstalledInventory([]),
            new Dictionary<string, DirectoryCacheEntry>(),
            new Dictionary<string, InspectedAsset>(),
            progress: null,
            CancellationToken.None);

        Assert.Empty(result.Artifacts);
        Assert.NotNull(result.Failure);
        Assert.Equal(SourceFailureKind.SchemaError, result.Failure!.Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task DirectoryCrawlerRefusesHttpStartUriWithoutRequests()
    {
        using var handler = new FakeHttpHandler(_ => TestHttp.Status(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var crawler = new HttpDirectoryCrawler(client, TimeSpan.FromSeconds(5));

        var result = await crawler.CrawlAsync(
            new Uri("http://example.test/mods/"),
            new Dictionary<string, DirectoryCacheEntry>(),
            CancellationToken.None);

        Assert.Empty(result.Files);
        Assert.NotNull(result.Failure);
        Assert.Equal(SourceFailureKind.SchemaError, result.Failure!.Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ArchiveInspectorRefusesHttpAssetUrlWithoutRequests()
    {
        using var handler = new FakeHttpHandler(_ => TestHttp.Status(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var inspector = new RemoteArchiveInspector(client, 1024 * 1024, TimeSpan.FromSeconds(5));

        var result = await inspector.InspectAsync(
            "http://example.test/mods/Nami.zipmod",
            "Nami.zipmod",
            AssetGame.Koikatsu,
            "sig",
            new InstalledInventory([]),
            CancellationToken.None);

        Assert.Null(result);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task InstallerRefusesHttpDownloadUrlWithoutRequestsAndKeepsExistingFile()
    {
        var oldPath = Path.Combine(_root, "mods", "Nami v1.0.zipmod");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        var originalBytes = TestArchives.Zipmod("com.example.nami", "1.0", "Nami", "Koikatsu");
        await File.WriteAllBytesAsync(oldPath, originalBytes);

        using var handler = new FakeHttpHandler(_ => TestHttp.Status(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var installer = new ModUpdateInstaller(client, 1024 * 1024, TimeSpan.FromSeconds(5));
        var candidate = new ModUpdateCandidate(
            new InstalledArtifact(ArtifactKind.Zipmod, ModGame.Koikatsu, oldPath, "Nami v1.0.zipmod", "com.example.nami", "1.0", "Nami"),
            new RemoteArtifact("s", ArtifactKind.Zipmod, ModGame.Koikatsu, "com.example.nami", "1.2", "Nami", "Nami v1.2.zipmod",
                new RemoteLocation("http://example.test/Nami%20v1.2.zipmod"), null, [ModGame.Koikatsu]));

        var outcome = await installer.InstallAsync(
            candidate,
            Path.Combine(_root, "backup"),
            Path.Combine(_root, "logs", "mod-updates.jsonl"),
            progress: null,
            CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.Empty(handler.Requests);
        Assert.True(File.Exists(oldPath));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(oldPath));
    }

    [Fact]
    public async Task RedirectHandlerRejectsInitialHttpRequestWithoutCallingInnerHandler()
    {
        using var inner = new FakeHttpHandler(_ => TestHttp.Status(HttpStatusCode.OK));
        using var transport = new HttpsOnlyRedirectHandler(inner);
        using var client = new HttpClient(transport);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://example.test/mods/"));
        Assert.Empty(inner.Requests);
    }

    [Fact]
    public async Task RedirectHandlerRejectsDowngradeRedirectToHttpBeforeRequestingIt()
    {
        using var inner = new FakeHttpHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == "https://example.test/start")
            {
                var redirect = TestHttp.Status(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("http://example.test/insecure");
                return redirect;
            }
            return TestHttp.Status(HttpStatusCode.OK);
        });
        using var transport = new HttpsOnlyRedirectHandler(inner);
        using var client = new HttpClient(transport);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://example.test/start"));
        var only = Assert.Single(inner.Requests);
        Assert.Equal("https://example.test/start", only.Url.AbsoluteUri);
    }

    [Fact]
    public async Task RedirectHandlerFollowsHttpsCrossHostRedirectAndStripsAuthorization()
    {
        using var inner = new FakeHttpHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == "https://api.example.test/release")
            {
                var redirect = TestHttp.Status(HttpStatusCode.RedirectKeepVerb);
                redirect.Headers.Location = new Uri("https://cdn.other.test/asset.zipmod");
                return redirect;
            }
            return TestHttp.Whole("ok"u8.ToArray());
        });
        using var transport = new HttpsOnlyRedirectHandler(inner);
        using var client = new HttpClient(transport);

        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.example.test/release");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "secret-token");
        using var response = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, inner.Requests.Count);
        Assert.Equal("secret-token", inner.Requests[0].Authorization);
        Assert.Null(inner.Requests[1].Authorization);
        Assert.Equal("https://cdn.other.test/asset.zipmod", inner.Requests[1].Url.AbsoluteUri);
    }

    [Fact]
    public async Task RedirectHandlerRejectsTooManyRedirects()
    {
        var hop = 0;
        using var inner = new FakeHttpHandler(_ =>
        {
            hop++;
            var redirect = TestHttp.Status(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri($"https://example.test/hop/{hop}");
            return redirect;
        });
        using var transport = new HttpsOnlyRedirectHandler(inner);
        using var client = new HttpClient(transport);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://example.test/hop/0"));
    }
}
