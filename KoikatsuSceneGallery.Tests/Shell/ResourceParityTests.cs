using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace KoikatsuSceneGallery.Tests;

/// <summary>
/// The three resource files are maintained by hand, and a key present in only
/// some of them shows up as blank UI in the languages that lack it, with no
/// build or runtime error to catch it.
/// </summary>
public sealed partial class ResourceParityTests
{
    private static readonly string[] Languages = ["en-US", "zh-Hans", "zh-Hant"];

    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin",
        "obj",
        "artifacts",
        "KoikatsuSceneGallery.Avalonia",
        "KoikatsuSceneGallery.IntegrationTests",
        "templates",
        "PluginSdk",
        "PluginCore",
        "eng",
    };

    [GeneratedRegex(@"x:Uid=""([^""]+)""")]
    private static partial Regex XamlUidRegex();

    [Fact]
    public void EveryLanguageDefinesTheSameKeys()
    {
        var byLanguage = Languages.ToDictionary(
            language => language,
            language => ReadKeys(language));

        var reference = byLanguage[Languages[0]];
        foreach (var language in Languages.Skip(1))
        {
            var keys = byLanguage[language];
            Assert.Empty(reference.Except(keys, StringComparer.Ordinal));
            Assert.Empty(keys.Except(reference, StringComparer.Ordinal));
        }
    }

    [Fact]
    public void NoLanguageDeclaresAKeyTwiceOrLeavesOneEmpty()
    {
        foreach (var language in Languages)
        {
            var entries = ReadEntries(language);

            Assert.Equal(entries.Count, entries.Select(e => e.Key).Distinct(StringComparer.Ordinal).Count());
            Assert.DoesNotContain(entries, entry => string.IsNullOrWhiteSpace(entry.Value));
        }
    }

    [Fact]
    public void EveryXamlUidHasAtLeastOneResourceKey()
    {
        var appRoot = ResolveAppRoot();
        var definedPrefixes = ReadKeys(Languages[0])
            .Select(key =>
            {
                var dotIndex = key.IndexOf('.');
                return dotIndex >= 0 ? key[..dotIndex] : key;
            })
            .ToHashSet(StringComparer.Ordinal);

        var xamlFiles = Directory
            .EnumerateFiles(appRoot, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !IsExcludedPath(appRoot, path))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(xamlFiles);

        var unmatched = new List<string>();
        foreach (var file in xamlFiles)
        {
            var relativePath = Path.GetRelativePath(appRoot, file);
            var content = File.ReadAllText(file);
            foreach (Match match in XamlUidRegex().Matches(content))
            {
                var uid = match.Groups[1].Value;
                if (!definedPrefixes.Contains(uid))
                    unmatched.Add($"{relativePath}: x:Uid=\"{uid}\"");
            }
        }

        Assert.True(
            unmatched.Count == 0,
            $"Found XAML x:Uid attributes without a matching key prefix in Strings/{Languages[0]}/Resources.resw:{Environment.NewLine}{string.Join(Environment.NewLine, unmatched)}");
    }

    private static bool IsExcludedPath(string appRoot, string filePath)
    {
        var relativeDirectory = Path.GetDirectoryName(Path.GetRelativePath(appRoot, filePath));
        if (string.IsNullOrEmpty(relativeDirectory))
            return false;

        var segments = relativeDirectory.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        return segments.Any(ExcludedDirectories.Contains);
    }

    private static string ResolveAppRoot()
    {
        var enUsPath = ResolvePath(Languages[0]);
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(enUsPath)!, "..", ".."));
    }

    private static HashSet<string> ReadKeys(string language)
        => [.. ReadEntries(language).Select(entry => entry.Key)];

    private static List<KeyValuePair<string, string>> ReadEntries(string language)
    {
        var path = ResolvePath(language);
        return
        [
            .. XDocument.Load(path).Root!
                .Elements("data")
                .Where(data => data.Attribute("name") is not null)
                .Select(data => new KeyValuePair<string, string>(
                    data.Attribute("name")!.Value,
                    data.Element("value")?.Value ?? ""))
        ];
    }

    private static string ResolvePath(string language)
    {
        // The test binary sits under bin/<config>/<tfm>; walk up to the folder
        // holding the app project rather than copying resources into output.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "Strings", language, "Resources.resw");
            if (File.Exists(candidate))
                return candidate;

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Could not locate Strings/{language}/Resources.resw.");
    }
}
