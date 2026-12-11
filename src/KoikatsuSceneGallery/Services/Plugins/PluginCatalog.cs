using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace KoikatsuSceneGallery.Services.Plugins;

/// <summary>
/// One entry found in the Plugins folder. Either it has a readable manifest
/// and can be loaded, or <see cref="Problem"/> says why not, in words for the
/// plugin list.
/// </summary>
internal sealed record PluginCandidate(
    string DisplayName,
    string Location,
    PluginManifestFile? Manifest,
    string? Problem)
{
    public string? AssemblyPath => Manifest is null ? null : Path.Combine(Location, Manifest.Assembly);
}

/// <summary>
/// Lists what is installed under Plugins\ without loading anything: each
/// subfolder with a plugin.json is a plugin. Folders and loose DLLs without
/// one are reported, so a plugin built for SDK 1.x shows up as "please update"
/// instead of silently disappearing.
/// </summary>
internal static class PluginCatalog
{
    internal const string SdkAssemblyName = "SceneGallery.PluginSdk";

    public static IReadOnlyList<PluginCandidate> Discover(string pluginsDirectory)
    {
        var found = new List<PluginCandidate>();
        if (!Directory.Exists(pluginsDirectory))
            return found;

        foreach (var directory in Directory.EnumerateDirectories(pluginsDirectory).Order(StringComparer.OrdinalIgnoreCase))
        {
            var folderName = Path.GetFileName(directory);
            if (string.Equals(folderName, CoreLoader.FolderName, StringComparison.OrdinalIgnoreCase))
                continue;

            var manifestPath = Path.Combine(directory, PluginManifestFile.FileName);
            if (File.Exists(manifestPath))
            {
                found.Add(ReadManifest(folderName, directory, manifestPath));
                continue;
            }

            // A folder without plugin.json: an SDK 1.x plugin (Plugins\<Name>\<Name>.dll
            // or a single SceneGallery.Plugin.*.dll), or something unrelated.
            var byName = Path.Combine(directory, folderName + ".dll");
            var assembly = File.Exists(byName)
                ? byName
                : Directory.GetFiles(directory, "SceneGallery.Plugin.*.dll") is [var single] ? single : null;
            if (assembly is not null)
                found.Add(DescribeWithoutManifest(folderName, assembly));
        }

        // SDK 1.x also allowed a loose Plugins\<Name>.dll. 2.0 plugins always have a folder.
        foreach (var dll in Directory.EnumerateFiles(pluginsDirectory, "*.dll").Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileNameWithoutExtension(dll);
            if (name.Equals(SdkAssemblyName, StringComparison.OrdinalIgnoreCase)
                || name.Equals(CoreLoader.AssemblyName, StringComparison.OrdinalIgnoreCase))
                continue;
            found.Add(DescribeLooseDll(name, dll));
        }

        return found;
    }

    private static PluginCandidate ReadManifest(string folderName, string directory, string manifestPath)
    {
        try
        {
            var manifest = PluginManifestFile.Parse(File.ReadAllText(manifestPath));
            if (!File.Exists(Path.Combine(directory, manifest.Assembly)))
                return new PluginCandidate(manifest.Name, directory, null,
                    $"plugin.json names {manifest.Assembly}, which is not in the plugin's folder.");
            return new PluginCandidate(manifest.Name, directory, manifest, null);
        }
        catch (PluginManifestException ex)
        {
            return new PluginCandidate(folderName, directory, null, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PluginCandidate(folderName, directory, null, $"plugin.json could not be read: {ex.Message}");
        }
    }

    private static PluginCandidate DescribeWithoutManifest(string displayName, string assemblyPath)
        => new(displayName, assemblyPath, null, ProblemForSdkReference(ReadSdkReference(assemblyPath)));

    private static PluginCandidate DescribeLooseDll(string displayName, string assemblyPath)
        => new(displayName, assemblyPath, null, ProblemForLooseDll(ReadSdkReference(assemblyPath)));

    /// <summary>Why a plugin folder without plugin.json cannot be loaded, in words for the plugin list.</summary>
    internal static string ProblemForSdkReference(Version? sdk) => sdk switch
    {
        { Major: < 2 } => "This plugin was built for SDK 1.x, which this version of the app no longer loads. Install the plugin's update for SDK 2.",
        null => "Not a SceneGallery plugin: no plugin.json and no reference to SceneGallery.PluginSdk.",
        _ => "plugin.json is missing from the plugin's folder.",
    };

    /// <summary>Why a loose .dll directly under Plugins\ cannot be loaded, in words for the plugin list.</summary>
    internal static string ProblemForLooseDll(Version? sdk) => sdk switch
    {
        { Major: < 2 } => "Old single-DLL format (SDK 1.x) is no longer supported. Download the plugin's SDK 2 .zip release and extract its folder into Plugins\\.",
        null => "Not a SceneGallery plugin: loose .dll with no plugin.json and no reference to SceneGallery.PluginSdk.",
        _ => "Old single-DLL format is no longer supported. Download the plugin's .zip release and extract its folder (containing plugin.json and the .dll) into Plugins\\.",
    };

    /// <summary>The SceneGallery.PluginSdk version an assembly was compiled against, read from metadata only.</summary>
    internal static Version? ReadSdkReference(string assemblyPath)
    {
        try
        {
            using var stream = File.OpenRead(assemblyPath);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) return null;
            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.AssemblyReferences)
            {
                var reference = reader.GetAssemblyReference(handle);
                if (reader.StringComparer.Equals(reference.Name, SdkAssemblyName))
                    return reference.Version;
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
            return null;
        }
    }
}
