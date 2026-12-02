namespace KoikatsuSceneGallery.Services.Plugins;

/// <summary>
/// Whether the services built on plugins exist yet: <see cref="ImportService"/>,
/// <c>ImportViewModel</c>, <see cref="AuthorPostService"/>, <c>ArtworkRefetchService</c>
/// and those built on them. Since startup performance phase 2 the window opens while
/// the plugins still load, so these are registered afterwards; a page or control that
/// looked one up before then, and found nothing, looks again on <see cref="Ready"/>.
/// When no plugin offers what they need they are never registered, and Ready still
/// comes, so the "needs a plugin" state can be shown for good.
/// </summary>
/// <remarks>UI thread only: set and raised there, read there.</remarks>
public sealed class PluginServicesReadiness
{
    public bool IsReady { get; private set; }

    /// <summary>Raised once, on the UI thread, after the plugin services were registered (or found not needed).</summary>
    public event Action? Ready;

    /// <summary>Runs <paramref name="action"/> now when ready, else once when it becomes so.</summary>
    public void WhenReady(Action action)
    {
        if (IsReady)
        {
            action();
            return;
        }
        void Once()
        {
            Ready -= Once;
            action();
        }
        Ready += Once;
    }

    internal void MarkReady()
    {
        if (IsReady) return;
        IsReady = true;
        Ready?.Invoke();
    }
}
