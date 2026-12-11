namespace KoikatsuSceneGallery.Services;

/// <summary>Immutable snapshot of one active background task.</summary>
public sealed record BackgroundActivitySnapshot(
    string Id,
    string Title,
    string Detail,
    double? Progress,
    Action? Cancel);

/// <summary>
/// Handle for a running background activity. Disposing the scope ends the activity
/// unless a newer scope with the same <see cref="Id"/> has superseded it.
/// </summary>
public interface IBackgroundActivityScope : IDisposable
{
    string Id { get; }
    void Report(string? detail = null, double? progress = null);
    void SetTitle(string title);
    void SetCancel(Action? cancel);
}

/// <summary>
/// App-wide push coordinator for long-running background activities shown in the
/// title bar's activity list.
/// </summary>
public interface IBackgroundActivityCenter
{
    event Action? Changed;

    IReadOnlyList<BackgroundActivitySnapshot> Snapshot();

    IBackgroundActivityScope Begin(
        string id,
        string title,
        Action? cancel = null,
        string detail = "",
        double? progress = null);
}

/// <summary>No-op activity center for headless callers and unit tests.</summary>
public sealed class NullBackgroundActivityCenter : IBackgroundActivityCenter
{
    public static readonly NullBackgroundActivityCenter Instance = new();

    private NullBackgroundActivityCenter() { }

    public event Action? Changed { add { } remove { } }

    public IReadOnlyList<BackgroundActivitySnapshot> Snapshot() => [];

    public IBackgroundActivityScope Begin(
        string id,
        string title,
        Action? cancel = null,
        string detail = "",
        double? progress = null) => NullScope.Instance;

    private sealed class NullScope : IBackgroundActivityScope
    {
        public static readonly NullScope Instance = new();

        public string Id => string.Empty;
        public void Report(string? detail = null, double? progress = null) { }
        public void SetTitle(string title) { }
        public void SetCancel(Action? cancel) { }
        public void Dispose() { }
    }
}
