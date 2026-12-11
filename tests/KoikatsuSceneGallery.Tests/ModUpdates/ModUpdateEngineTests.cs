using System.Net;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class ModUpdateEngineTests : IDisposable
{
    private const string ModGuid = "com.example.nami";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scg-engine", Guid.NewGuid().ToString("N"));

    public ModUpdateEngineTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task ChecksADirectorySourceCachesItAndReloadsTheLastResult()
    {
        var body = TestArchives.Zipmod(ModGuid, "1.2", "Nami Tattoos", "Koikatsu");
        var html = """
            <html><body><table>
            <tr><td class="indexcolname"><a href="Nami%20v1.2.zipmod">Nami v1.2.zipmod</a></td><td class="indexcollastmod">2026-01-02 10:00</td><td class="indexcolsize">76K</td></tr>
            </table></body></html>
            """;
        var rangeGets = 0;
        using var handler = new FakeHttpHandler(request =>
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            if (path == "/download/")
            {
                return request.Headers.TryGetValues("If-None-Match", out var tags) && tags.Contains("\"dir\"")
                    ? TestHttp.Status(HttpStatusCode.NotModified)
                    : TestHttp.Html(html, "\"dir\"");
            }
            if (path == "/download/Nami v1.2.zipmod")
            {
                if (request.Method == HttpMethod.Head) return TestHttp.Head(body);
                rangeGets++;
                return TestHttp.Range(request, body);
            }
            return TestHttp.Status(HttpStatusCode.NotFound);
        });
        var statePath = Path.Combine(_root, "state", "mod_updates.v1.json");
        using var engine = new ModUpdateEngine(
            new ModUpdateEngineOptions(statePath, () => null, "SceneGalleryTests/1.0", TimeSpan.FromSeconds(5)),
            handler);
        var inventory = new InstalledInventory(
        [
            new InstalledArtifact(ArtifactKind.Zipmod, ModGame.Koikatsu,
                "C:/game/mods/Nami v1.0.zipmod", "Nami v1.0.zipmod", ModGuid, "1.0", "Nami Tattoos"),
        ]);
        ModUpdateSource[] sources =
        [
            new("dir", ModUpdateSourceKind.HttpDirectory, "https://example.test/download/"),
        ];

        var first = await engine.CheckAsync(sources, inventory, progress: null, CancellationToken.None);
        var rangeAfterFirst = rangeGets;
        var second = await engine.CheckAsync(sources, inventory, progress: null, CancellationToken.None);

        var update = Assert.Single(first.Updates);
        Assert.Equal("1.2", update.Remote.Version);
        Assert.Equal(76 * 1024, update.Remote.Size);
        Assert.Null(Assert.Single(first.Sources).Failure);
        Assert.Single(second.Updates);
        Assert.True(File.Exists(statePath));

        Assert.True(rangeAfterFirst > 0);
        Assert.Equal(rangeAfterFirst, rangeGets);
        var reloaded = engine.LoadLastResult();
        Assert.NotNull(reloaded);
        Assert.Single(reloaded!.Updates);
        Assert.Contains(handler.Requests, request => request.IfNoneMatch == "\"dir\"");
    }

    [Fact]
    public async Task ReportsABadSourceWithoutFailingTheCheck()
    {
        using var handler = new FakeHttpHandler(_ => TestHttp.Status(HttpStatusCode.NotFound));
        using var engine = new ModUpdateEngine(
            new ModUpdateEngineOptions(Path.Combine(_root, "state.json"), () => null, "SceneGalleryTests/1.0", TimeSpan.FromSeconds(5)),
            handler);
        ModUpdateSource[] sources =
        [
            new("bad", ModUpdateSourceKind.HttpDirectory, "not a url"),
            new("off", ModUpdateSourceKind.HttpDirectory, "https://example.test/download/", Enabled: false),
        ];

        var result = await engine.CheckAsync(sources, InstalledInventory.Empty, null, CancellationToken.None);

        Assert.Empty(result.Updates);
        var source = Assert.Single(result.Sources);
        Assert.Equal("bad", source.SourceId);
        Assert.Equal(SourceFailureKind.SchemaError, source.Failure?.Kind);
    }
}
