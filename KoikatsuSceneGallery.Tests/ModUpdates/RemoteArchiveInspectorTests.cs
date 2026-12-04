using System.Net;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class RemoteArchiveInspectorTests
{
    private const string Guid = "com.example.nami";

    private static InstalledInventory Inventory() => new(
    [
        new InstalledArtifact(ArtifactKind.Zipmod, ModGame.Koikatsu,
            "C:/game/mods/[00974] One Piece Nami Tattoos v1.0.zipmod",
            "[00974] One Piece Nami Tattoos v1.0.zipmod", Guid, "1.0", "Nami"),
    ]);

    private static HttpClient Client(byte[] data, out FakeHttpHandler handler)
    {
        handler = new FakeHttpHandler(request =>
            request.Method == HttpMethod.Head ? TestHttp.Head(data) : TestHttp.Range(request, data));
        return new HttpClient(handler);
    }

    [Fact]
    public async Task ReadsOnlyTheMatchingEntryOfABundle()
    {
        var nested = TestArchives.Zipmod(Guid, "1.2", "Nami Tattoos", "Koikatsu");
        var unrelated = TestArchives.Zipmod("com.example.other", "9.0", "Other", "Koikatsu");
        var bundle = TestArchives.Zip(
            ("mods/[00974] One Piece Nami Tattoos v1.2.zipmod", nested),
            ("mods/Unrelated v9.0.zipmod", unrelated),
            ("plugins/Some.dll", [1, 2, 3]));
        using var client = Client(bundle, out var handler);
        var inspector = new RemoteArchiveInspector(client, 50L * 1024 * 1024);

        var inspected = await inspector.InspectAsync(
            "https://example.test/download/KK_BetterPenetration_v5.1.3.zip",
            "KK_BetterPenetration_v5.1.3.zip",
            AssetGame.Koikatsu,
            "sig",
            Inventory(),
            CancellationToken.None);

        Assert.NotNull(inspected);
        var mod = Assert.Single(inspected!.Mods);
        Assert.Equal(ArtifactKind.Zipmod, mod.Kind);
        Assert.Equal(Guid, mod.Guid);
        Assert.Equal("1.2", mod.Version);
        Assert.Equal("mods/[00974] One Piece Nami Tattoos v1.2.zipmod", mod.Location.EntryPath);
        Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Get && request.Range is null);
    }

    [Fact]
    public async Task ReadsLoneZipmodAssetAsOneMod()
    {
        var data = TestArchives.Zipmod(Guid, "1.2", "Nami Tattoos", "Koikatsu");
        using var client = Client(data, out _);
        var inspector = new RemoteArchiveInspector(client, 50L * 1024 * 1024);

        var inspected = await inspector.InspectAsync(
            "https://example.test/download/[00974] One Piece Nami Tattoos v1.2.zipmod",
            "[00974] One Piece Nami Tattoos v1.2.zipmod",
            AssetGame.Generic,
            "sig",
            Inventory(),
            CancellationToken.None);

        Assert.NotNull(inspected);
        var mod = Assert.Single(inspected!.Mods);
        Assert.Equal(Guid, mod.Guid);
        Assert.Equal("1.2", mod.Version);
        Assert.Null(mod.Location.EntryPath);
        Assert.Contains(ModGame.Koikatsu, mod.SupportedGames!);
        Assert.Contains(ModGame.KoikatsuSunshine, mod.SupportedGames!);
    }

    [Fact]
    public async Task OffersNothingWhenNoEntryMatchesInstalledFiles()
    {
        var bundle = TestArchives.Zip(("mods/Unrelated v9.0.zipmod", TestArchives.Zipmod("com.example.other", "9.0", "Other", "Koikatsu")));
        using var client = Client(bundle, out _);
        var inspector = new RemoteArchiveInspector(client, 50L * 1024 * 1024);

        var inspected = await inspector.InspectAsync(
            "https://example.test/download/bundle.zip",
            "bundle.zip",
            AssetGame.Generic,
            "sig",
            Inventory(),
            CancellationToken.None);

        Assert.NotNull(inspected);
        Assert.Empty(inspected!.Mods);
    }

    [Fact]
    public async Task BoundsEveryRequestWhenServerNeverAnswers()
    {
        using var handler = new StallingHandler();
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var inspector = new RemoteArchiveInspector(client, 50L * 1024 * 1024, TimeSpan.FromMilliseconds(150));

        var started = DateTime.UtcNow;
        var inspected = await inspector.InspectAsync(
            "https://example.test/download/nami.zipmod",
            "[00974] One Piece Nami Tattoos v1.2.zipmod",
            AssetGame.Koikatsu,
            "sig",
            Inventory(),
            CancellationToken.None);

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
        Assert.True(inspected is null || inspected.Mods.Count == 0);
    }
}
