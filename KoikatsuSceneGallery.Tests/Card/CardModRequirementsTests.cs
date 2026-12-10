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
        var writer = new MessagePackWriter();
        try
        {
            write(ref writer);
            return writer.ToArray();
        }
        finally
        {
            writer.Dispose();
        }
    }

    /// <summary>A resolve info the way UAR stores it: a map, MessagePack-encoded again inside the list.</summary>
    private static byte[] Info(string modId) => Bytes((ref MessagePackWriter w) =>
    {
        w.WriteMapHeader(3);
        w.WriteString("ModID"); w.WriteString(modId);
        w.WriteString("Slot"); w.WriteInt32(5);
        w.WriteString("Name"); w.WriteString("name of " + modId);
    });

    private static byte[] PatternInfo(string guid) => Bytes((ref MessagePackWriter w) =>
    {
        w.WriteMapHeader(2);
        w.WriteString("SceneDicKey"); w.WriteInt32(1);
        w.WriteString("ObjectPatternInfo");
        w.WriteMapHeader(1);
        w.WriteInt32(0);
        w.WriteMapHeader(2);
        w.WriteString("GUID"); w.WriteString(guid);
        w.WriteString("Slot"); w.WriteInt32(3);
    });

    private static void WriteList(ref MessagePackWriter w, string name, params byte[][] items)
    {
        w.WriteString(name);
        w.WriteArrayHeader(items.Length);
        foreach (var item in items) w.WriteBinary(item);
    }

    /// <summary>A character's or outfit's block: the key, then <c>[0, { info: [...] }]</c>.</summary>
    private static byte[] CharacterBlock(params string[] modIds) => Bytes((ref MessagePackWriter w) =>
    {
        w.WriteString(UarKey);
        w.WriteArrayHeader(2);
        w.WriteInt32(0);
        w.WriteMapHeader(1);
        WriteList(ref w, "info", [.. modIds.Select(Info)]);
    });

    private static byte[] SceneBlock(string[] items, string? map = null, string? ramp = null, string? filter = null, string? pattern = null) => Bytes((ref MessagePackWriter w) =>
    {
        w.WriteString(UarKey);
        w.WriteArrayHeader(2);
        w.WriteInt32(0);
        int entries = 1 + new[] { map, ramp, filter }.Count(x => x is not null) + (pattern is null ? 0 : 1);
        w.WriteMapHeader(entries);
        WriteList(ref w, "itemInfo", [.. items.Select(Info)]);
        if (map is not null) { w.WriteString("mapInfoGUID"); w.WriteString(map); }
        if (ramp is not null) { w.WriteString("rampInfoGUID"); w.WriteString(ramp); }
        if (filter is not null) { w.WriteString("filterInfoGUID"); w.WriteString(filter); }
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
        var wrongShape = Bytes((ref MessagePackWriter w) => { w.WriteString(UarKey); w.WriteString("not an array"); });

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

    private static byte[] Png()
    {
        byte[] Chunk(string type, int length) =>
            [.. BitConverter.GetBytes(length).Reverse(), .. Encoding.ASCII.GetBytes(type), .. new byte[length], 0, 0, 0, 0];
        return [137, 80, 78, 71, 13, 10, 26, 10, .. Chunk("IHDR", 13), .. Chunk("IEND", 0)];
    }
}
