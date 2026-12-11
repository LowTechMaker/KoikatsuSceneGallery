using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Windows.ApplicationModel.Resources;

namespace KoikatsuSceneGallery.Helpers;

internal static class UiText
{
    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, string> Cache = new();
    private static string _languageOverride = "";
    private static string? _priFilePath;
    private static ResourceManager? _manager;
    private static ResourceContext? _context;
    private static ResourceLoader? _fallbackLoader;
    private static bool _initialized;

    public static void ConfigureLanguage(string? languageTag)
        => ConfigureLanguage(languageTag, priFilePath: null);

    internal static void ConfigureLanguage(string? languageTag, string? priFilePath)
    {
        var trimmed = languageTag?.Trim() ?? "";
        var effective = string.IsNullOrEmpty(trimmed)
            ? AppLanguageResolver.ResolveEffective(null, AppLanguage.GetSystemPreferredLanguages())
            : AppLanguageResolver.TryMapToSupported(trimmed) ?? AppLanguageResolver.DefaultLanguage;

        lock (Gate)
        {
            _languageOverride = effective;
            _priFilePath = priFilePath;
            _manager = null;
            _context = null;
            _fallbackLoader = null;
            _initialized = false;
            Cache.Clear();
        }
    }

    /// <summary>
    /// The PRI file shipped beside the executable, or null when there is none.
    /// </summary>
    /// <remarks>
    /// MRT Core has no default PRI file for an unpackaged app: the parameterless
    /// <see cref="ResourceManager"/> looks for <c>resources.pri</c>, while the published
    /// layout carries the PRI under the executable's own name. Passing the file that is
    /// actually there is the documented way to load it — passing nothing is how the
    /// shipped build ended up silently falling back to the system language.
    /// </remarks>
    internal static string? FindShippedPriFile()
        => FindPriFile(AppContext.BaseDirectory, Assembly.GetEntryAssembly()?.GetName().Name);

    /// <summary>For tests: the PRI file <paramref name="baseDirectory"/> holds, if any.</summary>
    internal static string? FindPriFile(string baseDirectory, string? moduleName)
    {
        foreach (var candidate in new[] { "resources.pri", moduleName is { Length: > 0 } ? moduleName + ".pri" : null })
        {
            if (string.IsNullOrEmpty(candidate))
                continue;
            var path = Path.Combine(baseDirectory, candidate);
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    /// <summary>
    /// The localized string for <paramref name="key"/>, or the key itself when
    /// there is no such resource.
    /// </summary>
    /// <remarks>
    /// <see cref="ResourceLoader.GetString"/> throws when a resource is
    /// missing, and this is called from property getters that XAML evaluates
    /// during layout — where an exception takes the whole window down. A
    /// missing string is a mistake worth seeing, not worth crashing over, so it
    /// surfaces as the key: visible in the UI, obvious in a screenshot, and
    /// harmless. This also covers the case of a running build meeting resources
    /// that were replaced underneath it.
    /// </remarks>
    public static string Get(string key) =>
        Cache.GetOrAdd(key, Resolve);

    private static string Resolve(string key)
    {
        ResourceManager? manager;
        ResourceContext? context;
        ResourceLoader? fallbackLoader;
        lock (Gate)
        {
            if (!_initialized)
            {
                try
                {
                    var priFilePath = _priFilePath ?? FindShippedPriFile();
                    var createdManager = priFilePath is { Length: > 0 }
                        ? new ResourceManager(priFilePath)
                        : new ResourceManager();
                    var createdContext = createdManager.CreateResourceContext();
                    if (!string.IsNullOrEmpty(_languageOverride))
                        createdContext.QualifierValues["Language"] = _languageOverride;

                    _manager = createdManager;
                    _context = createdContext;
                }
                catch (Exception)
                {
                    _manager = null;
                    _context = null;
                    try
                    {
                        _fallbackLoader = new ResourceLoader();
                    }
                    catch (Exception)
                    {
                        _fallbackLoader = null;
                    }
                }
                finally
                {
                    _initialized = true;
                }
            }

            manager = _manager;
            context = _context;
            fallbackLoader = _fallbackLoader;
        }

        try
        {
            var normalizedKey = key.Replace('.', '/');
            string? value = null;
            if (manager is not null && context is not null)
            {
                var mapKey = "Resources/" + normalizedKey;
                value = manager.MainResourceMap.TryGetValue(mapKey, context)?.ValueAsString;
            }

            if (string.IsNullOrEmpty(value) && fallbackLoader is not null)
                value = fallbackLoader.GetString(normalizedKey);

            return string.IsNullOrEmpty(value) ? key : value;
        }
        catch (Exception)
        {
            return key;
        }
    }

    public static string Format(string key, params object?[] args)
    {
        var format = Get(key);
        try
        {
            return string.Format(format, args);
        }
        catch (FormatException)
        {
            // A placeholder count that does not match the arguments is the same
            // class of mistake, and just as unworthy of a crash.
            return format;
        }
    }
}
