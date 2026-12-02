namespace KoikatsuSceneGallery.Services;

/// <remarks>
/// Safe to read from any thread while a registration is added: the services built on
/// plugins are added after the window is up (startup performance phase 2), while
/// background work may be looking services up.
/// </remarks>
public sealed class AppServiceRegistry
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Type Type, string? Key), object> _services = new();

    internal void Add<T>(T service, string? key = null) where T : class
    {
        if (!_services.TryAdd((typeof(T), key), service))
            throw new ArgumentException($"Service {typeof(T).Name} ({key ?? "default"}) is already registered.");
    }

    public T GetRequiredService<T>(string? key = null) where T : class
        => GetService<T>(key)
           ?? throw new InvalidOperationException($"Service {typeof(T).Name} ({key ?? "default"}) is not registered.");

    public T? GetService<T>(string? key = null) where T : class
        => _services.TryGetValue((typeof(T), key), out var service) ? (T)service : null;
}
