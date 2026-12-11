using System.Net;
using System.Text;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

/// <summary>
/// Regression tests for the review findings (#1-#9, #11-#13). Each test fails against the code as it
/// was before the fix and passes after it.
/// </summary>
public sealed class ModUpdatesReviewFixesTests : IDisposable
{
    private const string ModGuid = "com.example.nami";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scg-review", Guid.NewGuid().ToString("N"));

    public ModUpdatesReviewFixesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static InstalledArtifact InstalledZipmod(string path, string version = "1.0")
        => new(ArtifactKind.Zipmod, ModGame.Koikatsu, path, Path.GetFileName(path), ModGuid, version, "Nami");

    private static RemoteArtifact RemoteZipmod(string url, string fileName, string version = "1.2")
        => new("s", ArtifactKind.Zipmod, ModGame.Koikatsu, ModGuid, version, "Nami", fileName,
            new RemoteLocation(url), null, [ModGame.Koikatsu]);

    // #1: once the old file has been backed up, a cancellation during the final move must still put the
    // original back. Before the fix, RestoreAsync was handed the already-cancelled token, so the move
    // back threw at once and the original was lost. The seam cancels the token at the very final move,
    // after the backup and old-file removal, then throws OperationCanceledException from that move.
    [Fact]
    public async Task CancellationAfterBackupRestoresTheOriginalFile()
    {
        var oldPath = Path.Combine(_root, "mods", "Nami v1.0.zipmod");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        var oldBytes = TestArchives.Zipmod(ModGuid, "1.0", "Nami", "Koikatsu");
        await File.WriteAllBytesAsync(oldPath, oldBytes);

        using var cts = new CancellationTokenSource();
        using var handler = new FakeHttpHandler(_ => TestHttp.Whole(TestArchives.Zipmod(ModGuid, "1.2", "Nami", "Koikatsu")));
        var installer = new ModUpdateInstaller(new HttpClient(handler), 50L * 1024 * 1024)
        {
            FinalMoveOverride = (_, _) =>
            {
                // Cancel exactly when the final move runs: the old file was already backed up and removed.
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.InstallAsync(
            new ModUpdateCandidate(InstalledZipmod(oldPath), RemoteZipmod("https://example.test/new.zipmod", "Nami v1.2.zipmod")),
            Path.Combine(_root, "backup"), Path.Combine(_root, "log.jsonl"),
            null, cts.Token));

        Assert.True(File.Exists(oldPath), "the original file must be restored on cancellation");
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(oldPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(oldPath)!, "*.sgtmp"));
    }

    // #1 (clash): when the renamed target already exists, it is moved aside too; if the install then
    // fails, that clashing file must be put back, not left in the backup folder.
    [Fact]
    public async Task FailedInstallRestoresAClashFileItMovedAside()
    {
        var oldPath = Path.Combine(_root, "mods", "Nami v1.0.zipmod");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        await File.WriteAllBytesAsync(oldPath, TestArchives.Zipmod(ModGuid, "1.0", "Nami", "Koikatsu"));

        // The renamed target exists (an unrelated file with the same name). The download succeeds and
        // verifies, so the clash file is moved aside; then the final move is forced to fail so the clash
        // restore path runs.
        var clashPath = Path.Combine(_root, "mods", "Nami v1.2.zipmod");
        var clashBytes = Encoding.UTF8.GetBytes("unrelated clashing file");
        await File.WriteAllBytesAsync(clashPath, clashBytes);

        var installer = new ModUpdateInstaller(
            new HttpClient(new FakeHttpHandler(_ => TestHttp.Whole(TestArchives.Zipmod(ModGuid, "1.2", "Nami", "Koikatsu")))),
            50L * 1024 * 1024)
        {
            FinalMoveOverride = (_, _) => throw new IOException("simulated final move failure"),
        };

        var outcome = await installer.InstallAsync(
            new ModUpdateCandidate(InstalledZipmod(oldPath), RemoteZipmod("https://example.test/new.zipmod", "Nami v1.2.zipmod")),
            Path.Combine(_root, "backup"), Path.Combine(_root, "log.jsonl"), null, CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.True(File.Exists(oldPath));
        // The clashing file that was moved aside must be put back (not left in the backup folder).
        Assert.True(File.Exists(clashPath), "the moved-aside clash file must be restored");
        Assert.Equal(clashBytes, await File.ReadAllBytesAsync(clashPath));
    }

    // #2: a remote file name of ".." (Path.GetFileName("a/..") == "..") must be rejected, and nothing
    // written outside the target directory.
    [Theory]
    [InlineData("a/..")]
    [InlineData("../evil.zipmod")]
    [InlineData("..")]
    [InlineData("bad\u0000name.zipmod")]
    public async Task RejectsRemoteFileNamesThatWouldEscapeTheDirectory(string remoteName)
    {
        var oldPath = Path.Combine(_root, "mods", "Nami v1.0.zipmod");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        await File.WriteAllBytesAsync(oldPath, TestArchives.Zipmod(ModGuid, "1.0", "Nami", "Koikatsu"));

        var installer = new ModUpdateInstaller(new HttpClient(new FakeHttpHandler(_ => TestHttp.Whole(TestArchives.Zipmod(ModGuid, "1.2", "Nami", "Koikatsu")))), 50L * 1024 * 1024);
        var outcome = await installer.InstallAsync(
            new ModUpdateCandidate(InstalledZipmod(oldPath), RemoteZipmod("https://example.test/new.zipmod", remoteName)),
            Path.Combine(_root, "backup"), Path.Combine(_root, "log.jsonl"), null, CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.True(File.Exists(oldPath));
        Assert.False(File.Exists(Path.Combine(_root, "evil.zipmod")));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(oldPath)!, "*.sgtmp"));
    }

