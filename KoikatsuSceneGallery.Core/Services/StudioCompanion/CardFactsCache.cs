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
                _facts[key] = facts;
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
                    _facts = new Dictionary<string, CardFacts>(document.Facts, StringComparer.Ordinal);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
            }
        }
    }

    /// <summary>The real reader: the payload hash, a character's sex, and the UAR mod ids.</summary>
    internal static CardFacts ReadFacts(string path, bool isCharacter, bool wantMods, CancellationToken cancellationToken)
    {
        var hash = CardPayloadHash.TryCompute(path, cancellationToken);
        if (hash is null) return new CardFacts(null, null, null);

        int? sex = null;
        if (isCharacter && CharacterCardParser.TryParse(path) is { Sex: CharacterMetadata.SexMale or CharacterMetadata.SexFemale } chara)
            sex = chara.Sex;

        IReadOnlyList<string>? mods = null;
        if (wantMods)
        {
            var required = CardModRequirementsReader.TryRead(path, cancellationToken) ?? CardModRequirements.None;
            mods = required.Own.Concat(required.Embedded).Distinct(StringComparer.Ordinal).ToArray();
        }

        return new CardFacts(hash, sex, mods);
    }
}
