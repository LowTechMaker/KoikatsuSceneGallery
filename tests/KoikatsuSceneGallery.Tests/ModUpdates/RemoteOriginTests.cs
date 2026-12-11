using System.Net;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

/// <summary>Where each remote file came from, and which processes a plugin targets (phase 197).</summary>
public sealed class RemoteOriginTests
{
    private const string ModGuid = "com.example.nami";

    private static InstalledInventory ZipmodInventory() => new(
    [
        new InstalledArtifact(ArtifactKind.Zipmod, ModGame.Koikatsu,
            "C:/game/mods/Nami v1.0.zipmod", "Nami v1.0.zipmod", ModGuid, "1.0", "Nami"),
    ]);

    private static InstalledInventory PluginInventory(string fileName) => new(
    [
        new InstalledArtifact(ArtifactKind.Plugin, ModGame.Koikatsu,
            "C:/game/BepInEx/plugins/" + fileName, fileName, "com.example.plugin", "1.0", "Plugin"),
    ]);

    // ------------------------------------------------------------------ GitHub

    private static (GitHubSourceReader Reader, FakeHttpHandler Handler) GitHubReader(
        string fullName, string tag, string published, string assetName, byte[] assetBody, string? etag = null)
    {
        var owner = fullName[..fullName.IndexOf('/')];
        var name = fullName[(fullName.IndexOf('/') + 1)..];
        var reposJson = $"[{{\"full_name\":\"{fullName}\",\"pushed_at\":\"2026-12-01T00:00:00Z\",\"archived\":false,\"fork\":false}}]";
        var releaseJson = $$"""
            [{"tag_name":"{{tag}}","published_at":"{{published}}","draft":false,"prerelease":false,
              "assets":[{"id":7,"name":"{{assetName}}","browser_download_url":"https://example.test/a.zipmod","size":{{assetBody.Length}},"updated_at":"2026-12-01T00:00:00Z"}]}]
            """;
        var handler = new FakeHttpHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/users/" + owner + "/repos")
                return request.Headers.TryGetValues("If-None-Match", out var tags) && tags.Contains("\"r\"") && etag is not null
                    ? TestHttp.Status(HttpStatusCode.NotModified)
                    : TestHttp.Json(reposJson, "\"r\"");
            if (path == $"/repos/{owner}/{name}/releases") return TestHttp.Json(releaseJson);
            if (path == $"/repos/{owner}/{name}") return TestHttp.Json($"{{\"full_name\":\"{fullName}\"}}");
            if (request.Method == HttpMethod.Head) return TestHttp.Head(assetBody);
            return TestHttp.Range(request, assetBody);
        });
        var client = new GitHubReleaseClient(
            new GitHubReleaseClientOptions(() => null, "SceneGalleryTests/1.0", TimeSpan.FromSeconds(5)), handler);
        var inspector = new RemoteArchiveInspector(new HttpClient(handler), 50L * 1024 * 1024);
        return (new GitHubSourceReader(client, inspector), handler);
    }

    [Fact]
    public async Task OwnerSourceCarriesTheRepositoryReleaseAndAsset()
    {
        var body = TestArchives.Zipmod(ModGuid, "1.2", "Nami Tattoos", "Koikatsu");
        var (reader, handler) = GitHubReader("IllusionMods/KK_Mods", "r21", "2026-11-01T00:00:00Z",
            "KK_Mods_r21.zipmod", body);

        var result = await reader.ScanAsync(
            new ModUpdateSource("gh", ModUpdateSourceKind.GitHubOwner, "IllusionMods"),
            ZipmodInventory(),
            new Dictionary<string, GitHubCachedResponse>(),
            new Dictionary<string, InspectedAsset>(),
            new Dictionary<string, GitHubRepoScan>(),
            progress: null, CancellationToken.None);

        handler.Dispose();
        var artifact = Assert.Single(result.Artifacts);
        var origin = Assert.IsType<RemoteOrigin>(artifact.Origin);
        Assert.Equal("IllusionMods", origin.Owner);
        Assert.Equal("KK_Mods", origin.Repository);
        Assert.Equal("r21", origin.Release);
        Assert.Equal(DateTimeOffset.Parse("2026-11-01T00:00:00Z"), origin.PublishedAt);
        Assert.Equal("KK_Mods_r21.zipmod", origin.Container);
        Assert.Equal("https://github.com/IllusionMods/KK_Mods/releases/tag/r21", origin.PageUrl);
    }

    [Fact]
    public async Task TagWithASpaceOrHashIsEscapedInThePageUrl()
    {
        var body = TestArchives.Zipmod(ModGuid, "1.2", "Nami Tattoos", "Koikatsu");
        var (reader, handler) = GitHubReader("IllusionMods/KK_Mods", "v1 #2", "2026-11-01T00:00:00Z",
            "KK_Mods.zipmod", body);

        var result = await reader.ScanAsync(
            new ModUpdateSource("gh", ModUpdateSourceKind.GitHubOwner, "IllusionMods"),
            ZipmodInventory(),
            new Dictionary<string, GitHubCachedResponse>(),
            new Dictionary<string, InspectedAsset>(),
            new Dictionary<string, GitHubRepoScan>(),
            progress: null, CancellationToken.None);

        handler.Dispose();
        var origin = Assert.Single(result.Artifacts).Origin!;
        Assert.Equal("https://github.com/IllusionMods/KK_Mods/releases/tag/v1%20%232", origin.PageUrl);
    }

    // ------------------------------------------------------------------ web folder

    [Fact]
    public async Task WebFolderCarriesTheHostAndSubfolderPath()
    {
        var body = TestArchives.Zipmod(ModGuid, "1.2", "Nami Tattoos", "Koikatsu");
        var rootHtml = """
            <html><body><table>
            <tr><td class="indexcolname"><a href="Pack/">Pack/</a></td><td class="indexcollastmod">-</td><td class="indexcolsize">-</td></tr>
            </table></body></html>
            """;
        var packHtml = """
            <html><body><table>
            <tr><td class="indexcolname"><a href="Nami%20v1.2.zipmod">Nami v1.2.zipmod</a></td><td class="indexcollastmod">2026-05-04 10:00</td><td class="indexcolsize">76K</td></tr>
            </table></body></html>
            """;
        using var handler = new FakeHttpHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/download/") return TestHttp.Html(rootHtml);
            if (path == "/download/Pack/") return TestHttp.Html(packHtml);
            if (request.Method == HttpMethod.Head) return TestHttp.Head(body);
            return TestHttp.Range(request, body);
        });
        using var client = new HttpClient(handler);
        var reader = new HttpDirectorySourceReader(
            new HttpDirectoryCrawler(client, TimeSpan.FromSeconds(5)),
            new RemoteArchiveInspector(client, 50L * 1024 * 1024));

        var result = await reader.ScanAsync(
            new ModUpdateSource("web", ModUpdateSourceKind.HttpDirectory, "https://mirror.test/download/"),
            ZipmodInventory(),
            new Dictionary<string, DirectoryCacheEntry>(),
            new Dictionary<string, InspectedAsset>(),
            progress: null, CancellationToken.None);

        var artifact = Assert.Single(result.Artifacts);
        var origin = Assert.IsType<RemoteOrigin>(artifact.Origin);
        Assert.Equal("mirror.test", origin.Owner);
        Assert.Equal("Pack", origin.Repository);
        Assert.Null(origin.Release);
        Assert.Equal(DateTimeOffset.Parse("2026-05-04T10:00:00Z"), origin.PublishedAt);
        Assert.Equal("https://mirror.test/download/", origin.PageUrl);
    }

    [Fact]
    public async Task WebFolderWithoutTrailingSlashStillCarriesOnlyTheSubfolderPath()
    {
        var body = TestArchives.Zipmod(ModGuid, "1.2", "Nami Tattoos", "Koikatsu");
        var rootHtml = """
            <html><body><table>
            <tr><td class="indexcolname"><a href="Pack/">Pack/</a></td><td class="indexcollastmod">-</td><td class="indexcolsize">-</td></tr>
            </table></body></html>
            """;
        var packHtml = """
            <html><body><table>
            <tr><td class="indexcolname"><a href="Nami%20v1.2.zipmod">Nami v1.2.zipmod</a></td><td class="indexcollastmod">2026-05-04 10:00</td><td class="indexcolsize">76K</td></tr>
            </table></body></html>
            """;
        using var handler = new FakeHttpHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/download/") return TestHttp.Html(rootHtml);
            if (path == "/download/Pack/") return TestHttp.Html(packHtml);
            if (request.Method == HttpMethod.Head) return TestHttp.Head(body);
            return TestHttp.Range(request, body);
        });
        using var client = new HttpClient(handler);
        var reader = new HttpDirectorySourceReader(
            new HttpDirectoryCrawler(client, TimeSpan.FromSeconds(5)),
            new RemoteArchiveInspector(client, 50L * 1024 * 1024));

        var scan = await reader.ScanAsync(
            new ModUpdateSource("web", ModUpdateSourceKind.HttpDirectory, "https://mirror.test/download"),
            ZipmodInventory(),
            new Dictionary<string, DirectoryCacheEntry>(),
            new Dictionary<string, InspectedAsset>(),
            progress: null,
            CancellationToken.None);

        var artifact = Assert.Single(scan.Artifacts);
        var origin = Assert.IsType<RemoteOrigin>(artifact.Origin);
        Assert.Equal("mirror.test", origin.Owner);
        Assert.Equal("Pack", origin.Repository);
        Assert.Equal("https://mirror.test/download/", origin.PageUrl);
    }

    // ------------------------------------------------------------------ plugin processes

    [Fact]
    public async Task PluginDllWithTwoBepInProcessesYieldsBothNames()
    {
        var bytes = TestArchives.PluginDll("com.example.two", "Two", "1.2", "Koikatu", "CharaStudio");
        using var handler = new FakeHttpHandler(request => TestHttp.Whole(bytes));
        using var client = new HttpClient(handler);
        var inspector = new RemoteArchiveInspector(client, 50L * 1024 * 1024);

        var inspected = await inspector.InspectAsync(
            "https://example.test/download/Two.dll", "Two.dll", AssetGame.Koikatsu, "sig",
            PluginInventory("Two.dll"), CancellationToken.None);

        var mod = Assert.Single(inspected!.Mods);
        Assert.Equal(new[] { "Koikatu", "CharaStudio" }, mod.Processes);
    }

    [Fact]
    public async Task PluginDllWithoutBepInProcessHasNoProcesses()
    {
        var bytes = TestArchives.PluginDll("com.example.none", "None", "1.2");
        using var handler = new FakeHttpHandler(request => TestHttp.Whole(bytes));
        using var client = new HttpClient(handler);
        var inspector = new RemoteArchiveInspector(client, 50L * 1024 * 1024);

        var inspected = await inspector.InspectAsync(
            "https://example.test/download/None.dll", "None.dll", AssetGame.Koikatsu, "sig",
            PluginInventory("None.dll"), CancellationToken.None);

        var mod = Assert.Single(inspected!.Mods);
        Assert.True(mod.Processes is null || mod.Processes.Count == 0);
    }

    // ------------------------------------------------------------------ cache migration

    [Fact]
    public async Task RepoScanCachedBeforeThisChangeIsRebuiltWithOrigin()
    {
        var body = TestArchives.Zipmod(ModGuid, "1.2", "Nami Tattoos", "Koikatsu");
        var (reader, handler) = GitHubReader("IllusionMods/KK_Mods", "r21", "2026-11-01T00:00:00Z",
            "KK_Mods_r21.zipmod", body);

        var inventory = ZipmodInventory();
        // A scan written by a build that predates origins: fingerprint without the signature version,
        // matching pushed_at, and artifacts without Origin.
        var oldFingerprint = InventoryFingerprint.Of(inventory);
        var staleArtifact = new RemoteArtifact("gh", ArtifactKind.Zipmod, ModGame.Koikatsu, ModGuid, "1.1",
            "Nami", "Nami v1.1.zipmod", new RemoteLocation("https://example.test/old.zipmod"));
        var repoScans = new Dictionary<string, GitHubRepoScan>(StringComparer.OrdinalIgnoreCase)
        {
            ["IllusionMods/KK_Mods"] = new("IllusionMods/KK_Mods",
                DateTimeOffset.Parse("2026-12-01T00:00:00Z"), oldFingerprint, [staleArtifact]),
        };

        var result = await reader.ScanAsync(
            new ModUpdateSource("gh", ModUpdateSourceKind.GitHubOwner, "IllusionMods"),
            inventory,
            new Dictionary<string, GitHubCachedResponse>(),
            new Dictionary<string, InspectedAsset>(),
            repoScans,
            progress: null, CancellationToken.None);

        handler.Dispose();
        var artifact = Assert.Single(result.Artifacts);
        Assert.Equal("1.2", artifact.Version);
        Assert.NotNull(artifact.Origin);
        Assert.Equal("IllusionMods", artifact.Origin!.Owner);
        // The rebuilt scan now carries the new fingerprint and is reused next time.
        Assert.Equal($"{oldFingerprint}|{GitHubRepoScan.SignatureVersion}", repoScans["IllusionMods/KK_Mods"].Fingerprint);
    }

    // ------------------------------------------------------------------ state round-trip

    [Fact]
    public async Task OriginAndProcessesSurviveSaveAndLoad()
    {
        var root = Directory.CreateTempSubdirectory("scg-origin-state");
        try
        {
            var path = Path.Combine(root.FullName, "mod_updates.v1.json");
            var origin = new RemoteOrigin("IllusionMods", "KK_Mods", "r21", DateTimeOffset.Parse("2026-11-01T00:00:00Z"),
                "KK_Mods_r21.zip", "https://github.com/IllusionMods/KK_Mods/releases/tag/r21");
            var installed = new InstalledArtifact(ArtifactKind.Plugin, ModGame.Koikatsu,
                "C:/game/BepInEx/plugins/KK_Plugins.dll", "KK_Plugins.dll", "com.example.plugin", "1.0", "Plugin");
            var remote = new RemoteArtifact("gh", ArtifactKind.Plugin, ModGame.Koikatsu, "com.example.plugin", "1.2",
                "Plugin", "KK_Plugins.dll", new RemoteLocation("https://example.test/KK_Plugins.dll"),
                Origin: origin, Processes: ["Koikatu", "CharaStudio"]);
            var document = new ModUpdateStateDocument(
                ModUpdateStateFile.CurrentSchemaVersion, DateTimeOffset.UtcNow,
                [new ModUpdateCandidate(installed, remote)],
                [new SourceScanResult("gh", [remote])],
                [], [], [], []);

            await ModUpdateStateFile.SaveAsync(path, document, CancellationToken.None);
            var loaded = ModUpdateStateFile.Load(path);

            var loadedOrigin = Assert.Single(loaded.LastUpdates).Remote.Origin!;
            Assert.Equal(("IllusionMods", "KK_Mods", "r21"), (loadedOrigin.Owner, loadedOrigin.Repository, loadedOrigin.Release));
            Assert.Equal(origin.PublishedAt, loadedOrigin.PublishedAt);
            Assert.Equal(new[] { "Koikatu", "CharaStudio" }, Assert.Single(loaded.LastUpdates).Remote.Processes);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void AnOldDocumentWithoutOriginOrProcessesLoads()
    {
        var root = Directory.CreateTempSubdirectory("scg-origin-old");
        try
        {
            var path = Path.Combine(root.FullName, "mod_updates.v1.json");
            const string old = """
                {
                  "schemaVersion": 1,
                  "lastCheckedAt": "2026-12-01T00:00:00+00:00",
                  "lastUpdates": [
                    {
                      "installed": {"kind":0,"game":0,"path":"C:/game/BepInEx/plugins/A.dll","fileName":"A.dll","guid":"com.example.a","version":"1.0","name":"A","enabled":true},
                      "remote": {"sourceId":"gh","kind":0,"game":0,"guid":"com.example.a","version":"1.2","name":"A","fileName":"A.dll","location":{"url":"https://example.test/A.dll"}}
                    }
                  ],
                  "lastSources": [],
                  "gitHubResponses": [],
                  "directories": [],
                  "inspectedAssets": [],
                  "repoScans": []
                }
                """;
            File.WriteAllText(path, old);

            var loaded = ModUpdateStateFile.Load(path);

            var update = Assert.Single(loaded.LastUpdates);
            Assert.Null(update.Remote.Origin);
            Assert.Null(update.Remote.Processes);
            Assert.Equal("1.2", update.Remote.Version);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch (IOException) { }
        }
    }
}
