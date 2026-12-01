using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services.Plugins;

/// <summary>A capability object and who offered it.</summary>
internal sealed record CapabilityRegistration(Type CapabilityType, object Instance);

/// <summary>
/// Every capability the app can use, by capability interface. Replaces the
/// chain of <c>if (plugin is X)</c> checks: plugins and built-ins register
/// explicitly, and queries never depend on load order.
/// </summary>
/// <remarks>
/// Order of <see cref="All{T}"/>: installed plugins by id, then built-ins,
/// each in the order the owner registered them. Code that needs "a single
/// provider" asks for one by <see cref="IProviderCapability.ProviderId"/>
/// instead of taking the first entry, so a built-in can never displace an
/// installed plugin by accident.
/// </remarks>
public sealed class CapabilityRegistry
{
    private sealed record Entry(string OwnerId, bool BuiltIn, int Sequence, Type CapabilityType, object Instance);

    private readonly object _gate = new();
    private readonly List<Entry> _entries = [];
    private int _sequence;

    public event Action? Changed;

    /// <summary>Capabilities of type <typeparamref name="T"/> in the documented order.</summary>
    public IReadOnlyList<T> All<T>() where T : class, IPluginCapability
    {
        lock (_gate)
        {
            return [.. Sorted().Where(e => e.CapabilityType == typeof(T)).Select(e => (T)e.Instance)];
        }
    }

    /// <summary>The capability for one platform, or null when no loaded plugin offers it.</summary>
    public T? ForProvider<T>(string providerId) where T : class, IProviderCapability
    {
        lock (_gate)
        {
            return _entries
                .Where(e => e.CapabilityType == typeof(T))
                .Select(e => (T)e.Instance)
                .FirstOrDefault(c => string.Equals(c.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Capabilities of type <typeparamref name="T"/> offered by one plugin (or built-in) id.</summary>
    public IReadOnlyList<T> ForPlugin<T>(string pluginId) where T : class, IPluginCapability
    {
        lock (_gate)
        {
            return [.. Sorted()
                .Where(e => e.CapabilityType == typeof(T)
                            && string.Equals(e.OwnerId, pluginId, StringComparison.OrdinalIgnoreCase))
                .Select(e => (T)e.Instance)];
        }
    }

    /// <summary>
    /// Adds what one owner registered during its initialization. A provider
    /// capability whose ProviderId is already taken for the same capability
    /// type is refused; the returned list says which, in words for the
    /// plugin list. Everything else is accepted.
    /// </summary>
    internal IReadOnlyList<string> Commit(string ownerId, bool builtIn, IReadOnlyList<CapabilityRegistration> registrations)
    {
        var problems = new List<string>();
        lock (_gate)
        {
            foreach (var registration in registrations)
            {
                if (typeof(IProviderCapability).IsAssignableFrom(registration.CapabilityType)
                    && registration.Instance is IProviderCapability provider)
                {
                    var taken = _entries.FirstOrDefault(e =>
                        e.CapabilityType == registration.CapabilityType
                        && e.Instance is IProviderCapability existing
                        && string.Equals(existing.ProviderId, provider.ProviderId, StringComparison.OrdinalIgnoreCase));
                    if (taken is not null)
                    {
                        problems.Add(
                            $"{registration.CapabilityType.Name} for '{provider.ProviderId}' was not registered: '{taken.OwnerId}' already provides it.");
                        continue;
                    }
                }

                _entries.Add(new Entry(ownerId, builtIn, _sequence++, registration.CapabilityType, registration.Instance));
            }
        }

        if (registrations.Count > problems.Count)
            Changed?.Invoke();
        return problems;
    }

    /// <summary>Capability interfaces a registration under <paramref name="declared"/> stands for.</summary>
    /// <remarks>
    /// <c>Register&lt;IArtworkSource&gt;(x)</c> registers exactly that interface.
    /// <c>Register(x)</c> with a concrete class (type inferred) registers every
    /// capability interface the class implements, which is what a caller who
    /// did not spell out an interface expects.
    /// </remarks>
    internal static IReadOnlyList<Type> CapabilityTypesFor(Type declared)
    {
        if (declared == typeof(IPluginCapability) || declared == typeof(IProviderCapability))
            throw new ArgumentException(
                $"Register a capability interface such as {nameof(IArtworkSource)}, not the marker {declared.Name}.");

        if (declared.IsInterface)
            return [declared];

        var types = declared.GetInterfaces()
            .Where(i => typeof(IPluginCapability).IsAssignableFrom(i)
                        && i != typeof(IPluginCapability)
                        && i != typeof(IProviderCapability))
            .OrderBy(i => i.FullName, StringComparer.Ordinal)
            .ToList();
        if (types.Count == 0)
            throw new ArgumentException($"{declared.FullName} implements no capability interface.");
        return types;
    }

    private IEnumerable<Entry> Sorted()
        => _entries
            .OrderBy(e => e.BuiltIn)
            .ThenBy(e => e.OwnerId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Sequence);
}
