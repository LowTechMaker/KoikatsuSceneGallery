using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using KoikatsuSceneGallery.Services.Plugins;
using SceneGallery.PluginSdk;

if (args.Length == 0) throw new ArgumentException("Pass one or more plugin DLL paths; no directory is scanned or modified.");

// --app <dir>: a host build folder (the one that contains Plugins\). Core is
// installed there, not with the plugin, so a plugin that needs it can only be
// probed the way the app loads it. Everything else next to the app (WebView2,
// WinRT, the WinAppSDK assemblies) is resolved into the default context too.
string? appDirectory = null;
var pluginPaths = args.ToList();
var appIndex = pluginPaths.IndexOf("--app");
if (appIndex >= 0)
{
    if (appIndex + 1 >= pluginPaths.Count) throw new ArgumentException("--app needs a folder.");
    appDirectory = Path.GetFullPath(pluginPaths[appIndex + 1]);
    pluginPaths.RemoveRange(appIndex, 2);
    if (pluginPaths.Count == 0) throw new ArgumentException("--app was given but no plugin DLL paths.");
}
if (appDirectory is not null)
{
    AssemblyLoadContext.Default.Resolving += (_, name) =>
    {
        var candidate = Path.Combine(appDirectory, name.Name + ".dll");
        return File.Exists(candidate) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate) : null;
    };
    // Same layout CoreLoader reads at run time (Services/Plugins/CoreLoader.cs).
    var corePath = Path.Combine(appDirectory, "Plugins", "SceneGallery.PluginCore", "SceneGallery.PluginCore.dll");
    if (!File.Exists(corePath))
        throw new FileNotFoundException($"Core is not installed in {Path.Combine(appDirectory, "Plugins", "SceneGallery.PluginCore")}; pass the app folder of a build, or drop --app for a Core-free plugin.", corePath);
    AssemblyLoadContext.Default.LoadFromAssemblyPath(corePath);
    Console.WriteLine($"Core: {Path.GetFileName(corePath)} v{AssemblyName.GetAssemblyName(corePath).Version} into the default context.");
}

// The host loads exactly one SDK, into its own default context. A plugin that
// ships its own copy breaks type identity across the boundary, so the identity
// is asserted before anything else. AssemblyVersion stays 2.0.0.0 for every
// 2.x package (2.1 only adds API), so 2.0 and 2.1 plugins bind to the same copy.
if (typeof(IPlugin).Assembly.GetName().Version != new Version(2, 0, 0, 0))
    throw new InvalidOperationException("SDK assembly identity changed.");

// The minor this probe provides, read the way PluginService.ReadHostSdkVersion does.
var providedSdkText = typeof(IPlugin).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
var providedSdk = Version.TryParse(providedSdkText.Split('+', '-')[0], out var parsedProvided)
    ? new Version(parsedProvided.Major, parsedProvided.Minor)
    : new Version(2, 0);

