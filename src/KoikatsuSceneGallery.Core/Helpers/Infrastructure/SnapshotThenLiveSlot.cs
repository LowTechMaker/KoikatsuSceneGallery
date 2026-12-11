namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Holds a value that a start-up snapshot may fill first and a live read always
/// replaces. The two arrive on different threads; the checks and the writes happen
/// under one lock, so a snapshot that finishes loading after a live read can never
/// put the older content back, and a superseded live read cannot land at all.
/// </summary>
public sealed class SnapshotThenLiveSlot<T> where T : class
{
    private readonly Lock _gate = new();
    private T? _value;

    /// <summary>The current value; lock-free, safe from any thread.</summary>
    public T? Value => Volatile.Read(ref _value);

    public bool HasValue => Value is not null;

    /// <summary>Stores the snapshot only when nothing (snapshot or live) is there yet.</summary>
    public bool TryPublishSnapshot(T snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            if (_value is not null)
                return false;
            Volatile.Write(ref _value, snapshot);
            return true;
        }
    }

    /// <summary>
    /// Stores a live result when <paramref name="isCurrent"/> still holds at the moment
    /// of writing (a later read did not start meanwhile).
    /// </summary>
    public bool TryPublishLive(T live, Func<bool> isCurrent)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(isCurrent);
        lock (_gate)
        {
            if (!isCurrent())
                return false;
            Volatile.Write(ref _value, live);
            return true;
        }
    }
}
