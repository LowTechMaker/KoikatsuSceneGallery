using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class ModUpdateComparerTests
{
    private static InstalledArtifact Installed(ArtifactKind kind, ModGame game, string guid, string version, string? name = null)
        => new(kind, game, $"C:/game/{guid}.zipmod", $"{guid}.zipmod", guid, version, name);

    private static RemoteArtifact Remote(
        string source, ArtifactKind kind, ModGame? game, string guid, string version,
        IReadOnlyList<ModGame>? supportedGames = null)
        => new(source, kind, game, guid, version, null, $"{guid}-{version}.zipmod",
            new RemoteLocation($"https://example.test/{guid}-{version}.zipmod"), null, supportedGames);

    [Fact]
    public void RequiresRemoteGameToFitInstalledGame()
    {
        var installed = InstalledInventoryBuilderFor(Installed(ArtifactKind.Zipmod, ModGame.Koikatsu, "g", "1.0"));
        SourceScanResult[] sources =
        [
            new("s", [Remote("s", ArtifactKind.Zipmod, null, "g", "2.0", [ModGame.KoikatsuSunshine])]),
            new("t", [Remote("t", ArtifactKind.Zipmod, ModGame.KoikatsuSunshine, "g", "2.0")]),
        ];

        Assert.Empty(ModUpdateComparer.Compare(installed, sources));

        sources = [new("s", [Remote("s", ArtifactKind.Zipmod, null, "g", "2.0", [ModGame.Koikatsu])])];
        Assert.Single(ModUpdateComparer.Compare(installed, sources));
    }

    [Fact]
    public void SkipsInstalledWithoutGuidAndNonNewerVersions()
    {
        var inventory = new InstalledInventory(
        [
            Installed(ArtifactKind.Plugin, ModGame.Koikatsu, "", "1.0"),
            Installed(ArtifactKind.Plugin, ModGame.Koikatsu, "same", "2.0"),
        ]);
        SourceScanResult[] sources =
        [
            new("s", [Remote("s", ArtifactKind.Plugin, ModGame.Koikatsu, "same", "2.0")]),
        ];

        Assert.Empty(ModUpdateComparer.Compare(inventory, sources));
    }

    [Fact]
    public void StrictSourcePriorityPrefersEarlierSourceOverHigherVersionInLaterSource()
    {
        var installed = InstalledInventoryBuilderFor(Installed(ArtifactKind.Plugin, ModGame.Koikatsu, "g", "1.0"));
        SourceScanResult[] sources =
        [
            new("top", [Remote("top", ArtifactKind.Plugin, null, "g", "1.2")]),
            new("lower", [Remote("lower", ArtifactKind.Plugin, null, "g", "1.5")]),
        ];

        var update = Assert.Single(ModUpdateComparer.Compare(installed, sources));
        Assert.Equal("1.2", update.Remote.Version);
        Assert.Equal("top", update.Remote.SourceId);
    }

    [Fact]
    public void CustomSourceAboveBuiltInWinsOverBuiltIn()
    {
        var installed = InstalledInventoryBuilderFor(Installed(ArtifactKind.Plugin, ModGame.Koikatsu, "g", "1.0"));
        SourceScanResult[] sources =
        [
            new("custom", [Remote("custom", ArtifactKind.Plugin, null, "g", "2.0")]),
            new(ModUpdateSource.BuiltInId, [Remote(ModUpdateSource.BuiltInId, ArtifactKind.Plugin, null, "g", "3.0")]),
        ];

        var update = Assert.Single(ModUpdateComparer.Compare(installed, sources));
        Assert.Equal("2.0", update.Remote.Version);
        Assert.Equal("custom", update.Remote.SourceId);
    }

    [Fact]
    public void PicksHighestVersionWithinSameSourceAndFallsBackWhenEarlierSourceHasNoUpdate()
    {
        var installed = InstalledInventoryBuilderFor(Installed(ArtifactKind.Plugin, ModGame.Koikatsu, "g", "2.0"));
        SourceScanResult[] sources =
        [
            new("top", [Remote("top", ArtifactKind.Plugin, null, "g", "2.0")]),
            new("lower", [
                Remote("lower", ArtifactKind.Plugin, null, "g", "2.5"),
                Remote("lower", ArtifactKind.Plugin, null, "g", "3.0"),
            ]),
        ];

        var update = Assert.Single(ModUpdateComparer.Compare(installed, sources));
        Assert.Equal("3.0", update.Remote.Version);
        Assert.Equal("lower", update.Remote.SourceId);
    }

    private static InstalledInventory InstalledInventoryBuilderFor(params InstalledArtifact[] artifacts)
        => new(artifacts);
}
