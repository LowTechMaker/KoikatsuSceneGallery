using System.Text.RegularExpressions;

namespace KoikatsuSceneGallery.Services;

/// <summary>A plugin the launcher can switch off by renaming its <c>.dll</c> to <c>.dl_</c>.</summary>
public sealed record PluginToggle(string Name, string EnabledPath, bool Enabled)
{
    public string DisabledPath => Path.ChangeExtension(EnabledPath, DisabledExtension);
    public const string DisabledExtension = ".dl_";
}

/// <summary>
/// The BepInEx switches IllusionLaunchers offers: the console window
/// (<c>BepInEx.cfg</c>, <c>[Logging.Console] Enabled</c>) and a few plugins that are
/// switched by renaming the file rather than through their own config.
/// </summary>
public static partial class BepInExToggles
{
    private const string ConsoleSection = "Logging.Console";
    private const string ConsoleKey = "Enabled";

    /// <summary>The plugin file names IllusionLaunchers offers, as file patterns; only those present are listed.</summary>
    public static IReadOnlyList<string> KnownPluginPatterns { get; } =
        ["*RimRemover", "*AutoSave", "*_BetterAA", "*PovX", "*Stiletto", "WebRequestBlocker"];

    public static string ConfigPath(string gameFolder) => Path.Combine(gameFolder, "BepInEx", "config", "BepInEx.cfg");
    public static string PluginsFolder(string gameFolder) => Path.Combine(gameFolder, "BepInEx", "plugins");

    /// <summary>Null when the config or the setting is not there (BepInEx not run yet).</summary>
    public static bool? ReadConsoleEnabled(string gameFolder)
    {
        var path = ConfigPath(gameFolder);
        if (!File.Exists(path)) return null;
        var value = FindValue(File.ReadAllLines(path), ConsoleSection, ConsoleKey);
        return bool.TryParse(value?.Value, out var enabled) ? enabled : null;
    }

    /// <summary>Changes that one line and nothing else in the file.</summary>
    /// <returns>False when the config or the setting is missing; nothing is written then.</returns>
    public static bool WriteConsoleEnabled(string gameFolder, bool enabled)
    {
        var path = ConfigPath(gameFolder);
        if (!File.Exists(path)) return false;
        var text = File.ReadAllText(path);
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Split(newline);
        var found = FindValue(lines, ConsoleSection, ConsoleKey);
        if (found is null) return false;
        var (index, _) = found.Value;
        var match = KeyValueLine().Match(lines[index]);
        lines[index] = $"{match.Groups["key"].Value}{match.Groups["sep"].Value}{(enabled ? "true" : "false")}";
        AtomicTextFile.WriteAllText(path, string.Join(newline, lines));
        return true;
    }

    public static IReadOnlyList<PluginToggle> ListPlugins(string gameFolder)
    {
        var folder = PluginsFolder(gameFolder);
        if (!Directory.Exists(folder)) return [];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var found = new Dictionary<string, PluginToggle>(StringComparer.OrdinalIgnoreCase);
        foreach (var pattern in KnownPluginPatterns)
        {
            foreach (var file in Directory.EnumerateFiles(folder, pattern + ".dll", options))
                found[file] = new PluginToggle(Path.GetFileNameWithoutExtension(file), file, Enabled: true);
            foreach (var file in Directory.EnumerateFiles(folder, pattern + PluginToggle.DisabledExtension, options))
            {
                var enabledPath = Path.ChangeExtension(file, ".dll");
                found.TryAdd(enabledPath, new PluginToggle(Path.GetFileNameWithoutExtension(file), enabledPath, Enabled: false));
            }
        }
        return [.. found.Values.OrderBy(toggle => toggle.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Renames the file; returns the toggle as it now is.</summary>
    public static PluginToggle SetPlugin(PluginToggle toggle, bool enabled)
    {
        if (toggle.Enabled == enabled) return toggle;
        var (from, to) = enabled ? (toggle.DisabledPath, toggle.EnabledPath) : (toggle.EnabledPath, toggle.DisabledPath);
        // Both present means someone copied one back by hand: refuse rather than
        // overwrite, the user decides which copy to keep.
        if (File.Exists(to)) throw new IOException($"'{Path.GetFileName(to)}' already exists.");
        File.Move(from, to);
        return toggle with { Enabled = enabled };
    }

    private static (int Index, string Value)? FindValue(IReadOnlyList<string> lines, string section, string key)
    {
        var inSection = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inSection = string.Equals(line[1..^1].Trim(), section, StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inSection) continue;
            var match = KeyValueLine().Match(lines[i]);
            if (match.Success && string.Equals(match.Groups["name"].Value, key, StringComparison.OrdinalIgnoreCase))
                return (i, match.Groups["value"].Value.Trim());
        }
        return null;
    }

    [GeneratedRegex(@"^(?<key>\s*(?<name>[^#=\s][^=]*?)\s*)(?<sep>=\s*)(?<value>.*)$")]
    private static partial Regex KeyValueLine();
}
