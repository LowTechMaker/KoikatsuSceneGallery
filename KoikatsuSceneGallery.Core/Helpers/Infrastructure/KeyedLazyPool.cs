using System.Diagnostics.CodeAnalysis;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Caches lazily created per-key objects (such as tab-scoped controls) so
/// unvisited tabs pay zero instantiation cost.
/// </summary>
public sealed class KeyedLazyPool<TKey, TValue> where TKey : notnull
{
    private readonly Dictionary<TKey, TValue> _entries;

    public KeyedLazyPool(IEqualityComparer<TKey>? comparer = null)
    {
        _entries = new Dictionary<TKey, TValue>(comparer);
    }

    public int Count => _entries.Count;

    public IReadOnlyCollection<KeyValuePair<TKey, TValue>> CreatedEntries => _entries;

    public IReadOnlyCollection<TValue> CreatedValues => _entries.Values;

    public bool Contains(TKey key) => _entries.ContainsKey(key);

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
        => _entries.TryGetValue(key, out value);

    public TValue GetOrCreate(TKey key, Func<TKey, TValue> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (_entries.TryGetValue(key, out var existing))
            return existing;

        var created = factory(key);
        _entries[key] = created;
        return created;
    }

    public void Clear() => _entries.Clear();
}
