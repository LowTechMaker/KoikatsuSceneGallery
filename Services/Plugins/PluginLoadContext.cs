using System.Reflection;
using System.Runtime.Loader;

namespace KoikatsuSceneGallery.Services.Plugins;

/// <summary>
/// Isolated load context for one plugin. When a deps.json sits next to the
/// assembly, <see cref="AssemblyDependencyResolver"/> resolves the plugin's
/// own dependencies from its folder (folder-based dev layout). When there is
/// no deps.json (single-file deployment), the resolver is skipped and every
/// assembly request falls through to the default context.
/// The contracts assembly (SceneGallery.PluginSdk) and the shared Core
/// (SceneGallery.PluginCore, ADR-005) are never loaded here: returning null
/// defers them to the default context, so every plugin and the app share one
/// copy, type identity holds across the boundary, and plugins on the same
/// browser profile reach the same Core instance. A Core DLL a plugin ships
/// in its own folder by mistake is therefore ignored.
/// </summary>
internal sealed class PluginLoadContext : AssemblyLoadContext
{
    /// <summary>
    /// Kept here rather than taken from <see cref="PluginCatalog"/> and
    /// <see cref="CoreLoader"/> so this file can be compiled on its own by
    /// eng/PluginLoadProbe, which validates built plugins outside the app.
    /// </summary>
    internal const string ContractsAssemblyName = "SceneGallery.PluginSdk";

    private const string CoreAssemblyName = "SceneGallery.PluginCore";

    private readonly AssemblyDependencyResolver? _resolver;

    public PluginLoadContext(string pluginAssemblyPath)
        : base(name: Path.GetFileNameWithoutExtension(pluginAssemblyPath))
    {
        var depsFile = Path.ChangeExtension(pluginAssemblyPath, ".deps.json");
        if (File.Exists(depsFile))
            _resolver = new AssemblyDependencyResolver(pluginAssemblyPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is ContractsAssemblyName or CoreAssemblyName)
            return null;

        var path = _resolver?.ResolveAssemblyToPath(assemblyName);
        if (path is null) return null;

        if (IsProcessWideAssembly(assemblyName.Name))
            return LoadShared(assemblyName.Name!, path);

        return LoadFromAssemblyPath(path);
    }

    /// <summary>
    /// WebView2/WinRT keep process-wide COM wrapper state. Share these
    /// assemblies across plugins so two WebView2 plugins do not each
    /// initialize their own isolated WinRT runtime — and, more importantly,
    /// so a <c>CoreWebView2</c> handed across the Core boundary keeps one type
    /// identity. A plugin that compiles against the projection (CsWinRT)
    /// carries its own copies next to the DLL, which is exactly why they are
    /// redirected rather than loaded here.
    /// </summary>
    internal static bool IsProcessWideAssembly(string? name)
        => name is "Microsoft.Web.WebView2.Core"
            or "Microsoft.Web.WebView2.Core.Projection"
            or "Microsoft.Windows.SDK.NET"
            or "WinRT.Runtime";

    /// <summary>
    /// The app ships these next to the executable, so that copy wins; a
    /// plugin's copy is only used when the app has none. Loading the same
    /// identity twice into the default context is an error, hence the lookup.
    /// </summary>
    private static Assembly LoadShared(string name, string pluginPath)
    {
        var loaded = AssemblyLoadContext.Default.Assemblies
            .FirstOrDefault(assembly => string.Equals(assembly.GetName().Name, name, StringComparison.Ordinal));
        if (loaded is not null) return loaded;
        var fromApp = Path.Combine(AppContext.BaseDirectory, name + ".dll");
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(File.Exists(fromApp) ? fromApp : pluginPath);
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is not null ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
    }
}
