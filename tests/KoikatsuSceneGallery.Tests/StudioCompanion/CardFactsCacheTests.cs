using System.Text;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

/// <summary>
/// The per-card-version facts behind the Studio index: read once per card
/// version, forgotten when the version leaves the library, kept across runs.
/// </summary>
public sealed class CardFactsCacheTests
{
    private static readonly DateTime Modified = new(2026, 11, 30, 10, 0, 0, DateTimeKind.Local);

    private sealed class CountingReader
    {
        public List<(string Path, bool Character, bool Mods)> Calls { get; } = [];

        public CardFacts Read(string path, bool character, bool mods, CancellationToken _)
        {
            Calls.Add((path, character, mods));
            return new CardFacts("hash:" + path, character ? 1 : null, mods ? ["mod:" + path] : null);
        }
    }

    private static void AssertFacts(CardFacts? facts, string hash, int? sex, params string[] mods)
    {
        Assert.NotNull(facts);
        Assert.Equal(hash, facts.Hash);
        Assert.Equal(sex, facts.Sex);
        Assert.Equal(mods, facts.RequiredMods);
    }

    [Fact]
    public void ReadsEachCardVersionOnce()
    {
        var reader = new CountingReader();
        var cache = new CardFactsCache(null, reader.Read);
        CardFactsRequest[] cards = [new(@"C:\a.png", Modified, false), new(@"C:\b.png", Modified, true)];

        Assert.Equal(2, cache.Refresh(cards, wantMods: true));
        Assert.Equal(0, cache.Refresh(cards, wantMods: true));

        Assert.Equal(2, reader.Calls.Count);
        AssertFacts(cache.TryGet(@"C:\b.png", Modified), "hash:C:\\b.png", 1, "mod:C:\\b.png");
    }

