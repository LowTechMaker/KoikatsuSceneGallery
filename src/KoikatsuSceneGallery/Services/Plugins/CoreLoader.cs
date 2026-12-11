using System.Reflection;
using System.Runtime.Loader;

namespace KoikatsuSceneGallery.Services.Plugins;

/// <summary>What is known about the installed shared Core.</summary>
/// <param name="Version">Installed version (major.minor), or null when not installed or unreadable.</param>
/// <param name="Problem">Why Core is unusable, when it is installed but cannot be loaded.</param>
internal sealed record CoreStatus(Version? Version, string? Problem);

/// <summary>
/// Loads SceneGallery.PluginCore from Plugins\SceneGallery.PluginCore\ into the
/// default load context (ADR-005), so all plugins share one copy and one set of
/// browser sessions. Plugin load contexts defer the name to the default context.
/// </summary>
internal static class CoreLoader
{
    public const string AssemblyName = "SceneGallery.PluginCore";
    public const string FolderName = AssemblyName;

    public static CoreStatus Load(string pluginsDirectory, Action<Exception> logError)
    {
        var path = Path.Combine(pluginsDirectory, FolderName, AssemblyName + ".dll");
        if (!File.Exists(path))
            return new CoreStatus(null, null);

        Version? version = null;
        try
        {
            version = System.Reflection.AssemblyName.GetAssemblyName(path).Version;
            AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            return new CoreStatus(version is null ? null : new Version(version.Major, version.Minor), null);
        }
        catch (Exception ex)
        {
            logError(ex);
            return new CoreStatus(null, $"SceneGallery.PluginCore {version?.ToString(2) ?? ""} is installed but could not be loaded: {ex.Message}".Replace("  ", " "));
        }
    }

    /// <summary>
    /// Null when <paramref name="required"/> is satisfied, otherwise the reason
    /// for the plugin list. Same major version, at least the required minor.
    /// </summary>
    public static string? Check(Version? required, CoreStatus core)
    {
        if (required is null) return null;
        var wanted = $"SceneGallery.PluginCore {required.Major}.{required.Minor} or later (same major version)";
        if (core.Problem is not null)
            return $"Needs {wanted}. {core.Problem}";
        if (core.Version is null)
            return $"Needs {wanted}, which is not installed. Install it into Plugins\\{FolderName}\\.";
        if (core.Version.Major != required.Major || core.Version.Minor < required.Minor)
            return $"Needs {wanted}; version {core.Version.Major}.{core.Version.Minor} is installed.";
        return null;
    }
}