foreach (var argument in pluginPaths)
{
    var path = Path.GetFullPath(argument);
    if (!File.Exists(path)) throw new FileNotFoundException("Plugin missing", path);

    // ADR-005: the plugin is described by plugin.json, which the SDK's build
    // targets generate. Without it the app lists the plugin as failed without
    // loading it, so a probe run on a manifest-less build proves nothing.
    var manifestPath = Path.Combine(Path.GetDirectoryName(path)!, "plugin.json");
    if (!File.Exists(manifestPath))
        throw new InvalidOperationException($"No plugin.json next to {path}; was the project built with SceneGalleryPluginId set?");
    using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
    var root = manifest.RootElement;
    var id = root.GetProperty("id").GetString();
    var entryTypeName = root.GetProperty("entryType").GetString();
    var declaredAssembly = root.GetProperty("assembly").GetString();
    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(entryTypeName))
        throw new InvalidOperationException($"plugin.json next to {path} has no id or entryType.");
    if (!string.Equals(declaredAssembly, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException($"plugin.json names {declaredAssembly}, but the probe was given {Path.GetFileName(path)}.");
    var requiredSdk = root.GetProperty("requires").GetProperty("sdk").GetString() ?? "";
    var sdkVersion = Version.TryParse(requiredSdk.Contains('.') ? requiredSdk : requiredSdk + ".0", out var parsedSdk)
        ? parsedSdk
        : null;
    if (sdkVersion is null || sdkVersion.Major != providedSdk.Major || sdkVersion.Minor > providedSdk.Minor)
        throw new InvalidOperationException($"plugin.json requires SDK {requiredSdk}; this build provides SDK {providedSdk.ToString(2)}.");

    var context = new PluginLoadContext(path);
    var assembly = context.LoadFromAssemblyPath(path);
    var assemblyName = assembly.GetName();
    if (!string.Equals(assemblyName.Name + ".dll", Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException($"Assembly name {assemblyName.Name} does not match its file name.");

    var plugins = assembly.GetExportedTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IPlugin).IsAssignableFrom(t))
        .ToArray();
    if (plugins.Length != 1)
        throw new InvalidOperationException($"Expected exactly one public SDK entry point, found {plugins.Length}: {path}");
    var type = plugins[0];
    if (!string.Equals(type.FullName, entryTypeName, StringComparison.Ordinal))
        throw new InvalidOperationException($"plugin.json names entry type {entryTypeName}, but the assembly exposes {type.FullName}.");

    // The manifest version is the one the app shows and compares, so it has to
    // be the version that was actually built into the assembly.
    var manifestVersion = root.GetProperty("version").GetString() ?? "";
    if (Version.TryParse(manifestVersion.Split('-', '+')[0], out var declaredVersion)
        && assemblyName.Version is { } assemblyVersion
        && (assemblyVersion.Major != declaredVersion.Major
            || assemblyVersion.Minor != declaredVersion.Minor
            || (declaredVersion.Build > 0 && assemblyVersion.Build != declaredVersion.Build)))
        throw new InvalidOperationException($"plugin.json says version {manifestVersion}, but the assembly is {assemblyVersion}.");

    if (context.Assemblies.Any(a => a.GetName().Name == PluginLoadContext.ContractsAssemblyName))
        throw new InvalidOperationException("SDK was loaded into the plugin's own context; delete the copy next to the plugin.");
    if (File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "SceneGallery.PluginCore.dll")))
        throw new InvalidOperationException("The plugin ships its own SceneGallery.PluginCore.dll; Core is installed with the app, not with the plugin.");

    var instance = (IPlugin)Activator.CreateInstance(type)!;
    try
    {
        // One plugin is one platform: every provider capability it offers has
        // to report the same id, because that id keys the user's folders and
        // sidecars. Reading the property needs no initialization (it is
        // constant in every real plugin), so this stays an offline check.
        // Contract capabilities inherit ProviderId instead of redeclaring it,
        // and Type.GetProperty does not see inherited interface members, so
        // the property is read from the interface that declares it.
        static string? ReadProviderId(Type capability, object instance)
        {
            var declaring = capability.GetProperty(nameof(IProviderCapability.ProviderId)) is not null
                ? capability
                : capability.GetInterface(nameof(IProviderCapability));
            return declaring?.GetProperty(nameof(IProviderCapability.ProviderId))?.GetValue(instance) as string;
        }

        var providerIds = type.GetInterfaces()
            .Where(i => typeof(IProviderCapability).IsAssignableFrom(i) && i != typeof(IProviderCapability))
            .Select(i => (Capability: i.Name, Value: ReadProviderId(i, instance)))
            .Where(p => !string.IsNullOrEmpty(p.Value))
            .ToArray();
        // Several capabilities of one plugin are expected to share the id; only
        // two different ids mean it spans two platforms.
        var distinctIds = providerIds.Select(p => p.Value).Distinct(StringComparer.Ordinal).ToArray();
        if (distinctIds.Length > 1)
            throw new InvalidOperationException($"{id} reports different ProviderIds: {string.Join(", ", providerIds.Select(p => $"{p.Capability}={p.Value}"))}");

        var capabilities = type.GetInterfaces().Select(i => i.Name).Where(n => n != nameof(IPlugin)).Order(StringComparer.Ordinal);
        Console.WriteLine($"PASS: {id} ({assemblyName.Name}); ProviderId={(distinctIds.Length == 1 ? distinctIds[0] : "-")}; capabilities={string.Join(',', capabilities)}; manifest=v{manifestVersion}; SDK=default context");
    }
    finally
    {
        await instance.DisposeAsync();
    }
}

if (AssemblyLoadContext.All.SelectMany(c => c.Assemblies).Count(a => a.GetName().Name == PluginLoadContext.ContractsAssemblyName) != 1)
    throw new InvalidOperationException("Multiple runtime SDK assemblies found.");

Console.WriteLine("PASS: plugin manifests, entry points, ProviderId consistency and SDK identity; no login, network, or browser initialization was performed.");
