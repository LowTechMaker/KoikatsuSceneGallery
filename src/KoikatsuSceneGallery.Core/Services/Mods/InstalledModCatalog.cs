using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Text.Json;
using System.Text.Json.Serialization;
using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// One mod file in a mods folder, as last seen. <paramref name="Manifest"/> is null for a file that
/// is not a mod. The whole manifest is kept (not only the GUID) so that planning an install can
/// compare versions from this index instead of opening every archive again.
/// </summary>
public sealed record ModFileEntry(
    string Path,
    long Length,
    long WriteUtcTicks,
    ZipmodManifest? Manifest,
    IReadOnlyList<int>? Slots = null)
{
    [JsonIgnore]
    public string? Guid => Manifest?.Guid;
}

/// <summary>The mods found in one game's mods folder.</summary>
public sealed class InstalledModSnapshot
{
    private readonly HashSet<string> _guids;
    private readonly HashSet<string> _takenOver;
    private readonly Dictionary<string, (string? BestVersion, IReadOnlySet<int>? Slots)> _directDetails;

    public InstalledModSnapshot(ModGame game, string modsDirectory, IReadOnlyList<ModFileEntry> files)
    {
        Game = game;
        ModsDirectory = modsDirectory;
        Files = files;
        _guids = new HashSet<string>(files.Where(file => file.Guid is not null).Select(file => file.Guid!), StringComparer.OrdinalIgnoreCase);

        var details = new Dictionary<string, (string? BestVersion, HashSet<int>? Slots)>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (file.Guid is not { } guid) continue;
            details.TryGetValue(guid, out var current);
            var version = file.Manifest?.Version;
            var bestVersion = current.BestVersion is null || ModVersion.Compare(version, current.BestVersion) > 0
                ? version ?? current.BestVersion
                : current.BestVersion;
            var slots = current.Slots;
            if (file.Slots is { Count: > 0 } fileSlots)
            {
                slots ??= [];
                slots.UnionWith(fileSlots);
            }
            details[guid] = (bestVersion, slots);
        }
        _directDetails = details.ToDictionary(
            kv => kv.Key,
            kv => (kv.Value.BestVersion, (IReadOnlySet<int>?)kv.Value.Slots),
            StringComparer.OrdinalIgnoreCase);

        // An old id counts as installed when the mod it migrates to is here (or it is stripped).
        _takenOver = new HashSet<string>(
            files.SelectMany(file => file.Manifest?.Migrations ?? [])
                .Where(migration => migration.NewGuid is null || _guids.Contains(migration.NewGuid))
                .Select(migration => migration.OldGuid),
            StringComparer.OrdinalIgnoreCase);
    }

    public ModGame Game { get; }
    public string ModsDirectory { get; }
    public IReadOnlyList<ModFileEntry> Files { get; }
    public int ModCount => _guids.Count;

    /// <summary>
    /// Whether any version of the mod is there, or a mod that migrates its id. Versions are not compared.
    /// </summary>
    public bool Contains(string guid) => _guids.Contains(guid) || _takenOver.Contains(guid);

    /// <summary>
    /// Gets the highest installed version and merged CSV slots for a directly installed GUID (not migration-only).
    /// </summary>
    public bool TryGetDirectDetails(string guid, out string? bestVersion, out IReadOnlySet<int>? slots)
    {
        if (_directDetails.TryGetValue(guid, out var entry))
        {
            bestVersion = entry.BestVersion;
            slots = entry.Slots;
            return true;
        }
        bestVersion = null;
        slots = null;
        return false;
    }

    /// <summary>The same files as an <see cref="InstalledModIndex"/>, for planning an install.</summary>
    public InstalledModIndex ToIndex()
        => InstalledModIndex.From(Files.Where(file => file.Manifest is not null).Select(file => new InstalledMod(file.Path, file.Manifest!)));
}

/// <summary>Finds the mods in a mods folder, opening only the archives that changed since the last look.</summary>
public static class InstalledModCatalog
{
    /// <summary>
    /// Every <c>.zip</c> and <c>.zipmod</c> below <paramref name="modsDirectory"/>. A file whose size and
    /// write time match <paramref name="previous"/> keeps what was read from it; the others are opened.
    /// </summary>
    public static IReadOnlyList<ModFileEntry> Scan(
        string modsDirectory,
        IReadOnlyList<ModFileEntry> previous,
        Func<string, ZipmodManifest?> readManifest,
        CancellationToken ct)
        => Scan(modsDirectory, previous, path => (readManifest(path), (IReadOnlyList<int>?)null), ct);

    /// <summary>
    /// Every <c>.zip</c> and <c>.zipmod</c> below <paramref name="modsDirectory"/>. A file whose size and
    /// write time match <paramref name="previous"/> keeps what was read from it; the others are opened.
    /// </summary>
    public static IReadOnlyList<ModFileEntry> Scan(
        string modsDirectory,
        IReadOnlyList<ModFileEntry> previous,
        Func<string, (ZipmodManifest? Manifest, IReadOnlyList<int>? Slots)> readManifest,
        CancellationToken ct)
    {
        if (!Directory.Exists(modsDirectory)) return [];

        var known = new Dictionary<string, ModFileEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in previous) known[entry.Path] = entry;

