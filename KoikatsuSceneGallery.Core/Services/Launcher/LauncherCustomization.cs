using System.Text;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// What a repack puts in <c>BepInEx/LauncherEN</c> for IllusionLaunchers, read the same
/// way (IllusionLaunchers src/Shared/EnvironmentHelper.cs): <c>warning.txt</c> is the
/// launcher's notice (not shown here: user decision), <c>kkman.txt</c> says where KKManager lives.
/// <c>Chara.png</c> and <c>LauncherBG.png</c> are the default character and background;
/// the user can choose other pictures for both (stored per install, the files are not replaced).
/// </summary>
public static class LauncherCustomization
{
    public static string Folder(string gameFolder) => Path.Combine(gameFolder, "BepInEx", "LauncherEN");

    /// <summary>The install's character art (<c>BepInEx/LauncherEN/Chara.png</c>), or null when missing.</summary>
    public static string? FindCharaImage(string gameFolder)
    {
        if (string.IsNullOrWhiteSpace(gameFolder)) return null;
        var path = Path.Combine(Folder(gameFolder), "Chara.png");
        return File.Exists(path) ? path : null;
    }

    /// <summary>The install's default backdrop (<c>BepInEx/LauncherEN/LauncherBG.png</c>), or null when missing.</summary>
    public static string? FindDefaultBackgroundImage(string gameFolder)
    {
        if (string.IsNullOrWhiteSpace(gameFolder)) return null;
        var path = Path.Combine(Folder(gameFolder), "LauncherBG.png");
        return File.Exists(path) ? path : null;
    }

    /// <summary>Custom background image when present on disk, falling back to <c>LauncherBG.png</c>.</summary>
    public static string? ResolveCustomBackgroundImage(GameInstallation install)
    {
        if (!string.IsNullOrEmpty(install.BackgroundImage) && File.Exists(install.BackgroundImage))
            return install.BackgroundImage;
        return FindDefaultBackgroundImage(install.Folder);
    }

    /// <summary>
    /// The character to show: none when hidden, else the user's picture when it is
    /// still on disk, else the game's <c>Chara.png</c>.
    /// </summary>
    public static string? ResolveCharaImage(GameInstallation install)
    {
        if (install.HideChara) return null;
        if (!string.IsNullOrEmpty(install.CharaImage) && File.Exists(install.CharaImage))
            return install.CharaImage;
        return FindCharaImage(install.Folder);
    }

    /// <summary>
    /// Whether the launcher shows the scene wall for <paramref name="install"/>: the
    /// wall background mode, or what older files held for it (the switch, the single
    /// random scene card mode), in case an install was not upgraded on load.
    /// </summary>
    public static bool UsesSceneWall(GameInstallation install)
        => install.BackgroundMode is LauncherBackgroundMode.SceneWall or LauncherBackgroundMode.RandomScene || install.SceneWall;

    /// <summary>The game's own screenshot folder, <c>UserData/cap</c>.</summary>
    public static string DefaultScreenshotFolder(string gameFolder)
        => string.IsNullOrWhiteSpace(gameFolder) ? string.Empty : Path.Combine(gameFolder, "UserData", "cap");

    /// <summary>
    /// Where <paramref name="install"/>'s random screenshots come from: the folder the
    /// user chose while it still exists, else the game's <c>UserData/cap</c>.
    /// </summary>
    public static string ResolveScreenshotFolder(GameInstallation install)
    {
        if (!string.IsNullOrWhiteSpace(install.ScreenshotFolder) && Directory.Exists(install.ScreenshotFolder))
            return install.ScreenshotFolder;
        return DefaultScreenshotFolder(install.Folder);
    }

    private static readonly string[] PictureExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".webp"];

    /// <summary>At most this many screenshots are listed, so a huge <c>cap</c> folder stays quick.</summary>
    public const int ScreenshotLimit = 5000;

    /// <summary>
    /// The pictures in a screenshot folder (<see cref="ResolveScreenshotFolder"/>,
    /// subfolders included), for a random background; empty when there are none.
    /// </summary>
    public static IReadOnlyList<string> ListScreenshots(string screenshotFolder, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(screenshotFolder)) return [];
        var cap = screenshotFolder;
        if (!Directory.Exists(cap)) return [];
        var found = new List<string>();
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var file in Directory.EnumerateFiles(cap, "*", options))
            {
                ct.ThrowIfCancellationRequested();
                if (!PictureExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;
                found.Add(file);
                if (found.Count >= ScreenshotLimit) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        // Enumeration order is up to the file system; sorted, a seeded pick is repeatable.
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    /// <summary>
    /// <c>KKManager.exe</c> in the folder <c>kkman.txt</c> names (relative to the game
    /// folder, or absolute); null when the file is missing or points nowhere.
    /// </summary>
    public static string? KKManagerFromConfig(string gameFolder)
    {
        var path = Path.Combine(Folder(gameFolder), "kkman.txt");
        try
        {
            if (!File.Exists(path)) return null;
            var line = File.ReadAllLines(path, Encoding.UTF8).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
            if (line is null) return null;
            line = line.Trim('\\', '/');
            var folder = Path.IsPathRooted(line) ? line : Path.GetFullPath(Path.Combine(gameFolder, line));
            // kkman.txt usually names the folder, but a path to the exe works too.
            var exe = folder.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? folder : Path.Combine(folder, GameInstallProbe.KKManagerExe);
            return File.Exists(exe) ? exe : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
