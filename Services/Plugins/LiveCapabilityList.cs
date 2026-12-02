using System.Collections;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services.Plugins;

/// <summary>
/// The capabilities of one type, read from the registry as they are now rather than
/// as they were when a service was built. Services that keep a list of providers
/// (the local import's <see cref="ImportService"/>, built before the plugins finish
/// loading since startup performance phase 2) see plugins that register later.
/// The registry's order is kept; the list is rebuilt only after the registry changes.
/// </summary>
public sealed class LiveCapabilityList<T> : IReadOnlyList<T> where T : class, IPluginCapability
{
    private sealed record Snapshot(int Version, IReadOnlyList<T> Items);

    private readonly CapabilityRegistry _registry;
    private Snapshot? _current;
    private int _version;

    public LiveCapabilityList(CapabilityRegistry registry)
    {
        _registry = registry;
        // Lives as long as the app's services, as the registry does.
        _registry.Changed += () => Interlocked.Increment(ref _version);
    }

    private IReadOnlyList<T> Current
    {
        get
        {
            var version = Volatile.Read(ref _version);
            var current = Volatile.Read(ref _current);
            if (current is not null && current.Version == version) return current.Items;
            // Read after the version: a commit in between bumps it again, so this
            // copy is never kept as newer than it is.
            var items = _registry.All<T>();
            Volatile.Write(ref _current, new Snapshot(version, items));
            return items;
        }
    }

    public T this[int index] => Current[index];

    public int Count => Current.Count;

    public IEnumerator<T> GetEnumerator() => Current.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
