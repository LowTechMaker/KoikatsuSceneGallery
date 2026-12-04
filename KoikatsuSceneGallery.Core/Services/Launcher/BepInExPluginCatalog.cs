using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace KoikatsuSceneGallery.Services;

/// <summary>Where a BepInEx assembly lives: a plugin or a preloader patcher.</summary>
public enum PluginKind
{
    Plugin,
    Patcher,
}

/// <summary>
/// One assembly under <c>BepInEx/plugins</c> or <c>BepInEx/patchers</c>, enabled
/// (<c>.dll</c>) or switched off by the launcher's rename (<c>.dl_</c>), with what its
/// <c>[BepInPlugin]</c> says when it has one.
/// </summary>
public sealed record PluginEntry(
    PluginKind Kind,
    string EnabledPath,
    string RelativePath,
    bool Enabled,
    string? Guid,
    string? Name,
    string? Version,
    long Size)
{
    /// <summary>The plugin's own name, else the file's.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Path.GetFileNameWithoutExtension(EnabledPath) : Name!;
    public string FileName => Path.GetFileName(EnabledPath);
    public PluginToggle Toggle => new(Path.GetFileNameWithoutExtension(EnabledPath), EnabledPath, Enabled);

}

/// <summary>Two enabled assemblies that BepInEx would trip over.</summary>
public enum PluginConflictKind
{
    /// <summary>Two enabled plugins declare the same GUID: BepInEx loads only one.</summary>
    SameGuid,
    /// <summary>
    /// The same plugin or patcher file enabled in two places (a stale copy in
    /// another folder). Libraries are left out: plugins ship their own copy of
    /// Newtonsoft.Json and the like, and that is harmless (user report).
    /// </summary>
    SameFile,
}

public sealed record PluginConflict(PluginConflictKind Kind, string Key, IReadOnlyList<PluginEntry> Entries);

/// <summary>
/// Every BepInEx assembly in a game folder, for the plugin manager (user request:
/// switch any plugin, not just IllusionLaunchers' six). Metadata is read from the
/// file without loading it, so a broken or foreign dll only loses its details.
/// </summary>
public static class BepInExPluginCatalog
{
    private const string BepInPluginAttribute = "BepInPlugin";
    private const string BepInProcessAttribute = "BepInProcess";

    public static string PatchersFolder(string gameFolder) => Path.Combine(gameFolder, "BepInEx", "patchers");

    public static IReadOnlyList<PluginEntry> List(string gameFolder, CancellationToken cancellationToken = default)
    {
        var entries = new List<PluginEntry>();
        Collect(PluginKind.Plugin, BepInExToggles.PluginsFolder(gameFolder));
        Collect(PluginKind.Patcher, PatchersFolder(gameFolder));
        return [.. entries.OrderBy(entry => entry.DisplayName, StringComparer.OrdinalIgnoreCase)];

        void Collect(PluginKind kind, string root)
        {
            if (!Directory.Exists(root)) return;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(root, "*.dll", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                seen.Add(file);
                entries.Add(Read(kind, root, file, file, enabled: true));
            }
            foreach (var file in Directory.EnumerateFiles(root, "*" + PluginToggle.DisabledExtension, options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var enabledPath = Path.ChangeExtension(file, ".dll");
                // Both copies present: the enabled one is what BepInEx loads.
                if (seen.Contains(enabledPath)) continue;
                entries.Add(Read(kind, root, file, enabledPath, enabled: false));
            }
        }
    }

    /// <summary>Enabled assemblies that clash, by GUID first, then by file name.</summary>
    public static IReadOnlyList<PluginConflict> FindConflicts(IEnumerable<PluginEntry> entries)
    {
        var enabled = entries.Where(entry => entry.Enabled).ToList();
        var conflicts = new List<PluginConflict>();
        foreach (var group in enabled.Where(entry => !string.IsNullOrEmpty(entry.Guid))
                     .GroupBy(entry => entry.Guid!, StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.Count() > 1))
            conflicts.Add(new PluginConflict(PluginConflictKind.SameGuid, group.Key, [.. group]));

        var inGuidConflict = conflicts.SelectMany(conflict => conflict.Entries).ToHashSet();
        foreach (var group in enabled.Where(entry => entry.Guid is not null || entry.Kind == PluginKind.Patcher)
                     .GroupBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.Count() > 1 && !group.All(inGuidConflict.Contains)))
            conflicts.Add(new PluginConflict(PluginConflictKind.SameFile, group.Key, [.. group]));
        return conflicts;
    }