    [Fact]
    public void AChangedFileIsReadAgainAndTheOldVersionForgotten()
    {
        var reader = new CountingReader();
        var cache = new CardFactsCache(null, reader.Read);
        cache.Refresh([new(@"C:\a.png", Modified, false)], wantMods: false);

        cache.Refresh([new(@"C:\a.png", Modified.AddMinutes(1), false)], wantMods: false);

        Assert.Equal(2, reader.Calls.Count);
        Assert.Null(cache.TryGet(@"C:\a.png", Modified));
        Assert.NotNull(cache.TryGet(@"C:\a.png", Modified.AddMinutes(1)));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void APartialListKeepsWhatItDoesNotName()
    {
        // The scenes load first; the characters' facts from the last run must
        // survive that first export instead of being read again later.
        var reader = new CountingReader();
        var cache = new CardFactsCache(null, reader.Read);
        cache.Refresh([new(@"C:\scene.png", Modified, false), new(@"C:\chara.png", Modified, true)], wantMods: false);

        cache.Refresh([new(@"C:\scene.png", Modified, false)], wantMods: false, forgetUnlisted: false);

        Assert.NotNull(cache.TryGet(@"C:\chara.png", Modified));
        Assert.Equal(2, reader.Calls.Count);

        cache.Refresh([new(@"C:\scene.png", Modified, false)], wantMods: false);
        Assert.Null(cache.TryGet(@"C:\chara.png", Modified));
    }

    [Fact]
    public void TurningTheModCheckOnRereadsCardsReadWithoutIt()
    {
        var reader = new CountingReader();
        var cache = new CardFactsCache(null, reader.Read);
        CardFactsRequest[] cards = [new(@"C:\a.png", Modified, false)];
        cache.Refresh(cards, wantMods: false);

        Assert.Equal(1, cache.Refresh(cards, wantMods: true));

        Assert.Equal([false, true], reader.Calls.Select(call => call.Mods));
        Assert.Equal(["mod:C:\\a.png"], cache.TryGet(@"C:\a.png", Modified)!.RequiredMods);
    }

    [Fact]
    public void AFileThatIsNotACardIsNotRereadForMods()
    {
        var calls = 0;
        var cache = new CardFactsCache(null, (_, _, _, _) => { calls++; return new CardFacts(null, null, null); });
        CardFactsRequest[] cards = [new(@"C:\a.png", Modified, false)];
        cache.Refresh(cards, wantMods: false);

        cache.Refresh(cards, wantMods: true);

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SavedFactsAreReadBackByANewCache()
    {
        using var directory = new TestDirectory();
        var file = Path.Combine(directory.Path, "facts.json");
        var first = new CardFactsCache(file, new CountingReader().Read);
        first.Refresh([new(@"C:\a.png", Modified, true)], wantMods: true);
        await first.SaveAsync();

        var reader = new CountingReader();
        var second = new CardFactsCache(file, reader.Read);
        Assert.Equal(0, second.Refresh([new(@"C:\a.png", Modified, true)], wantMods: true));

        Assert.Empty(reader.Calls);
        AssertFacts(second.TryGet(@"C:\a.png", Modified), "hash:C:\\a.png", 1, "mod:C:\\a.png");
    }

    [Fact]
    public void ADamagedCacheFileIsRebuilt()
    {
        using var directory = new TestDirectory();
        var file = directory.Write("facts.json", Encoding.UTF8.GetBytes("{ not json"));
        var reader = new CountingReader();

        var cache = new CardFactsCache(file, reader.Read);

        Assert.Equal(1, cache.Refresh([new(@"C:\a.png", Modified, false)], wantMods: false));
    }

    [Fact]
    public void TheRealReaderHashesLikeCardPayloadHash()
    {
        using var directory = new TestDirectory();
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
        var path = directory.Write("card.png", [.. png, .. Encoding.UTF8.GetBytes("not really a scene")]);

        var facts = CardFactsCache.ReadFacts(path, isCharacter: false, wantMods: true, CancellationToken.None);

        Assert.Equal(CardPayloadHash.TryCompute(path), facts.Hash);
        Assert.Null(facts.Sex);
        Assert.Empty(facts.RequiredMods!);
    }

    [Fact]
    public void TheRealReaderGivesNoHashForAPlainPng()
    {
        using var directory = new TestDirectory();
        var path = directory.Write("plain.png", Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII="));

        Assert.Equal(new CardFacts(null, null, null), CardFactsCache.ReadFacts(path, true, true, CancellationToken.None));
    }

    [Fact]
    public void TheRealReaderExtractsHashAndModsInSinglePass()
    {
        using var directory = new TestDirectory();
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
        // Build a minimal UAR block: str8("com.bepis.sideloader.universalautoresolver"), [0, { "mapInfoGUID": "mod.map" }]
        var uarKey = "com.bepis.sideloader.universalautoresolver"u8.ToArray();
        var modKey = "mapInfoGUID"u8.ToArray();
        var modVal = "mod.map"u8.ToArray();
        byte[] payload =
        [
            .. Encoding.UTF8.GetBytes("【KStudio】"),
            0xD9, (byte)uarKey.Length, .. uarKey,
            0x92, 0x00, 0x81,
            (byte)(0xA0 | modKey.Length), .. modKey,
            (byte)(0xA0 | modVal.Length), .. modVal,
            .. new byte[70_000] // cross buffer boundaries
        ];
        var path = directory.Write("scene.png", [.. png, .. payload]);

        var withMods = CardFactsCache.ReadFacts(path, isCharacter: false, wantMods: true, CancellationToken.None);
        var withoutMods = CardFactsCache.ReadFacts(path, isCharacter: false, wantMods: false, CancellationToken.None);

        var expectedHash = CardPayloadHash.TryCompute(path);
        Assert.Equal(expectedHash, withMods.Hash);
        Assert.Equal(expectedHash, withoutMods.Hash);
        Assert.Equal(["mod.map"], withMods.RequiredMods);
        Assert.Null(withoutMods.RequiredMods);
    }
}
