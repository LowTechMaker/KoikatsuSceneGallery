using System.Buffers;
using System.Text;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using MessagePack;

namespace KoikatsuSceneGallery.Services;

/// <summary>One zipmod a card needs, along with the non-negative item slots referenced for it.</summary>
public sealed record CardModRequirement(string Guid, IReadOnlyList<int> Slots);

/// <summary>
/// The zipmods a card says it needs.
/// </summary>
/// <param name="Own">The card's own: a character's or outfit's, or a scene's items, maps, filters and patterns.</param>
/// <param name="Embedded">
/// Needed only by the characters saved inside a scene. A mod the scene itself needs too is
/// listed under <paramref name="Own"/> only.
/// </param>
public sealed record CardModRequirements(
    IReadOnlyList<string> Own,
    IReadOnlyList<string> Embedded,
    IReadOnlyList<CardModRequirement>? OwnDetails = null,
    IReadOnlyList<CardModRequirement>? EmbeddedDetails = null)
{
    public static CardModRequirements None { get; } = new([], [], [], []);

    public IReadOnlyList<CardModRequirement> OwnDetails { get; } =
        OwnDetails ?? [.. Own.Select(guid => new CardModRequirement(guid, []))];

    public IReadOnlyList<CardModRequirement> EmbeddedDetails { get; } =
        EmbeddedDetails ?? [.. Embedded.Select(guid => new CardModRequirement(guid, []))];

    public bool IsEmpty => Own.Count == 0 && Embedded.Count == 0;
}

/// <summary>
/// Reads which Sideloader mods (zipmods) a character, outfit or scene card uses, from
/// the Universal Auto Resolver (UAR) data every card keeps in its KKEx block.
/// </summary>
/// <remarks>
/// <para>
/// UAR's mod ids are the zipmods' manifest GUIDs, a different namespace from the plugin
/// GUIDs elsewhere in the same KKEx block (<c>KKABMX.Core</c> and the like): only these
/// can be compared with what is installed in the mods folder.
/// </para>
/// <para>
/// Layout, confirmed on real scene, character and outfit cards: the key
/// <c>com.bepis.sideloader.universalautoresolver</c> maps to <c>[version, map]</c>. A
/// character's or outfit's map has <c>info</c>, a list of MessagePack-encoded resolve
/// infos with a <c>ModID</c>. A scene's map has <c>itemInfo</c> (the same), <c>patternInfo</c>
/// (resolve infos whose <c>ObjectPatternInfo</c> holds <c>GUID</c>s) and the single-mod
/// entries <c>mapInfoGUID</c>, <c>rampInfoGUID</c> and <c>filterInfoGUID</c>.
/// </para>
/// <para>
/// A scene file ends with its own KKEx block, after the <c>【KStudio】</c> token; the
/// characters inside the scene carry theirs before it. The key is found by its bytes
/// instead of by walking the scene format, which the gallery does not parse here. Anything
/// that does not decode is skipped: a mod is only ever reported for data that read cleanly.
/// </para>
/// </remarks>
public static class CardModRequirementsReader
{
    private const string UarName = "com.bepis.sideloader.universalautoresolver";
    private const long MaxBytes = 256L * 1024 * 1024;
    private const int MaxEntries = 100_000;

    // A MessagePack str8 header (0xD9, length) followed by the key's UTF-8 bytes.
    private static readonly byte[] UarKey = [0xD9, (byte)UarName.Length, .. Encoding.ASCII.GetBytes(UarName)];
    private static readonly byte[] StudioToken = Encoding.UTF8.GetBytes("【KStudio】");

    /// <summary>The mods <paramref name="path"/> needs; null when it cannot be read as a card.</summary>
    public static CardModRequirements? TryRead(string path, CancellationToken token = default)
    {
        try
        {
            byte[] tail;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long pngEnd = PngEmbeddedData.GetPngSize(stream);
                if (pngEnd <= 0 || stream.Length - pngEnd > MaxBytes) return null;
                stream.Position = pngEnd;
                tail = new byte[stream.Length - pngEnd];
                stream.ReadExactly(tail);
            }
            return Parse(tail, token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsDataError(ex)) { return null; }
    }

    /// <summary>The mods named in <paramref name="afterPng"/>, the bytes that follow a card's picture.</summary>
    public static CardModRequirements Parse(byte[] afterPng, CancellationToken token = default)
    {
        int studio = afterPng.AsSpan().IndexOf(StudioToken);
        var own = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        var embedded = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);