    private static PluginEntry Read(PluginKind kind, string root, string actualPath, string enabledPath, bool enabled)
    {
        long size = 0;
        string? guid = null, name = null, version = null;
        try
        {
            size = new FileInfo(actualPath).Length;
            (guid, name, version) = ReadBepInPlugin(actualPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
            // Not a .NET assembly, locked, or malformed: listed by its file name only.
        }
        return new PluginEntry(kind, enabledPath, Path.GetRelativePath(root, enabledPath), enabled, guid, name, version, size);
    }

    /// <summary>The first <c>[BepInPlugin(guid, name, version)]</c> in the assembly, read from metadata only.</summary>
    internal static (string? Guid, string? Name, string? Version) ReadBepInPlugin(string path)
    {
        using var stream = File.OpenRead(path);
        return ReadBepInPlugin(stream);
    }

    /// <summary>The first <c>[BepInPlugin(guid, name, version)]</c> in the assembly, read from metadata only.</summary>
    internal static (string? Guid, string? Name, string? Version) ReadBepInPlugin(Stream seekableStream)
    {
        using var pe = new PEReader(seekableStream);
        if (!pe.HasMetadata) return default;
        var reader = pe.GetMetadataReader();
        foreach (var handle in reader.CustomAttributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (!IsNamed(reader, attribute.Constructor, BepInPluginAttribute)) continue;
            var value = attribute.DecodeValue(new StringOnlyTypeProvider());
            if (value.FixedArguments.Length < 3) continue;
            return (value.FixedArguments[0].Value as string, value.FixedArguments[1].Value as string, value.FixedArguments[2].Value as string);
        }
        return default;
    }

    /// <summary>
    /// The distinct process names declared by <c>[BepInProcess("...")]</c> on the assembly's plugin
    /// class, in declaration order, read from metadata only. Empty when none are declared (which
    /// BepInEx reads as "load in any process").
    /// </summary>
    internal static IReadOnlyList<string> ReadBepInProcesses(Stream seekableStream)
    {
        using var pe = new PEReader(seekableStream);
        if (!pe.HasMetadata) return [];
        var reader = pe.GetMetadataReader();
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var handle in reader.CustomAttributes)
        {
            var custom = reader.GetCustomAttribute(handle);
            if (!IsNamed(reader, custom.Constructor, BepInProcessAttribute)) continue;
            string? name;
            try
            {
                var value = custom.DecodeValue(new StringOnlyTypeProvider());
                name = value.FixedArguments.Length > 0 ? value.FixedArguments[0].Value as string : null;
            }
            catch (BadImageFormatException)
            {
                continue;
            }
            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                names.Add(name);
        }
        return names;
    }

    private static bool IsNamed(MetadataReader reader, EntityHandle constructor, string name)
    {
        EntityHandle type;
        if (constructor.Kind == HandleKind.MemberReference)
            type = reader.GetMemberReference((MemberReferenceHandle)constructor).Parent;
        else if (constructor.Kind == HandleKind.MethodDefinition)
            type = reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType();
        else
            return false;

        var typeName = type.Kind switch
        {
            HandleKind.TypeReference => reader.GetString(reader.GetTypeReference((TypeReferenceHandle)type).Name),
            HandleKind.TypeDefinition => reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)type).Name),
            _ => null,
        };
        return typeName == name || typeName == name + "Attribute";
    }

    /// <summary>Enough of a type provider to decode an attribute made of strings.</summary>
    private sealed class StringOnlyTypeProvider : ICustomAttributeTypeProvider<object?>
    {
        public object? GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode;
        public object? GetSystemType() => typeof(Type);
        public object? GetSZArrayType(object? elementType) => null;
        public object? GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => null;
        public object? GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => null;
        public object? GetTypeFromSerializedName(string name) => null;
        public PrimitiveTypeCode GetUnderlyingEnumType(object? type) => PrimitiveTypeCode.Int32;
        public bool IsSystemType(object? type) => type is Type;
    }
}
