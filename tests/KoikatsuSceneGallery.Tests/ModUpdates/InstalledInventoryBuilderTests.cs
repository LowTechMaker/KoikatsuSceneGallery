using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class InstalledInventoryBuilderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scg-inventory", Guid.NewGuid().ToString("N"));

    public InstalledInventoryBuilderTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void CollectsEnabledDisabledPluginsAndManifestZipmods()
    {
        var plugins = Path.Combine(_root, "BepInEx", "plugins");
        Directory.CreateDirectory(plugins);
        File.WriteAllBytes(Path.Combine(plugins, "Enabled.dll"), [0]);
        File.WriteAllBytes(Path.Combine(plugins, "Off.dl_"), [0]);

        var manifest = new ZipmodManifest("com.example.mod", "Mod", "2.0", "Author", ["Koikatsu"]);
        var zipmodPath = Path.Combine(_root, "mods", "Mod v2.0.zipmod");
        var snapshot = new InstalledModSnapshot(ModGame.Koikatsu, Path.GetDirectoryName(zipmodPath)!,
            [new ModFileEntry(zipmodPath, 10, 0, manifest)]);

        var inventory = InstalledInventoryBuilder.Build(
            [(ModGame.Koikatsu, _root)],
            [snapshot],
            CancellationToken.None);

        var enabled = Assert.Single(inventory.Artifacts, artifact => artifact.Kind == ArtifactKind.Plugin && artifact.Enabled);
        Assert.Equal("Enabled.dll", enabled.FileName);
        Assert.Null(enabled.Guid);

        var disabled = Assert.Single(inventory.Artifacts, artifact => artifact.Kind == ArtifactKind.Plugin && !artifact.Enabled);
        Assert.Equal("Off.dll", disabled.FileName);
        Assert.EndsWith("Off.dl_", disabled.Path);

        var zipmod = Assert.Single(inventory.Artifacts, artifact => artifact.Kind == ArtifactKind.Zipmod);
        Assert.Equal("com.example.mod", zipmod.Guid);
        Assert.Equal("2.0", zipmod.Version);
        Assert.Equal("Mod v2.0.zipmod", zipmod.FileName);
        Assert.Equal(ModGame.Koikatsu, zipmod.Game);
    }
}