    // #3: a generic (multi-game) zipmod asset must not be pinned to Koikatsu; it must be offered to a
    // KoikatsuSunshine install whose manifest allows Sunshine.
    [Fact]
    public async Task OffersAGenericMultiGameZipmodToKoikatsuSunshine()
    {
        var data = TestArchives.Zipmod(ModGuid, "1.2", "Nami", "Koikatsu", "KoikatsuSunshine");
        using var handler = new FakeHttpHandler(request =>
            request.Method == HttpMethod.Head ? TestHttp.Head(data) : TestHttp.Range(request, data));
        using var client = new HttpClient(handler);
        var inspector = new RemoteArchiveInspector(client, 50L * 1024 * 1024);

        var inventory = new InstalledInventory(
        [
            new InstalledArtifact(ArtifactKind.Zipmod, ModGame.KoikatsuSunshine,
                "C:/s/mods/Nami v1.0.zipmod", "Nami v1.0.zipmod", ModGuid, "1.0", "Nami"),
        ]);

        var inspected = await inspector.InspectAsync(
            "https://example.test/Nami.zipmod", "Nami.zipmod", AssetGame.Generic, "sig", inventory, CancellationToken.None);

        Assert.NotNull(inspected);
        var mod = Assert.Single(inspected!.Mods);
        Assert.Null(mod.Game); // not pinned to a single game
        Assert.Contains(ModGame.KoikatsuSunshine, mod.SupportedGames!);

        var remote = new RemoteArtifact("s", ArtifactKind.Zipmod, mod.Game, mod.Guid, mod.Version!, mod.Name,
            "Nami.zipmod", mod.Location, null, mod.SupportedGames);
        var update = Assert.Single(ModUpdateComparer.Compare(inventory, [new SourceScanResult("s", [remote])]));
        Assert.Equal(ModGuid, update.Remote.Guid);
    }

