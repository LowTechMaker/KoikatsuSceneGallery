using System.Text;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// What a repack puts in <c>BepInEx/LauncherEN</c> for IllusionLaunchers, read the same
/// way (IllusionLaunchers src/Shared/EnvironmentHelper.cs): <c>warning.txt</c> is the
/// launcher's notice (not shown here: user decision), <c>kkman.txt</c> says where KKManager lives.
/// <c>Chara.png</c> and <c>LauncherBG.png</c> are read by the launcher page itself.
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
