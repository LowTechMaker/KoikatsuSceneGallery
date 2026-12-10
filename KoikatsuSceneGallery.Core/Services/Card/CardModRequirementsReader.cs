using System.Buffers;
using System.Text;
using KoikatsuSceneGallery.Helpers;
using MessagePack;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// The zipmods a card says it needs.
/// </summary>
/// <param name="Own">The card's own: a character's or outfit's, or a scene's items, maps, filters and patterns.</param>
/// <param name="Embedded">
/// Needed only by the characters saved inside a scene. A mod the scene itself needs too is
/// listed under <paramref name="Own"/> only.
/// </param>
public sealed record CardModRequirements(IReadOnlyList<string> Own, IReadOnlyList<string> Embedded)
{
    public static CardModRequirements None { get; } = new([], []);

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
        var own = new List<string>();
        var embedded = new List<string>();

        int from = 0;
        while (from < afterPng.Length)
        {
            token.ThrowIfCancellationRequested();
            int relative = afterPng.AsSpan(from).IndexOf(UarKey);
            if (relative < 0) break;
            int at = from + relative;
            from = at + UarKey.Length;

            var ids = ReadIds(afterPng.AsMemory(from), token);
            if (ids is null) continue;
            // A scene's own block is the one after the token; a card without the token has one block.
            (studio >= 0 && at < studio ? embedded : own).AddRange(ids);
        }

        var ownIds = Distinct(own);
        var ownSet = new HashSet<string>(ownIds, StringComparer.OrdinalIgnoreCase);
        return new CardModRequirements(ownIds, Distinct(embedded.Where(id => !ownSet.Contains(id))));
    }

    private static string[] Distinct(IEnumerable<string> ids)
        => [.. ids.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The ids in the value after the UAR key; null when it is not what it should be.</summary>
    private static List<string>? ReadIds(ReadOnlyMemory<byte> value, CancellationToken token)
    {
        try
        {
            var reader = new MessagePackReader(value);
            if (reader.NextMessagePackType != MessagePackType.Array || reader.ReadArrayHeader() < 2) return null;
            int nodes = 0;
            MetadataValueReader.Skip(ref reader, 1, ref nodes, token); // the UAR data version
            if (reader.NextMessagePackType != MessagePackType.Map) return null;

            var ids = new List<string>();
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
                        Add(ids, reader.ReadString());
                        break;
                    case MessagePackType.Array:
                        int count = reader.ReadArrayHeader();
                        if (count > MaxEntries) return null;
                        for (int j = 0; j < count; j++)
                        {
                            if (reader.NextMessagePackType != MessagePackType.Binary) { MetadataValueReader.Skip(ref reader, 1, ref nodes, token); continue; }
                            if (reader.ReadBinary() is { } bin) AddFromInfo(ids, bin, token);
                        }
                        break;
                    default:
                        MetadataValueReader.Skip(ref reader, 1, ref nodes, token);
                        break;
                }
            }
            return ids;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsDataError(ex)) { return null; }
    }

    /// <summary>One resolve info: its <c>ModID</c>, or the <c>GUID</c>s of a pattern's resolve infos.</summary>
    private static void AddFromInfo(List<string> ids, byte[] bytes, CancellationToken token)
    {
        try
        {
            var info = MetadataValueReader.Read(bytes, token);
            if (info.Kind != "map") return;
            Add(ids, info.Field("ModID")?.Text());
            if (info.Field("ObjectPatternInfo")?.Entries is { } patterns)
                foreach (var pattern in patterns) Add(ids, pattern.Value.Field("GUID")?.Text());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsDataError(ex)) { /* one unreadable entry says nothing about the others */ }
    }

    private static void Add(List<string> ids, string? id)
    {
        if (!string.IsNullOrWhiteSpace(id)) ids.Add(id.Trim());
    }

    private static bool IsDataError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
        or InvalidOperationException or OverflowException or FormatException or MessagePackSerializationException;
}