    // #4: a mod installed after an asset was inspected must show up on the next check (the inspected
    // asset cache must be re-keyed by the inventory fingerprint).
    [Fact]
    public async Task NewlyInstalledModInAnAlreadyInspectedBundleIsOfferedNextCheck()
    {
        const string guid2 = "com.example.zoro";
        var bundle = TestArchives.Zip(
            ("mods/Nami v1.2.zipmod", TestArchives.Zipmod(ModGuid, "1.2", "Nami", "Koikatsu")),
            ("mods/Zoro v2.0.zipmod", TestArchives.Zipmod(guid2, "2.0", "Zoro", "Koikatsu")));
        var html = """
            <html><body><table>
            <tr><td class="indexcolname"><a href="bundle.zip">bundle.zip</a></td><td class="indexcollastmod">2026-01-02 10:00</td><td class="indexcolsize">3K</td></tr>
            </table></body></html>
            """;
        using var handler = new FakeHttpHandler(request =>
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            if (path == "/download/") return TestHttp.Html(html);
            if (path == "/download/bundle.zip")
                return request.Method == HttpMethod.Head ? TestHttp.Head(bundle) : TestHttp.Range(request, bundle);
            return TestHttp.Status(HttpStatusCode.NotFound);
        });
        var statePath = Path.Combine(_root, "state.json");
        using var engine = new ModUpdateEngine(
            new ModUpdateEngineOptions(statePath, () => null, "SceneGalleryTests/1.0", TimeSpan.FromSeconds(5)),
            handler);
        ModUpdateSource[] sources = [new("dir", ModUpdateSourceKind.HttpDirectory, "https://example.test/download/")];

        // First check: only Nami is installed, so only Nami's entry is extracted and cached.
        var onlyNami = new InstalledInventory(
        [
            new InstalledArtifact(ArtifactKind.Zipmod, ModGame.Koikatsu, "C:/g/mods/Nami v1.0.zipmod", "Nami v1.0.zipmod", ModGuid, "1.0", "Nami"),
        ]);
        var first = await engine.CheckAsync(sources, onlyNami, null, CancellationToken.None);
        Assert.Contains(first.Updates, u => u.Remote.Guid == ModGuid);
        Assert.DoesNotContain(first.Updates, u => u.Remote.Guid == guid2);

