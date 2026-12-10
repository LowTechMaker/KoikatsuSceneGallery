using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class ModUpdateStateFileTests
{
    [Fact]
    public async Task RoundTripsDocument()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scg-modupdates", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "mod_updates.v1.json");
        try
        {
            var installed = new InstalledArtifact(ArtifactKind.Zipmod, ModGame.Koikatsu, "C:/mods/a.zipmod", "a.zipmod", "g", "1.0", "A");
            var remote = new RemoteArtifact("s", ArtifactKind.Zipmod, ModGame.Koikatsu, "g", "2.0", "A", "a.zipmod",
                new RemoteLocation("https://example.test/a.zipmod"), 10, [ModGame.Koikatsu]);
            var document = new ModUpdateStateDocument(
                ModUpdateStateFile.CurrentSchemaVersion,
                DateTimeOffset.Parse("2026-12-01T00:00:00Z"),
                [new ModUpdateCandidate(installed, remote)],
                [new SourceScanResult("s", [remote])],
                [new GitHubCachedResponse("https://api.github.com/x", "\"e\"", null, "[]", DateTimeOffset.UtcNow)],
                [new DirectoryCacheEntry("https://example.test/d/", "\"d\"", null, "<html/>", DateTimeOffset.UtcNow)],
                [new InspectedAsset("https://example.test/a.zipmod", "sig", [new InspectedMod(ArtifactKind.Zipmod, "g", "2.0", "A", remote.Location, ModGame.Koikatsu, [ModGame.Koikatsu])])],
                [new GitHubRepoScan("a/b", DateTimeOffset.UtcNow, "fp", [remote])]);

            await ModUpdateStateFile.SaveAsync(path, document, CancellationToken.None);
            var loaded = ModUpdateStateFile.Load(path);

            Assert.Equal(ModUpdateStateFile.CurrentSchemaVersion, loaded.SchemaVersion);
            var update = Assert.Single(loaded.LastUpdates);
            Assert.Equal("2.0", update.Remote.Version);
            Assert.Equal("g", update.Installed.Guid);
            Assert.Single(loaded.GitHubResponses);
            Assert.Single(loaded.Directories);
            Assert.Single(loaded.InspectedAssets);
            Assert.Single(loaded.RepoScans);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CorruptOrMissingFileLoadsEmpty()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scg-modupdates", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "mod_updates.v1.json");
        try
        {
            var missing = ModUpdateStateFile.Load(path);
            Assert.Empty(missing.LastUpdates);
            Assert.Empty(missing.LastSources);

            Directory.CreateDirectory(directory);
            File.WriteAllText(path, "{ not json");
            var loaded = ModUpdateStateFile.Load(path);
            Assert.Empty(loaded.LastUpdates);
            Assert.Empty(loaded.LastSources);
            Assert.Null(loaded.LastCheckedAt);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
