namespace KoikatsuSceneGallery.Services;

public enum HealthSeverity
{
    /// <summary>Worth knowing; the game will likely start anyway.</summary>
    Warning,
    /// <summary>The game will not start or will misbehave; asked about before starting.</summary>
    Error,
}

public enum HealthIssue
{
    FolderMissing,
    ExeMissing,
    PathTooLong,
    LowDiskSpace,
    NoBepInEx,
    SetupCorrupted,
    PluginConflict,
    UserDataNotWritable,
    /// <summary>Found by the app (the process list), not by <see cref="HealthCheck"/>.</summary>
    AlreadyRunning,
    /// <summary>Found by the app (its own token), not by <see cref="HealthCheck"/>.</summary>
    LowIntegrity,
}

/// <param name="Detail">What the message names: a size, a file, a plugin; null when it needs none.</param>
public sealed record HealthFinding(HealthIssue Issue, HealthSeverity Severity, string? Detail = null);

/// <summary>
/// Checks an install before it starts (user request: warn before the game falls
/// over halfway): the exe, the path, the disk, BepInEx, setup.xml, clashing
/// plugins and whether UserData can be written.
/// </summary>
public static class HealthCheck
{
    /// <summary>Below this the game's caches and saves can fail.</summary>
    public const long LowDiskBytes = 2L * 1024 * 1024 * 1024;
    /// <summary>Below this a start is not worth trying.</summary>
    public const long CriticalDiskBytes = 200L * 1024 * 1024;

    /// <param name="plugins">The install's plugins, when already listed; conflicts are skipped when null.</param>
    /// <param name="freeBytes">Free space for a folder's drive; the real drive's when null (tests pass their own).</param>
    public static IReadOnlyList<HealthFinding> Run(
        GameInstallation install,
        GameInstallInfo info,
        IReadOnlyList<PluginEntry>? plugins = null,
        Func<string, long?>? freeBytes = null)
    {
        var findings = new List<HealthFinding>();
        if (!info.Exists)
        {
            findings.Add(new HealthFinding(HealthIssue.FolderMissing, HealthSeverity.Error, install.Folder));
            return findings;
        }
        if (info.Option(LaunchTarget.Game) is null)
            findings.Add(new HealthFinding(HealthIssue.ExeMissing, HealthSeverity.Error));
        if (info.PathTooLong)
            findings.Add(new HealthFinding(HealthIssue.PathTooLong, HealthSeverity.Warning, install.Folder.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        if ((freeBytes ?? FreeBytes)(install.Folder) is { } free && free < LowDiskBytes)
            findings.Add(new HealthFinding(HealthIssue.LowDiskSpace, free < CriticalDiskBytes ? HealthSeverity.Error : HealthSeverity.Warning, FormatBytes(free)));

        if (!info.HasBepInEx)
            findings.Add(new HealthFinding(HealthIssue.NoBepInEx, HealthSeverity.Warning));
        if (GameSetupFile.Read(install.Folder).Corrupted)
            findings.Add(new HealthFinding(HealthIssue.SetupCorrupted, HealthSeverity.Warning));

        if (plugins is not null)
        {
            foreach (var conflict in BepInExPluginCatalog.FindConflicts(plugins))
                findings.Add(new HealthFinding(HealthIssue.PluginConflict, HealthSeverity.Warning,
                    string.Join(", ", conflict.Entries.Select(entry => entry.RelativePath))));
        }

        if (!CanWrite(Path.Combine(install.Folder, "UserData")))
            findings.Add(new HealthFinding(HealthIssue.UserDataNotWritable, HealthSeverity.Error));
        return findings;
    }

    public static string FormatBytes(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / (1024d * 1024 * 1024):0.0} GB"
        : $"{bytes / (1024d * 1024):0} MB";

    private static long? FreeBytes(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Tries a small file; a missing UserData counts as writable (the game makes it).</summary>
    private static bool CanWrite(string folder)
    {
        if (!Directory.Exists(folder)) return true;
        var probe = Path.Combine(folder, $".launcher-write-test-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