        var files = new FileSystemEnumerable<(string Path, long Length, long Ticks)>(
            modsDirectory,
            (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.Length, entry.LastWriteTimeUtc.UtcTicks),
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry)
                => !entry.IsDirectory && ZipmodManifestReader.HasModExtension(entry.FileName.ToString()),
        };

        var result = new ConcurrentBag<ModFileEntry>();
        var changed = new List<(string Path, long Length, long Ticks)>();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (known.TryGetValue(file.Path, out var old) && old.Length == file.Length && old.WriteUtcTicks == file.Ticks)
                result.Add(old);
            else
                changed.Add(file);
        }

        Parallel.ForEach(changed, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = AppLimits.IoWorkers }, file =>
        {
            var (manifest, slots) = readManifest(file.Path);
            result.Add(new ModFileEntry(file.Path, file.Length, file.Ticks, manifest, slots));
        });

        return [.. result.OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)];
    }
}

/// <summary>What <see cref="InstalledModCatalog"/> found, kept between runs so the next start opens no archive.</summary>
public sealed record InstalledModsDocument(int SchemaVersion, IReadOnlyList<InstalledModsGame> Games);

public sealed record InstalledModsGame(string Game, string ModsDirectory, IReadOnlyList<ModFileEntry> Files);

public static class InstalledModsFile
{
    /// <summary>3: entries also keep CSV item slots for outdated-mod detection.</summary>
    public const int CurrentSchemaVersion = 3;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The saved files of every game; empty when the file is missing, unreadable or from another schema.</summary>
    public static IReadOnlyList<InstalledModsGame> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var stream = File.OpenRead(path);
            var document = JsonSerializer.Deserialize<InstalledModsDocument>(stream, JsonOptions);
            return document is { SchemaVersion: CurrentSchemaVersion, Games: not null } ? document.Games : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // The index is a cache: reading it again from the archives costs time, not data.
            return [];
        }
    }

    public static async Task SaveAsync(string path, IReadOnlyList<InstalledModsGame> games, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await AtomicJsonFile.WriteAsync(path, new InstalledModsDocument(CurrentSchemaVersion, games), JsonOptions, ct).ConfigureAwait(false);
    }
}

public enum ModAvailabilityState
{
    /// <summary>The mods folders have been read: <see cref="ModAvailability.Missing"/> can be trusted.</summary>
    Ready,
    /// <summary>The first read of the mods folders has not finished: nothing can be said yet.</summary>
    Scanning,
    /// <summary>No game's mods folder is set or found: there is nothing to compare with.</summary>
    NotConfigured,
}

public sealed record OutdatedMod(string Guid, string? InstalledVersion, IReadOnlyList<int> MissingSlots);

/// <param name="Missing">Empty unless <paramref name="State"/> is <see cref="ModAvailabilityState.Ready"/>.</param>
public sealed record ModAvailability(
    ModAvailabilityState State,
    IReadOnlyList<string> Missing,
    int Present,
    IReadOnlyList<OutdatedMod>? Outdated = null)
{
    public IReadOnlyList<OutdatedMod> Outdated { get; } = Outdated ?? [];

    public static ModAvailability Of(ModAvailabilityState state) => new(state, [], 0, []);
}

public static class ModAvailabilityChecker
{
    /// <summary>
    /// Which of <paramref name="required"/> are in none of <paramref name="snapshots"/>. A mod counts
    /// as present when any configured game has it: a card does not say which game's folder its mods
    /// were meant for (an outfit's game is not known at all), and Koikatsu mods also run in Sunshine.
    /// </summary>
    public static ModAvailability Check(IEnumerable<string> required, IReadOnlyList<InstalledModSnapshot> snapshots)
    {
        var missing = new List<string>();
        int present = 0;
        foreach (var guid in required)
        {
            if (snapshots.Any(snapshot => snapshot.Contains(guid))) present++;
            else missing.Add(guid);
        }
        return new ModAvailability(ModAvailabilityState.Ready, missing, present, []);
    }

    /// <summary>
    /// Checks both missing mods and installed mods whose CSV slot lists lack slots referenced by the card.
    /// </summary>
    public static ModAvailability Check(IEnumerable<CardModRequirement> required, IReadOnlyList<InstalledModSnapshot> snapshots)
    {
        var missing = new List<string>();
        var outdated = new List<OutdatedMod>();
        int present = 0;
        foreach (var req in required)
        {
            if (!snapshots.Any(snapshot => snapshot.Contains(req.Guid)))
            {
                missing.Add(req.Guid);
                continue;
            }

            present++;
            if (req.Slots.Count == 0) continue;

            string? bestVersion = null;
            HashSet<int>? combinedSlots = null;
            var hasDirect = false;

            foreach (var snapshot in snapshots)
            {
                if (!snapshot.TryGetDirectDetails(req.Guid, out var version, out var snapSlots)) continue;
                hasDirect = true;
                if (bestVersion is null || ModVersion.Compare(version, bestVersion) > 0)
                    bestVersion = version ?? bestVersion;
                if (snapSlots is { Count: > 0 })
                {
                    combinedSlots ??= [];
                    combinedSlots.UnionWith(snapSlots);
                }
            }

            if (!hasDirect || combinedSlots is not { Count: > 0 }) continue;

            var missingSlots = req.Slots.Where(slot => !combinedSlots.Contains(slot)).ToArray();
            if (missingSlots.Length > 0)
                outdated.Add(new OutdatedMod(req.Guid, bestVersion, missingSlots));
        }
        return new ModAvailability(ModAvailabilityState.Ready, missing, present, outdated);
    }
}
