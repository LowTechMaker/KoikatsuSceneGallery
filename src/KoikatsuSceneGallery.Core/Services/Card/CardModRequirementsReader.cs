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
    internal const long MaxBytes = 256L * 1024 * 1024;
    private const int MaxBlockBufferBytes = 32 * 1024 * 1024;
    private const int DefaultStreamBufferBytes = 128 * 1024;
    private const int MaxEntries = 100_000;

    // A MessagePack str8 header (0xD9, length) followed by the key's UTF-8 bytes.
    private static readonly byte[] UarKey = [0xD9, (byte)UarName.Length, .. Encoding.ASCII.GetBytes(UarName)];
    private static readonly byte[] StudioToken = Encoding.UTF8.GetBytes("【KStudio】");

    private enum ReadIdsStatus { Success, Invalid, NeedMoreData }

    /// <summary>The mods <paramref name="path"/> needs; null when it cannot be read as a card.</summary>
    public static CardModRequirements? TryRead(string path, CancellationToken token = default)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 1 << 16,
                FileOptions.SequentialScan);
            long pngEnd = PngEmbeddedData.GetPngSize(stream);
            if (pngEnd <= 0 || stream.Length - pngEnd > MaxBytes) return null;
            stream.Position = pngEnd;
            return ParseStream(stream, token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsDataError(ex)) { return null; }
    }

    /// <summary>
    /// Reads the mods from <paramref name="stream"/> starting at its current position (after the PNG),
    /// using a pooled sliding buffer so large cards do not allocate on the LOH.
    /// </summary>
    internal static CardModRequirements? ParseStream(Stream stream, CancellationToken token = default, int initialBufferSize = DefaultStreamBufferBytes)
    {
        int overlap = Math.Max(UarKey.Length, StudioToken.Length) - 1;
        int minBuffer = Math.Max(initialBufferSize, overlap + 1);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(minBuffer);
        int valid = 0;
        bool eof = false;
        bool seenStudio = false;
        var beforeStudio = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        var afterStudio = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);

        void FillBuffer()
        {
            while (!eof && valid < buffer.Length)
            {
                token.ThrowIfCancellationRequested();
                int read = stream.Read(buffer, valid, buffer.Length - valid);
                if (read == 0) eof = true;
                else valid += read;
            }
        }

        void Consume(int count)
        {
            int remaining = valid - count;
            if (remaining > 0) Buffer.BlockCopy(buffer, count, buffer, 0, remaining);
            valid = remaining;
        }

        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                FillBuffer();
                if (valid == 0) break;

                int uarPos = buffer.AsSpan(0, valid).IndexOf(UarKey);
                if (uarPos < 0)
                {
                    if (!seenStudio && buffer.AsSpan(0, valid).IndexOf(StudioToken) >= 0)
                        seenStudio = true;
                    if (eof) break;

                    int keep = Math.Min(valid, overlap);
                    Consume(valid - keep);
                    continue;
                }

                if (!seenStudio && buffer.AsSpan(0, uarPos).IndexOf(StudioToken) >= 0)
                    seenStudio = true;

                bool isAfterStudio = seenStudio;
                Consume(uarPos + UarKey.Length);
                FillBuffer();

                List<(string Guid, int? Slot)>? entries;
                while (true)
                {
                    var status = TryReadIds(buffer.AsMemory(0, valid), token, out entries);
                    if (status != ReadIdsStatus.NeedMoreData || eof || buffer.Length >= MaxBlockBufferBytes)
                        break;

                    int nextSize = Math.Min(buffer.Length * 2, MaxBlockBufferBytes);
                    if (nextSize <= buffer.Length) break;
                    var larger = ArrayPool<byte>.Shared.Rent(nextSize);
                    Buffer.BlockCopy(buffer, 0, larger, 0, valid);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                    FillBuffer();
                }

                if (entries is not null)
                {
                    var target = isAfterStudio ? afterStudio : beforeStudio;
                    foreach (var (guid, slot) in entries) Add(target, guid, slot);
                }

                if (buffer.Length > minBuffer && valid <= minBuffer)
                {
                    var smaller = ArrayPool<byte>.Shared.Rent(minBuffer);
                    Buffer.BlockCopy(buffer, 0, smaller, 0, valid);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = smaller;
                }
            }

            if (seenStudio)
                return BuildResult(afterStudio, beforeStudio);
            return BuildResult(beforeStudio, new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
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

        return BuildResult(own, embedded);
    }

    private static CardModRequirements BuildResult(
        Dictionary<string, HashSet<int>> own,
        Dictionary<string, HashSet<int>> embedded)
    {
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

    private static List<(string Guid, int? Slot)>? ReadIds(ReadOnlyMemory<byte> value, CancellationToken token)
        => TryReadIds(value, token, out var entries) == ReadIdsStatus.Success ? entries : null;

    /// <summary>The ids and slots in the value after the UAR key; null when it is not what it should be.</summary>
    private static ReadIdsStatus TryReadIds(ReadOnlyMemory<byte> value, CancellationToken token, out List<(string Guid, int? Slot)>? entries)
    {
        entries = null;
        try
        {
            var reader = new MessagePackReader(value);
            if (reader.NextMessagePackType != MessagePackType.Array || reader.ReadArrayHeader() < 2) return ReadIdsStatus.Invalid;
            int nodes = 0;
            MetadataValueReader.Skip(ref reader, 1, ref nodes, token); // the UAR data version
            if (reader.NextMessagePackType != MessagePackType.Map) return ReadIdsStatus.Invalid;

            var list = new List<(string Guid, int? Slot)>();
            int pairs = reader.ReadMapHeader();
            if (pairs > MaxEntries) return ReadIdsStatus.Invalid;
            for (int i = 0; i < pairs; i++)
            {
                token.ThrowIfCancellationRequested();
                string? key = reader.NextMessagePackType == MessagePackType.String ? reader.ReadString() : null;
                if (key is null) { MetadataValueReader.Skip(ref reader, 1, ref nodes, token); MetadataValueReader.Skip(ref reader, 1, ref nodes, token); continue; }

                switch (reader.NextMessagePackType)
                {
                    case MessagePackType.String when key.EndsWith("InfoGUID", StringComparison.Ordinal):
                        if (reader.ReadString() is { } str && !string.IsNullOrWhiteSpace(str))
                            list.Add((str.Trim(), null));
                        break;
                    case MessagePackType.Array:
                        int count = reader.ReadArrayHeader();
                        if (count > MaxEntries) return ReadIdsStatus.Invalid;
                        for (int j = 0; j < count; j++)
                        {
                            if (reader.NextMessagePackType != MessagePackType.Binary) { MetadataValueReader.Skip(ref reader, 1, ref nodes, token); continue; }
                            AddFromInfo(list, reader.ReadBytes()!.Value, token);
                        }
                        break;
                    default:
                        MetadataValueReader.Skip(ref reader, 1, ref nodes, token);
                        break;
                }
            }
            entries = list;
            return ReadIdsStatus.Success;
        }
        catch (OperationCanceledException) { throw; }
        catch (EndOfStreamException) { return ReadIdsStatus.NeedMoreData; }
        catch (MessagePackSerializationException ex) when (IsUnexpectedEnd(ex)) { return ReadIdsStatus.NeedMoreData; }
        catch (Exception ex) when (IsDataError(ex)) { return ReadIdsStatus.Invalid; }
    }

    private static bool IsUnexpectedEnd(MessagePackSerializationException ex)
        => ex.InnerException is EndOfStreamException
           || ex.Message.Contains("end of", StringComparison.OrdinalIgnoreCase);

    /// <summary>One resolve info: its <c>ModID</c> + <c>Slot</c>, or the <c>GUID</c>s + <c>Slot</c>s of a pattern's resolve infos.</summary>
    private static void AddFromInfo(List<(string Guid, int? Slot)> entries, ReadOnlySequence<byte> bytes, CancellationToken token)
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
