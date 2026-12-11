namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Thread-safe implementation of <see cref="IBackgroundActivityCenter"/>.
/// Maintains insertion order, clamps progress values, ignores stale overlapping
/// scopes, and invokes <see cref="Changed"/> outside its internal lock.
/// </summary>
public sealed class BackgroundActivityCenter : IBackgroundActivityCenter
{
    private readonly Lock _gate = new();
    private readonly List<Entry> _entries = [];
    private long _nextToken;

    public event Action? Changed;

    public IReadOnlyList<BackgroundActivitySnapshot> Snapshot()
    {
        lock (_gate)
        {
            if (_entries.Count == 0) return [];
            var result = new BackgroundActivitySnapshot[_entries.Count];
            for (var i = 0; i < _entries.Count; i++)
                result[i] = _entries[i].ToSnapshot();
            return result;
        }
    }

    public IBackgroundActivityScope Begin(
        string id,
        string title,
        Action? cancel = null,
        string detail = "",
        double? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var token = Interlocked.Increment(ref _nextToken);
        var entry = new Entry(
            id,
            token,
            title ?? string.Empty,
            detail ?? string.Empty,
            NormalizeProgress(progress),
            cancel);

        lock (_gate)
        {
            var index = IndexOf(id);
            if (index >= 0) _entries[index] = entry;
            else _entries.Add(entry);
        }

        Changed?.Invoke();
        return new Scope(this, id, token);
    }

    private void Report(string id, long token, string? detail, double? progress)
    {
        var normalizedDetail = detail ?? string.Empty;
        var normalizedProgress = NormalizeProgress(progress);
        var changed = false;

        lock (_gate)
        {
            var index = IndexOf(id);
            if (index < 0) return;
            var current = _entries[index];
            if (current.Token != token) return;
            if (string.Equals(current.Detail, normalizedDetail, StringComparison.Ordinal)
                && Nullable.Equals(current.Progress, normalizedProgress))
            {
                return;
            }

            _entries[index] = current with { Detail = normalizedDetail, Progress = normalizedProgress };
            changed = true;
        }

        if (changed) Changed?.Invoke();
    }

    private void SetTitle(string id, long token, string title)
    {
        var normalizedTitle = title ?? string.Empty;
        var changed = false;

        lock (_gate)
        {
            var index = IndexOf(id);
            if (index < 0) return;
            var current = _entries[index];
            if (current.Token != token) return;
            if (string.Equals(current.Title, normalizedTitle, StringComparison.Ordinal)) return;

            _entries[index] = current with { Title = normalizedTitle };
            changed = true;
        }

        if (changed) Changed?.Invoke();
    }

    private void SetCancel(string id, long token, Action? cancel)
    {
        var changed = false;

        lock (_gate)
        {
            var index = IndexOf(id);
            if (index < 0) return;
            var current = _entries[index];
            if (current.Token != token) return;
            if (ReferenceEquals(current.Cancel, cancel)) return;

            _entries[index] = current with { Cancel = cancel };
            changed = true;
        }

        if (changed) Changed?.Invoke();
    }

    private void End(string id, long token)
    {
        var removed = false;

        lock (_gate)
        {
            var index = IndexOf(id);
            if (index < 0) return;
            if (_entries[index].Token != token) return;
            _entries.RemoveAt(index);
            removed = true;
        }

        if (removed) Changed?.Invoke();
    }

    private int IndexOf(string id)
        => IndexOfId(_entries, id, static entry => entry.Id);

    public static int IndexOfId<T>(IReadOnlyList<T> items, string id, Func<T, string> getId)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (string.Equals(getId(items[i]), id, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    private static double? NormalizeProgress(double? progress)
    {
        if (progress is not { } value || double.IsNaN(value) || double.IsInfinity(value))
            return null;
        return Math.Clamp(value, 0.0, 1.0);
    }

    private sealed record Entry(
        string Id,
        long Token,
        string Title,
        string Detail,
        double? Progress,
        Action? Cancel)
    {
        public BackgroundActivitySnapshot ToSnapshot()
            => new(Id, Title, Detail, Progress, Cancel);
    }

    private sealed class Scope(BackgroundActivityCenter owner, string id, long token) : IBackgroundActivityScope
    {
        private int _disposed;

        public string Id => id;

        public void Report(string? detail = null, double? progress = null)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            owner.Report(id, token, detail, progress);
        }

        public void SetTitle(string title)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            owner.SetTitle(id, token, title);
        }

        public void SetCancel(Action? cancel)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            owner.SetCancel(id, token, cancel);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            owner.End(id, token);
        }
    }
}