        // Second check: Zoro was installed too; the same asset must now be re-inspected and offer Zoro.
        var both = new InstalledInventory(
        [
            new InstalledArtifact(ArtifactKind.Zipmod, ModGame.Koikatsu, "C:/g/mods/Nami v1.0.zipmod", "Nami v1.0.zipmod", ModGuid, "1.0", "Nami"),
            new InstalledArtifact(ArtifactKind.Zipmod, ModGame.Koikatsu, "C:/g/mods/Zoro v1.0.zipmod", "Zoro v1.0.zipmod", guid2, "1.0", "Zoro"),
        ]);
        var second = await engine.CheckAsync(sources, both, null, CancellationToken.None);
        Assert.Contains(second.Updates, u => u.Remote.Guid == guid2);
    }

    // #6: the whole-download fallback (a server that ignores Range) must enforce the size cap by failing
    // (IOException caught to "nothing to offer") instead of buffering the whole oversized body.
    [Fact]
    public async Task WholeDownloadFallbackEnforcesTheSizeCap()
    {
        // A server that answers HEAD normally, then every GET with 200 (ignoring Range) carrying a body
        // larger than the cap. The range probe sees 200 -> RangeNotSupportedException -> whole-download
        // fallback, which must throw on the declared length and be caught to null.
        var big = new byte[64 * 1024];
        using var handler = new FakeHttpHandler(request =>
            request.Method == HttpMethod.Head ? TestHttp.Head(big) : TestHttp.Whole(big));
        using var client = new HttpClient(handler);
        var inspector = new RemoteArchiveInspector(client, 4 * 1024); // 4 KB cap, body is 64 KB

        var inventory = new InstalledInventory([InstalledZipmod("C:/g/mods/Nami v1.0.zipmod")]);
        var inspected = await inspector.InspectAsync(
            "https://example.test/Nami.zipmod", "Nami.zipmod", AssetGame.Koikatsu, "sig", inventory, CancellationToken.None);

        // The oversized body must not be parsed; it is refused by the cap and turned into "nothing".
        Assert.True(inspected is null || inspected.Mods.Count == 0);
    }

    // #5: a Range block GET must not behave as if the whole body were buffered before the 200 check.
    // A server answering 200 to a block GET must raise RangeNotSupportedException (caught to a fallback),
    // not silently stream the whole body into a block buffer.
    [Fact]
    public async Task A200OnABlockGetRaisesRangeNotSupported()
    {
        var data = SameSample(256 * 1024);
        using var handler = new FakeHttpHandler(request =>
            request.Method == HttpMethod.Head ? TestHttp.Head(data) : TestHttp.Whole(data));
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        await using var stream = await HttpRangeStream.OpenAsync(
            client, new Uri("https://example.test/a.zip"), TimeSpan.FromSeconds(5), CancellationToken.None);

        var buffer = new byte[256];
        await Assert.ThrowsAsync<RangeNotSupportedException>(
            () => stream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None));
    }

    // #7a: a directory listing that redirects off-origin must not feed foreign content into the results.
    // The handler simulates that a real HttpClient exposed the final URI through RequestMessage: the
    // request's own RequestUri stays on-origin, only the response's RequestMessage points elsewhere.
    [Fact]
    public async Task DoesNotFollowAnOffOriginRedirectFromADirectoryListing()
    {
        var offHtml = """
            <html><body><table>
            <tr><td class="indexcolname"><a href="Foreign.zipmod">Foreign.zipmod</a></td><td class="indexcollastmod">2026-01-02 10:00</td><td class="indexcolsize">1K</td></tr>
            </table></body></html>
            """;
        using var handler = new FakeHttpHandler(request =>
        {
            // The request is for the on-origin folder, but the response carries a RequestMessage whose URI
            // is off-origin (the shape HttpClient gives after following a redirect).
            var response = TestHttp.Html(offHtml);
            response.RequestMessage = new HttpRequestMessage(request.Method, "https://other.test/mirror/list/");
            return response;
        });
        using var client = new HttpClient(handler);
        var crawler = new HttpDirectoryCrawler(client, TimeSpan.FromSeconds(5));

        var result = await crawler.CrawlAsync(
            new Uri("https://example.test/download/"), new Dictionary<string, DirectoryCacheEntry>(), CancellationToken.None);

        // Without the guard, Foreign.zipmod (from the foreign body) would be collected and, if a file,
        // offered as an update.
        Assert.DoesNotContain(result.Files, f => f.Name.Contains("Foreign", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(result.Failure);
    }

    // #7b: a failure while reading the listing body (here a 500 mid-read) becomes a SourceFailure, not
    // an escaping exception.
    [Fact]
    public async Task BodyReadFailureBecomesASourceFailure()
    {
        using var handler = new ThrowingBodyHandler();
        using var client = new HttpClient(handler);
        var crawler = new HttpDirectoryCrawler(client, TimeSpan.FromSeconds(5));

        var result = await crawler.CrawlAsync(
            new Uri("https://example.test/download/"), new Dictionary<string, DirectoryCacheEntry>(), CancellationToken.None);

        Assert.Empty(result.Files);
        Assert.NotNull(result.Failure);
        Assert.Equal(SourceFailureKind.TransientError, result.Failure!.Kind);
    }

    // #9: two installed copies of one GUID yield at most one candidate, targeting the newest copy.
    [Fact]
    public void DuplicateInstalledCopiesYieldAtMostOneCandidate()
    {
        var older = new InstalledArtifact(ArtifactKind.Zipmod, ModGame.Koikatsu,
            "C:/g/mods/Nami v1.0.zipmod", "Nami v1.0.zipmod", ModGuid, "1.0", "Nami");
        var newer = new InstalledArtifact(ArtifactKind.Zipmod, ModGame.Koikatsu,
            "C:/g/mods/Nami v1.2.zipmod", "Nami v1.2.zipmod", ModGuid, "1.2", "Nami");
        var inventory = new InstalledInventory([older, newer]);

        var remote = new RemoteArtifact("s", ArtifactKind.Zipmod, ModGame.Koikatsu, ModGuid, "1.3", "Nami",
            "Nami v1.3.zipmod", new RemoteLocation("https://example.test/Nami v1.3.zipmod"), null, [ModGame.Koikatsu]);

        var update = Assert.Single(ModUpdateComparer.Compare(inventory, [new SourceScanResult("s", [remote])]));
        Assert.Equal("1.2", update.Installed.Version);
        Assert.Equal(newer.Path, update.Installed.Path);
    }

    // #11: caller cancellation aborts an in-flight range read promptly (before the per-request timeout).
    [Fact]
    public async Task CallerCancellationAbortsAnInFlightRangeRead()
    {
        var data = SameSample(200_000);
        using var handler = new SlowRangeHandler(data);
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        await using var stream = await HttpRangeStream.OpenAsync(client, new Uri("https://example.test/a.zip"), TimeSpan.FromSeconds(30), CancellationToken.None);

        using var cts = new CancellationTokenSource();
        var buffer = new byte[16];
        cts.CancelAfter(TimeSpan.FromMilliseconds(100));

        var started = DateTime.UtcNow;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => stream.ReadAsync(buffer, 0, buffer.Length, cts.Token));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
    }

    // #12: a GitHub repo source that the user names explicitly must be read even if it is a fork.
    [Fact]
    public async Task ReadsAnExplicitForkRepositorySource()
    {
        var body = TestArchives.Zipmod(ModGuid, "1.2", "Nami", "Koikatsu");
        using var handler = new FakeHttpHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/repos/someone/nami-fork")
                return TestHttp.Json("""{"full_name":"someone/nami-fork","pushed_at":"2026-01-01T00:00:00Z","archived":false,"fork":true}""");
            if (path.StartsWith("/repos/someone/nami-fork/releases"))
                return TestHttp.Json($$"""
                    [{"tag_name":"v1.2","published_at":"2026-01-02T00:00:00Z","draft":false,"prerelease":false,
                      "assets":[{"id":1,"name":"Nami.zipmod","browser_download_url":"{{bodyUrl}}","size":{{body.Length}},"updated_at":"2026-01-02T00:00:00Z"}]}]
                    """);
            if (path == new Uri(bodyUrl).AbsolutePath)
                return request.Method == HttpMethod.Head ? TestHttp.Head(body) : TestHttp.Range(request, body);
            return TestHttp.Status(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        using var gh = new GitHubReleaseClient(new GitHubReleaseClientOptions(() => null, "SceneGalleryTests/1.0", TimeSpan.FromSeconds(5)), handler);
        var inspector = new RemoteArchiveInspector(client, 50L * 1024 * 1024);
        var reader = new GitHubSourceReader(gh, inspector);
        var inventory = new InstalledInventory([InstalledZipmod("C:/g/mods/Nami v1.0.zipmod")]);

        var result = await reader.ScanAsync(
            new ModUpdateSource("gh", ModUpdateSourceKind.GitHubRepo, "someone/nami-fork"),
            inventory,
            new Dictionary<string, GitHubCachedResponse>(),
            new Dictionary<string, InspectedAsset>(),
            new Dictionary<string, GitHubRepoScan>(),
            null,
            CancellationToken.None);

        Assert.Null(result.Failure);
        Assert.Contains(result.Artifacts, a => a.Guid == ModGuid && a.Version == "1.2");
    }

    // #13: the crawler uses the size parsed from an Apache listing row (the same SizeRegex the parser
    // applies) instead of re-scanning the body for a </tr> the nginx <pre> form lacks.
    [Fact]
    public async Task UsesTheParsedSizeFromAnApacheListingRow()
    {
        var html = """
            <html><body><table>
            <tr><td class="indexcolname"><a href="Nami%20v1.2.zipmod">Nami v1.2.zipmod</a></td><td class="indexcollastmod">2026-01-02 10:00</td><td class="indexcolsize">76K</td></tr>
            </table></body></html>
            """;
        using var handler = new FakeHttpHandler(_ => TestHttp.Html(html));
        using var client = new HttpClient(handler);
        var crawler = new HttpDirectoryCrawler(client, TimeSpan.FromSeconds(5));

        var result = await crawler.CrawlAsync(
            new Uri("https://example.test/download/"), new Dictionary<string, DirectoryCacheEntry>(), CancellationToken.None);

        var file = Assert.Single(result.Files);
        Assert.Equal(76 * 1024, file.Size);
    }

    private static byte[] SameSample(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++) data[i] = (byte)(i % 251);
        return data;
    }

    private const string bodyUrl = "https://example.test/assets/Nami.zipmod";

    // A handler whose 200 response body throws while being read.
    private sealed class ThrowingBodyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new FailingContent() });

        private sealed class FailingContent : HttpContent
        {
            protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
                => throw new HttpRequestException("the connection was reset mid-body");
            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }
        }
    }

    // A handler that answers HEAD immediately but stalls a block GET until cancelled.
    private sealed class SlowRangeHandler(byte[] data) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Head) return TestHttp.Head(data);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return TestHttp.Range(request, data);
        }
    }
}
