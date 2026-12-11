namespace SceneGallery.PluginSdk;

/// <summary>
/// Entry point of a plugin. The host creates the type named in the plugin's
/// <c>plugin.json</c>, calls <see cref="InitializeAsync"/> once, and later
/// <see cref="IAsyncDisposable.DisposeAsync"/> once.
/// </summary>
/// <remarks>
/// Name, version and description come from the manifest only; the entry type
/// does not repeat them. A plugin does its work through the capabilities it
/// registers on the context, and may register several separate objects.
/// </remarks>
public interface IPlugin : IAsyncDisposable
{
    /// <summary>
    /// Declares settings, actions and capabilities, and builds the plugin's
    /// own objects. Must not do network I/O: the host gives this a short
    /// deadline and treats a plugin that misses it as failed to load.
    /// Registration through <paramref name="context"/> is accepted only until
    /// this task completes.
    /// </summary>
    Task InitializeAsync(IPluginContext context, CancellationToken ct);
}
