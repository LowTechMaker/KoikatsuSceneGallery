using System.Diagnostics.CodeAnalysis;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Bounded least-recently-used in-memory cache. Not thread-safe; callers on a shared
/// instance must guard access or restrict usage to a single thread (such as the UI thread).
/// </summary>
public sealed class BoundedLruCache<TKey, TValue> where TKey : notnull
{
    private sealed class Entry(TKey key, TValue value)
    {
        public TKey Key { get; } = key;
        public TValue Value { get; set; } = value;
    }

    private readonly int _capacity;
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _map;
    private readonly LinkedList<Entry> _order = new();

    public BoundedLruCache(int capacity, IEqualityComparer<TKey>? comparer = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
        _map = new Dictionary<TKey, LinkedListNode<Entry>>(comparer);
    }

    public int Capacity => _capacity;

    public int Count => _map.Count;

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (_map.TryGetValue(key, out var node))
        {
            Promote(node);
            value = node.Value.Value;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Checks whether <paramref name="key"/> is cached without altering recency order.</summary>
    public bool TryPeek(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (_map.TryGetValue(key, out var node))
        {
            value = node.Value.Value;
            return true;
        }

        value = default;
        return false;
    }

    public TValue GetOrAdd(TKey key, Func<TKey, TValue> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (TryGet(key, out var existing))
            return existing;

        var created = factory(key);
        Set(key, created);
        return created;
    }

    public void Set(TKey key, TValue value)
    {
        if (_map.TryGetValue(key, out var existing))
        {
            existing.Value.Value = value;
            Promote(existing);
            return;
        }

        var node = new LinkedListNode<Entry>(new Entry(key, value));
        _order.AddFirst(node);
        _map[key] = node;

        while (_map.Count > _capacity && _order.Last is { } oldest)
        {
            _order.RemoveLast();
            _map.Remove(oldest.Value.Key);
        }
    }

    public bool Remove(TKey key)
    {
        if (!_map.Remove(key, out var node))
            return false;

        _order.Remove(node);
        return true;
    }

    public bool RemoveIf(TKey key, Predicate<TValue> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        if (!_map.TryGetValue(key, out var node) || !match(node.Value.Value))
            return false;

        _map.Remove(key);
        _order.Remove(node);
        return true;
    }

    public int RemoveWhere(Func<TKey, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var removed = 0;
        var node = _order.First;
        while (node is not null)
        {
            var next = node.Next;
            if (predicate(node.Value.Key))
            {
                _order.Remove(node);
                _map.Remove(node.Value.Key);
                removed++;
            }

            node = next;
        }

        return removed;
    }

    public void Clear()
    {
        _map.Clear();
        _order.Clear();
    }

    private void Promote(LinkedListNode<Entry> node)
    {
        if (!ReferenceEquals(_order.First, node))
        {
            _order.Remove(node);
            _order.AddFirst(node);
        }
    }
}
