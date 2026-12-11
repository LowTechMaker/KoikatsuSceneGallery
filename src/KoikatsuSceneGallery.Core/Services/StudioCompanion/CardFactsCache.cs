using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// The facts the Studio index needs that only the card file can tell: its
/// identity hash, a character's sex, and the zipmods it needs.
/// </summary>
/// <param name="Hash">The <see cref="CardPayloadHash"/>; null when the file is not a card.</param>
/// <param name="Sex">0 male, 1 female; only read for characters, null otherwise or when unreadable.</param>
/// <param name="RequiredMods">The UAR mod GUIDs; null when not analysed (the mod check was off).</param>
internal sealed record CardFacts(string? Hash, int? Sex, IReadOnlyList<string>? RequiredMods);

/// <summary>A card the cache is asked about.</summary>
internal readonly record struct CardFactsRequest(string Path, DateTime Modified, bool IsCharacter);

/// <summary>
/// Remembers <see cref="CardFacts"/> per card version (<see cref="FileVersionCacheKey"/>,
/// path + modified time, the key the metadata and thumbnail caches use), so
/// re-exporting the index after every library change reads only the cards
/// that are new or changed. Persisted in the app's data folder.
/// </summary>
internal sealed class CardFactsCache
{
    public const int CurrentSchemaVersion = 1;

    private sealed record Document(int SchemaVersion, Dictionary<string, CardFacts> Facts);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private readonly string? _filePath;
    private readonly Func<string, bool, bool, CancellationToken, CardFacts> _read;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _modPool = new(StringComparer.Ordinal);
    private Dictionary<string, CardFacts> _facts = new(StringComparer.Ordinal);
    private bool _loaded;
    private bool _dirty;

    /// <param name="filePath">Where the cache is kept; null keeps it in memory only.</param>
    /// <param name="read">Reads one card (path, is character, wants mods); the real reader when null.</param>
    public CardFactsCache(string? filePath, Func<string, bool, bool, CancellationToken, CardFacts>? read = null)
    {
        _filePath = filePath;
        _read = read ?? ReadFacts;
    }

    public int Count { get { lock (_gate) return _facts.Count; } }

    /// <summary>The cached facts of this card version, or null when it was never read.</summary>
    public CardFacts? TryGet(string path, DateTime modified)
    {
        var key = FileVersionCacheKey.Compute(path, modified);
        lock (_gate) return _facts.GetValueOrDefault(key);
    }

    /// <summary>
    /// Reads every card in <paramref name="cards"/> the cache does not know yet
    /// (or knows without its mods when <paramref name="wantMods"/>), and forgets
    /// the versions no longer in the list. Call off the UI thread.
    /// </summary>
    /// <param name="forgetUnlisted">
    /// False while the list is known to be partial (a library not loaded yet this
    /// session): what is not listed is kept rather than read again later.
    /// </param>
    /// <returns>How many cards were read.</returns>
    public int Refresh(
        IReadOnlyCollection<CardFactsRequest> cards,
        bool wantMods,
        Action<int, int>? progress = null,
        CancellationToken cancellationToken = default,
        bool forgetUnlisted = true)
    {
        EnsureLoaded();

        var live = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<(string Key, CardFactsRequest Card)>();
        lock (_gate)
        {
            foreach (var card in cards)
            {
                var key = FileVersionCacheKey.Compute(card.Path, card.Modified);
                if (!live.Add(key)) continue;
                if (!_facts.TryGetValue(key, out var known) || (wantMods && known.RequiredMods is null && known.Hash is not null))
                    missing.Add((key, card));
            }

            if (forgetUnlisted)
            {
                var stale = _facts.Keys.Where(key => !live.Contains(key)).ToList();
                foreach (var key in stale) _facts.Remove(key);
                if (stale.Count > 0) _dirty = true;
            }
        }

        for (var index = 0; index < missing.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (key, card) = missing[index];
            var facts = _read(card.Path, card.IsCharacter, wantMods, cancellationToken);
            lock (_gate)
            {
                _facts[key] = InternMods(facts);
                _dirty = true;
            }
            progress?.Invoke(index + 1, missing.Count);
        }

        return missing.Count;
    }

    /// <summary>Writes the cache when it changed since the last save.</summary>
    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (_filePath is null) return;
        Document document;
        lock (_gate)
        {
            if (!_dirty) return;
            document = new Document(CurrentSchemaVersion, new Dictionary<string, CardFacts>(_facts, StringComparer.Ordinal));
            _dirty = false;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            await AtomicJsonFile.WriteAsync(_filePath, document, JsonOptions, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            lock (_gate) _dirty = true;
            throw;
        }
    }

    private void EnsureLoaded()
    {
        lock (_gate)
        {
            if (_loaded) return;
            _loaded = true;
            if (_filePath is null || !File.Exists(_filePath)) return;
            try
            {
                using var stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var document = JsonSerializer.Deserialize<Document>(stream, JsonOptions);
                // A cache: anything unreadable or from another schema is simply rebuilt.
                if (document is { SchemaVersion: CurrentSchemaVersion, Facts: not null })
                {
                    _facts = new Dictionary<string, CardFacts>(document.Facts.Count, StringComparer.Ordinal);
                    foreach (var (key, value) in document.Facts)
                        _facts[key] = InternMods(value);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
            }
        }
    }

    private CardFacts InternMods(CardFacts facts)
    {
        if (facts.RequiredMods is null) return facts;
        if (facts.RequiredMods.Count == 0) return facts with { RequiredMods = [] };

        var pooled = new string[facts.RequiredMods.Count];
        for (int i = 0; i < pooled.Length; i++)
        {
            var id = facts.RequiredMods[i];
            if (_modPool.TryGetValue(id, out var existing))
            {
                pooled[i] = existing;
            }
            else
            {
                if (_modPool.Count < 50_000) _modPool[id] = id;
                pooled[i] = id;
            }
        }
        return facts with { RequiredMods = pooled };
    }

    /// <summary>The real reader: single-pass hash, character sex, and UAR mod ids without LOH buffering.</summary>
    internal static CardFacts ReadFacts(string path, bool isCharacter, bool wantMods, CancellationToken cancellationToken)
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
            if (pngEnd <= 0 || pngEnd >= stream.Length)
                return new CardFacts(null, null, null);

            int? sex = isCharacter
                ? CardMetadataReader.TryReadCharacterSex(stream, pngEnd, cancellationToken)
                : null;

            stream.Position = pngEnd;
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var hashingStream = new HashingReadStream(stream, hasher);

            IReadOnlyList<string>? mods = null;
            if (wantMods)
            {
                CardModRequirements? required = null;
                if (stream.Length - pngEnd <= CardModRequirementsReader.MaxBytes)
                {
                    try { required = CardModRequirementsReader.ParseStream(hashingStream, cancellationToken); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { required = null; }
                }
                required ??= CardModRequirements.None;
                mods = required.Own.Count == 0 && required.Embedded.Count == 0
                    ? []
                    : required.Own.Concat(required.Embedded).Distinct(StringComparer.Ordinal).ToArray();
            }

            DrainToEnd(hashingStream, cancellationToken);
            var hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
            return new CardFacts(hash, sex, mods);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new CardFacts(null, null, null);
        }
    }

    private static void DrainToEnd(Stream stream, CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            while (stream.Read(buffer, 0, buffer.Length) > 0)
                cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private sealed class HashingReadStream(Stream inner, IncrementalHash hasher) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, count);
            if (read > 0) hasher.AppendData(buffer, offset, read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            int read = inner.Read(buffer);
            if (read > 0) hasher.AppendData(buffer[..read]);
            return read;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
