using SceneGallery.PluginSdk;

namespace SceneGallery.Plugin.Example;

/// <summary>
/// Entry point (the type named by <c>SceneGalleryPluginEntryType</c> in the
/// project file). It is the composition root of the plugin: it creates the
/// capability objects, declares the plugin's settings, and disposes them.
/// What the app can use is what <see cref="InitializeAsync"/> registers — the
/// app never sees this class.
/// </summary>
/// <remarks>
/// <see cref="InitializeAsync"/> must not do network I/O: the host gives it ten
/// seconds and treats a timeout as a failed plugin. Fetching belongs in the
/// capability methods, which are called later and can take as long as the work
/// needs (under the plugin's own rate limiting).
/// </remarks>
public sealed class ExamplePlugin : IPlugin
{
    private readonly ExampleAuthorService _authors;
    private ExampleAuthorSource? _authorsSource;

    public ExamplePlugin() : this(new ExampleAuthorService(new FakeAuthorSource())) { }
    internal ExamplePlugin(ExampleAuthorService authors) => _authors = authors;

    public Task InitializeAsync(IPluginContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        context.Log.Info("Example plugin uses local fake data.");

        // Anything the app should offer goes through Register; the host sorts
        // capabilities by plugin id, so declaration order does not matter.
        _authorsSource = new ExampleAuthorSource(_authors);
        context.Register<IAuthorSource>(_authorsSource);

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _authorsSource?.Dispose();
        return ValueTask.CompletedTask;
    }
}
