using System.Buffers;
using System.Text;
using KoikatsuSceneGallery.Services;
using MessagePack;

namespace KoikatsuSceneGallery.Tests;

public sealed class CardModRequirementsTests : IDisposable
{
    private const string UarKey = "com.bepis.sideloader.universalautoresolver";
    private readonly string _root = Directory.CreateTempSubdirectory("modreq").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    // MessagePackWriter is a ref struct that buffers: it has to be passed by ref, or the
    // writes land in a copy that is never flushed.
    private delegate void WriteBody(ref MessagePackWriter writer);

    private static byte[] Bytes(WriteBody write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        write(ref writer);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>A resolve info the way UAR stores it: a map, MessagePack-encoded again inside the list.</summary>
    private static byte[] Info(string modId) => Bytes((ref MessagePackWriter w) =>
    {
        w.WriteMapHeader(3);
        w.Write("ModID"); w.Write(modId);
        w.Write("Slot"); w.Write(5);
        w.Write("Name"); w.Write("name of " + modId);
    });

    private static byte[] PatternInfo(string guid) => Bytes((ref MessagePackWriter w) =>
    {
        w.WriteMapHeader(2);
        w.Write("SceneDicKey"); w.Write(1);
        w.Write("ObjectPatternInfo");
        w.WriteMapHeader(1);
        w.Write(0);
        w.WriteMapHeader(2);
        w.Write("GUID"); w.Write(guid);
        w.Write("Slot"); w.Write(3);
    });

    private static void WriteList(ref MessagePackWriter w, string name, params byte[][] items)
    {
        w.Write(name);
        w.WriteArrayHeader(items.Length);
        foreach (var item in items) w.Write(item);
    }

    /// <summary>A character's or outfit's block: the key, then <c>[0, { info: [...] }]</c>.</summary>
    private static byte[] CharacterBlock(params string[] modIds) => Bytes((ref MessagePackWriter w) =>
    {
        w.Write(UarKey);
        w.WriteArrayHeader(2);
        w.Write(0);
        w.WriteMapHeader(1);
        WriteList(ref w, "info", [.. modIds.Select(Info)]);
    });

    private static byte[] SceneBlock(string[] items, string? map = null, string? ramp = null, string? filter = null, string? pattern = null) => Bytes((ref MessagePackWriter w) =>
    {
        w.Write(UarKey);
        w.WriteArrayHeader(2);
        w.Write(0);
        int entries = 1 + new[] { map, ramp, filter }.Count(x => x is not null) + (pattern is null ? 0 : 1);
        w.WriteMapHeader(entries);
        WriteList(ref w, "itemInfo", [.. items.Select(Info)]);
        if (map is not null) { w.Write("mapInfoGUID"); w.Write(map); }
        if (ramp is not null) { w.Write("rampInfoGUID"); w.Write(ramp); }
        if (filter is not null) { w.Write("filterInfoGUID"); w.Write(filter); }
        if (pattern is not null) WriteList(ref w, "patternInfo", PatternInfo(pattern));
    });

    private static byte[] Join(params byte[][] parts) => [.. parts.SelectMany(part => part)];

    private static readonly byte[] Token = Encoding.UTF8.GetBytes("【KStudio】");
    private static readonly byte[] Noise = [1, 2, 3, 0xD9, 0x2A, 4, 5];

    [Fact]
    public void ACharactersInfoListGivesItsOwnMods()
    {
        var result = CardModRequirementsReader.Parse(Join(Noise, CharacterBlock("b.mod", "a.mod")));

        Assert.Equal(["a.mod", "b.mod"], result.Own);
        Assert.Empty(result.Embedded);
    }

    [Fact]
    public void ASceneTakesItemsMapsRampsFiltersAndPatternsFromItsOwnBlock()
    {
        var result = CardModRequirementsReader.Parse(Join(
            Noise, Token, SceneBlock(["item.mod"], map: "map.mod", ramp: "ramp.mod", filter: "filter.mod", pattern: "pattern.mod")));

        Assert.Equal(["filter.mod", "item.mod", "map.mod", "pattern.mod", "ramp.mod"], result.Own);
        Assert.Empty(result.Embedded);
    }

    [Fact]
    public void ACharacterInsideASceneIsListedApartAndNotTwice()
    {
        var embedded = CharacterBlock("hair.mod", "shared.mod");
        var scene = SceneBlock(["shared.mod", "item.mod"]);

        var result = CardModRequirementsReader.Parse(Join(Noise, embedded, Token, scene));

        Assert.Equal(["item.mod", "shared.mod"], result.Own);
        Assert.Equal(["hair.mod"], result.Embedded);
    }

    [Fact]
    public void ASceneWithoutItsOwnDataStillReportsItsCharacters()
    {
        var result = CardModRequirementsReader.Parse(Join(CharacterBlock("hair.mod"), Token, [9, 9, 9]));

        Assert.Empty(result.Own);
        Assert.Equal(["hair.mod"], result.Embedded);
    }

    [Fact]
    public void IdsAreComparedWithoutCaseAndBlankOnesAreDropped()
    {
        var result = CardModRequirementsReader.Parse(CharacterBlock("Mod.A", "mod.a", " ", "Other"));

        Assert.Equal(["Mod.A", "Other"], result.Own);
    }

    [Fact]
    public void ACardWithoutUarDataNeedsNothing()
    {
        Assert.True(CardModRequirementsReader.Parse(Join(Noise, Token, [1, 2, 3])).IsEmpty);
    }

    [Fact]
    public void ADamagedBlockIsSkippedInsteadOfGuessedAt()
    {
        var damaged = CharacterBlock("a.mod", "b.mod");
        var truncated = damaged[..^8];
        var wrongShape = Bytes((ref MessagePackWriter w) => { w.Write(UarKey); w.Write("not an array"); });

        Assert.True(CardModRequirementsReader.Parse(truncated).IsEmpty);
        Assert.True(CardModRequirementsReader.Parse(wrongShape).IsEmpty);
        // The intact block next to a damaged one still reads.
        Assert.Equal(["c.mod"], CardModRequirementsReader.Parse(Join(wrongShape, CharacterBlock("c.mod"))).Own);
    }

    [Fact]
    public void ReadsTheCardsTailAfterThePicture()
    {
        var path = Path.Combine(_root, "card.png");
        File.WriteAllBytes(path, Join(Png(), Noise, CharacterBlock("a.mod")));

        Assert.Equal(["a.mod"], CardModRequirementsReader.TryRead(path)!.Own);
    }

    [Fact]
    public void AFileThatIsNotAPngHasNoAnswer()
    {
        var path = Path.Combine(_root, "plain.bin");
        File.WriteAllBytes(path, CharacterBlock("a.mod"));

        Assert.Null(CardModRequirementsReader.TryRead(path));
        Assert.Null(CardModRequirementsReader.TryRead(Path.Combine(_root, "missing.png")));
    }

    [Fact]
    public void OwnDetailsAndEmbeddedDetailsExtractAndMergeSlotsAndExcludeInfoGuidSlots()
    {
        static byte[] InfoWithSlot(string modId, int slot) => Bytes((ref MessagePackWriter w) =>
        {
            w.WriteMapHeader(2);
            w.Write("ModID"); w.Write(modId);
            w.Write("Slot"); w.Write(slot);
        });

        var embedded = Bytes((ref MessagePackWriter w) =>
        {
            w.Write(UarKey);
            w.WriteArrayHeader(2);
            w.Write(0);
            w.WriteMapHeader(1);
            WriteList(ref w, "info", InfoWithSlot("hair.mod", 2), InfoWithSlot("SHARED.MOD", 10));
        });

        var scene = Bytes((ref MessagePackWriter w) =>
        {
            w.Write(UarKey);
            w.WriteArrayHeader(2);
            w.Write(0);
            w.WriteMapHeader(3);
            WriteList(ref w, "itemInfo", InfoWithSlot("shared.mod", 5), InfoWithSlot("shared.mod", 10));
            w.Write("mapInfoGUID"); w.Write("map.mod");
            WriteList(ref w, "patternInfo", PatternInfo("pattern.mod"));
        });

        var result = CardModRequirementsReader.Parse(Join(Noise, embedded, Token, scene));

        Assert.Equal(["map.mod", "pattern.mod", "shared.mod"], result.Own);
        Assert.Equal(["hair.mod"], result.Embedded);
        Assert.Collection(result.OwnDetails,
            item => { Assert.Equal("map.mod", item.Guid); Assert.Empty(item.Slots); },
            item => { Assert.Equal("pattern.mod", item.Guid); Assert.Equal([3], item.Slots); },
            item => { Assert.Equal("shared.mod", item.Guid, StringComparer.OrdinalIgnoreCase); Assert.Equal([5, 10], item.Slots); });
        var emb = Assert.Single(result.EmbeddedDetails);
        Assert.Equal("hair.mod", emb.Guid);
        Assert.Equal([2], emb.Slots);
    }

    [Fact]
    public void ParseStream_HandlesChunkBoundariesAndBufferGrowth()
    {
        var embedded = CharacterBlock("hair.mod", "shared.mod");
        var largeMods = Enumerable.Range(0, 30).Select(i => $"item.{i:00}.mod").ToArray();
        var scene = SceneBlock(largeMods, map: "map.mod", pattern: "pattern.mod");
        var padding = new byte[97];
        var payload = Join(padding, embedded, padding, Token, padding, scene, padding);

        using var stream = new MemoryStream(payload);
        var streamed = CardModRequirementsReader.ParseStream(stream, initialBufferSize: 48);
        var expected = CardModRequirementsReader.Parse(payload);

        Assert.NotNull(streamed);
        Assert.Equal(expected.Own, streamed.Own);
        Assert.Equal(expected.Embedded, streamed.Embedded);
    }

    private static byte[] Png()
    {
        byte[] Chunk(string type, int length) =>
            [.. BitConverter.GetBytes(length).Reverse(), .. Encoding.ASCII.GetBytes(type), .. new byte[length], 0, 0, 0, 0];
        return [137, 80, 78, 71, 13, 10, 26, 10, .. Chunk("IHDR", 13), .. Chunk("IEND", 0)];
    }
}