        int from = 0;
        while (from < afterPng.Length)
        {
            token.ThrowIfCancellationRequested();
            int relative = afterPng.AsSpan(from).IndexOf(UarKey);
            if (relative < 0) break;
            int at = from + relative;
            from = at + UarKey.Length;

            // A scene's own block is the one after the token; a card without the token has one block.
            if (ReadIds(afterPng.AsMemory(from), token) is { } entries)
            {
                var target = studio >= 0 && at < studio ? embedded : own;
                foreach (var (guid, slot) in entries) Add(target, guid, slot);
            }
        }

        var embeddedOnly = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (guid, slots) in embedded)
        {
            if (own.TryGetValue(guid, out var ownSlots))
                ownSlots.UnionWith(slots);
            else
                embeddedOnly[guid] = slots;
        }

        CardModRequirement[] ownDetails = [.. own
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new CardModRequirement(kv.Key, [.. kv.Value.Order()]))];
        CardModRequirement[] embeddedDetails = [.. embeddedOnly
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new CardModRequirement(kv.Key, [.. kv.Value.Order()]))];

        return new CardModRequirements(
            [.. ownDetails.Select(d => d.Guid)],
            [.. embeddedDetails.Select(d => d.Guid)],
            ownDetails,
            embeddedDetails);
    }

    /// <summary>The ids and slots in the value after the UAR key; null when it is not what it should be.</summary>
    private static List<(string Guid, int? Slot)>? ReadIds(ReadOnlyMemory<byte> value, CancellationToken token)
    {
        try
        {
            var reader = new MessagePackReader(value);
            if (reader.NextMessagePackType != MessagePackType.Array || reader.ReadArrayHeader() < 2) return null;
            int nodes = 0;
            MetadataValueReader.Skip(ref reader, 1, ref nodes, token); // the UAR data version
            if (reader.NextMessagePackType != MessagePackType.Map) return null;

            var entries = new List<(string Guid, int? Slot)>();
            int pairs = reader.ReadMapHeader();
            if (pairs > MaxEntries) return null;
            for (int i = 0; i < pairs; i++)
            {
                token.ThrowIfCancellationRequested();
                string? key = reader.NextMessagePackType == MessagePackType.String ? reader.ReadString() : null;
                if (key is null) { MetadataValueReader.Skip(ref reader, 1, ref nodes, token); MetadataValueReader.Skip(ref reader, 1, ref nodes, token); continue; }

                switch (reader.NextMessagePackType)
                {
                    case MessagePackType.String when key.EndsWith("InfoGUID", StringComparison.Ordinal):
                        if (reader.ReadString() is { } str && !string.IsNullOrWhiteSpace(str))
                            entries.Add((str.Trim(), null));
                        break;
                    case MessagePackType.Array:
                        int count = reader.ReadArrayHeader();
                        if (count > MaxEntries) return null;
                        for (int j = 0; j < count; j++)
                        {
                            if (reader.NextMessagePackType != MessagePackType.Binary) { MetadataValueReader.Skip(ref reader, 1, ref nodes, token); continue; }
                            AddFromInfo(entries, reader.ReadBytes()!.Value.ToArray(), token);
                        }
                        break;
                    default:
                        MetadataValueReader.Skip(ref reader, 1, ref nodes, token);
                        break;
                }
            }
            return entries;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsDataError(ex)) { return null; }
    }

    /// <summary>One resolve info: its <c>ModID</c> + <c>Slot</c>, or the <c>GUID</c>s + <c>Slot</c>s of a pattern's resolve infos.</summary>
    private static void AddFromInfo(List<(string Guid, int? Slot)> entries, byte[] bytes, CancellationToken token)
    {
        try
        {
            var info = MetadataValueReader.Read(bytes, token);
            if (info.Kind != "map") return;
            if (info.Field("ModID")?.Text() is { } modId && !string.IsNullOrWhiteSpace(modId))
                entries.Add((modId.Trim(), ReadSlot(info)));
            if (info.Field("ObjectPatternInfo")?.Entries is { } patterns)
                foreach (var pattern in patterns)
                    if (pattern.Value.Field("GUID")?.Text() is { } guid && !string.IsNullOrWhiteSpace(guid))
                        entries.Add((guid.Trim(), ReadSlot(pattern.Value)));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsDataError(ex)) { /* one unreadable entry says nothing about the others */ }
    }

    private static int? ReadSlot(MetadataValue value)
        => value.Field("Slot")?.Integer() is >= 0 and <= int.MaxValue and var slot ? (int)slot : null;

    private static void Add(Dictionary<string, HashSet<int>> target, string? id, int? slot)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var key = id.Trim();
        if (!target.TryGetValue(key, out var slots))
        {
            slots = [];
            target[key] = slots;
        }
        if (slot is { } value) slots.Add(value);
    }

    private static bool IsDataError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
        or InvalidOperationException or OverflowException or FormatException or MessagePackSerializationException;
}
