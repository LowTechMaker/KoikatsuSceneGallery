using System.Text.RegularExpressions;
using System.Xml.Linq;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed partial class BugfixPropertyTests
{
    public static TheoryData<int> Seeds()
    {
        var data = new TheoryData<int>();
        foreach (var seed in new[] { 101, 202, 303, 404, 505, 606, 707, 808 })
            data.Add(seed);
        return data;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void EnforceSizeLimit_Property_LruOrderConservationAndIsolation(int seed)
    {
        var rng = new Random(seed);
        using var directory = new TestDirectory();
        var baseTime = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

        var fileCount = rng.Next(4, 24);
        var ranks = Enumerable.Range(1, fileCount).OrderBy(_ => rng.Next()).ToArray();
        var generated = new List<(string Path, long Length, DateTime LastUsed)>(fileCount);
        long initialJpgBytes = 0;

        for (var i = 0; i < fileCount; i++)
        {
            var size = rng.Next(12, 180);
            var path = directory.Write($"thumb-{i:D2}.jpg", new byte[size]);
            // Assign strictly distinct effective timestamps so LRU tie-breaking never introduces ambiguity.
            var lastUsed = baseTime - TimeSpan.FromMinutes(ranks[i] * 5);
            var older = lastUsed - TimeSpan.FromMinutes(rng.Next(1, 60));
            if (rng.Next(2) == 0)
            {
                File.SetLastAccessTimeUtc(path, lastUsed);
                File.SetLastWriteTimeUtc(path, older);
            }
            else
            {
                File.SetLastWriteTimeUtc(path, lastUsed);
                File.SetLastAccessTimeUtc(path, older);
            }

            generated.Add((path, size, lastUsed));
            initialJpgBytes += size;
        }

        // Non-target files that must never be evicted regardless of age or size limit.
        var nestedJpg = directory.Write("nested/keep.jpg", new byte[256]);
        var sidecarTmp = directory.Write("pending.tmp", new byte[256]);
        var markerJson = directory.Write("meta.json", new byte[128]);
        foreach (var keep in new[] { nestedJpg, sidecarTmp, markerJson })
        {
            File.SetLastAccessTimeUtc(keep, baseTime - TimeSpan.FromDays(30));
            File.SetLastWriteTimeUtc(keep, baseTime - TimeSpan.FromDays(30));
        }

        long maxBytes = (seed % 4) switch
        {
            0 => 0,
            1 => initialJpgBytes + 50,
            _ => rng.Next(1, (int)initialJpgBytes),
        };

        var result = ThumbnailCacheMaintenance.EnforceSizeLimit(directory.Path, maxBytes);
        var after = ThumbnailCacheMaintenance.Measure(directory.Path);

        Assert.True(after.Bytes <= maxBytes, $"Seed {seed}: expected <= {maxBytes} B, got {after.Bytes} B.");
        Assert.Equal(initialJpgBytes, after.Bytes + result.DeletedBytes);
        Assert.Equal(fileCount, after.FileCount + result.DeletedCount);

        Assert.True(File.Exists(nestedJpg));
        Assert.True(File.Exists(sidecarTmp));
        Assert.True(File.Exists(markerJson));

        var survivors = generated.Where(f => File.Exists(f.Path)).ToList();
        var evicted = generated.Where(f => !File.Exists(f.Path)).ToList();
        if (survivors.Count > 0 && evicted.Count > 0)
        {
            var oldestSurvivor = survivors.Min(f => f.LastUsed);
            var newestEvicted = evicted.Max(f => f.LastUsed);
            Assert.True(
                oldestSurvivor > newestEvicted,
                $"Seed {seed}: evicted newer entry ({newestEvicted:O}) while keeping older ({oldestSurvivor:O}).");
        }

        // Idempotency invariant.
        var repeat = ThumbnailCacheMaintenance.EnforceSizeLimit(directory.Path, maxBytes);
        Assert.Equal(default, repeat);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void SweepOrphanTempFiles_Property_RespectsAgeCutoffAndScope(int seed)
    {
        var rng = new Random(seed);
        using var directory = new TestDirectory();
        var minAge = TimeSpan.FromMinutes(30);
        var now = DateTime.UtcNow;

        var expectedDeleted = new List<string>();
        var expectedKept = new List<string>();

        var count = rng.Next(4, 20);
        for (var i = 0; i < count; i++)
        {
            var isOld = rng.Next(2) == 0;
            var path = directory.Write($"work-{i:D2}.tmp", new byte[rng.Next(1, 64)]);
            var stamp = isOld
                ? now - minAge - TimeSpan.FromMinutes(rng.Next(5, 300))
                : now - TimeSpan.FromMinutes(rng.Next(0, 20));
            File.SetLastWriteTimeUtc(path, stamp);
            (isOld ? expectedDeleted : expectedKept).Add(path);
        }

        var oldJpg = directory.Write("thumb.jpg", new byte[32]);
        var nestedOldTmp = directory.Write("nested/orphan.tmp", new byte[32]);
        File.SetLastWriteTimeUtc(oldJpg, now - TimeSpan.FromDays(5));
        File.SetLastWriteTimeUtc(nestedOldTmp, now - TimeSpan.FromDays(5));

        var first = ThumbnailCacheMaintenance.SweepOrphanTempFiles(directory.Path, minAge);
        Assert.Equal(new ThumbnailCacheClearResult(expectedDeleted.Count, 0), first);
        Assert.All(expectedDeleted, path => Assert.False(File.Exists(path)));
        Assert.All(expectedKept, path => Assert.True(File.Exists(path)));
        Assert.True(File.Exists(oldJpg));
        Assert.True(File.Exists(nestedOldTmp));

        var second = ThumbnailCacheMaintenance.SweepOrphanTempFiles(directory.Path, minAge);
        Assert.Equal(default, second);
    }

    [Fact]
    public void AppXaml_Property_NoLegacyPivotsOrFragileSelectorBarDefaultStyleOrIconDecorations()
    {
        var repoRoot = FindRepoRoot();
        var xamlFiles = EnumerateAppFiles(repoRoot, "*.xaml");
        Assert.NotEmpty(xamlFiles);

        foreach (var file in xamlFiles)
        {
            var rel = Path.GetRelativePath(repoRoot, file);
            var doc = XDocument.Load(file);
            var elements = doc.Descendants().ToList();

            Assert.DoesNotContain(elements, e => e.Name.LocalName is "Pivot" or "PivotItem");

            // Regression guard: DefaultSelectorBarItemStyle cannot be resolved statically from App.xaml.
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("DefaultSelectorBarItemStyle", text, StringComparison.Ordinal);

            foreach (var item in elements.Where(e => e.Name.LocalName == "SelectorBarItem"))
            {
                Assert.Null(item.Attributes().FirstOrDefault(a => a.Name.LocalName == "Icon"));
                Assert.DoesNotContain(item.Elements(), child => child.Name.LocalName == "SelectorBarItem.Icon");

                var fontSize = item.Attributes().FirstOrDefault(a => a.Name.LocalName == "FontSize")?.Value;
                var fontWeight = item.Attributes().FirstOrDefault(a => a.Name.LocalName == "FontWeight")?.Value;
                Assert.True(fontSize is "{StaticResource SelectorBarItemFontSize}", $"{rel}: SelectorBarItem missing SelectorBarItemFontSize");
                Assert.True(fontWeight is "SemiLight", $"{rel}: SelectorBarItem missing FontWeight=\"SemiLight\"");
            }
        }
    }

    [Fact]
    public void TitleBarRatingFilter_Property_EqualColumnsAndAlignedOuterBorder()
    {
        var repoRoot = FindRepoRoot();
        var mainWindowXaml = Path.Combine(repoRoot, "MainWindow.xaml");
        var doc = XDocument.Load(mainWindowXaml);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var ratingGroup = doc.Descendants()
            .Single(e => e.Attribute(x + "Name")?.Value == "RatingFilterGroup");
        Assert.Equal("Grid", ratingGroup.Name.LocalName);

        var columns = ratingGroup.Elements()
            .Single(e => e.Name.LocalName == "Grid.ColumnDefinitions")
            .Elements()
            .Select(c => c.Attribute("Width")?.Value ?? "")
            .ToArray();
        Assert.Equal(["*", "*", "*"], columns);

        var toggles = ratingGroup.Elements()
            .Where(e => e.Name.LocalName == "ToggleButton")
            .ToArray();
        Assert.Equal(3, toggles.Length);
        Assert.Equal(["0", "1", "2"], toggles.Select(t => t.Attribute("Grid.Column")?.Value ?? ""));
        Assert.All(toggles, t => Assert.Equal("{StaticResource RatingSegmentStyle}", t.Attribute("Style")?.Value ?? ""));
        Assert.Equal(
            ["TitleBarRatingFilter_G", "TitleBarRatingFilter_R18", "TitleBarRatingFilter_R18G"],
            toggles.Select(t => t.Attribute("AutomationProperties.AutomationId")?.Value ?? ""));

        var frame = doc.Descendants()
            .Single(e => e.Attribute(x + "Name")?.Value == "RatingFilterFrame");
        Assert.Equal("Border", frame.Name.LocalName);
        Assert.Equal("{ThemeResource ControlAltFillColorSecondaryBrush}", frame.Attribute("Background")?.Value);
        Assert.Equal("{ThemeResource ControlStrokeColorDefaultBrush}", frame.Attribute("BorderBrush")?.Value);
        Assert.Equal("1", frame.Attribute("BorderThickness")?.Value);
        Assert.Equal("{StaticResource ControlCornerRadius}", frame.Attribute("CornerRadius")?.Value);

        // The title bar toggles use the dedicated semantic dots, not the solid
        // card-thumbnail badges.
        var groupMarkup = ratingGroup.ToString();
        Assert.Contains("RatingFilterDotGeneralBrush", groupMarkup, StringComparison.Ordinal);
        Assert.Contains("RatingFilterDotR18Brush", groupMarkup, StringComparison.Ordinal);
        Assert.Contains("RatingFilterDotR18GBrush", groupMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("RatingAllAgesBadgeBrush", groupMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("RatingR18BadgeBrush", groupMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("RatingR18GBadgeBrush", groupMarkup, StringComparison.Ordinal);

        // Every theme answers to the dot colours.
        var tokens = XDocument.Load(Path.Combine(repoRoot, "Styles", "Tokens.xaml"));
        foreach (var theme in new[] { "Default", "Light", "HighContrast" })
        {
            var dictionary = tokens.Descendants()
                .Single(e => e.Name.LocalName == "ResourceDictionary" && e.Attribute(x + "Key")?.Value == theme);
            var keys = dictionary.Elements()
                .Where(e => e.Name.LocalName == "SolidColorBrush")
                .Select(e => e.Attribute(x + "Key")?.Value ?? "")
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("RatingFilterDotGeneralBrush", keys);
            Assert.Contains("RatingFilterDotR18Brush", keys);
            Assert.Contains("RatingFilterDotR18GBrush", keys);
        }
    }

    [Fact]
    public void AppCode_Property_OnlyUiTextConstructsResourceLoader()
    {
        var repoRoot = FindRepoRoot();
        var csFiles = EnumerateAppFiles(repoRoot, "*.cs");
        Assert.NotEmpty(csFiles);

        var allowed = Path.Combine(repoRoot, "Helpers", "Shell", "UiText.cs");
        foreach (var file in csFiles)
        {
            if (string.Equals(file, allowed, StringComparison.OrdinalIgnoreCase))
                continue;

            var content = File.ReadAllText(file);
            var rel = Path.GetRelativePath(repoRoot, file);
            Assert.False(ResourceLoaderUsageRegex().IsMatch(content), $"{rel} must use UiText instead of ResourceLoader.");
        }
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "src", "KoikatsuSceneGallery", "KoikatsuSceneGallery.csproj")))
                return Path.Combine(directory.FullName, "src", "KoikatsuSceneGallery");
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate KoikatsuSceneGallery.csproj.");
    }

    private static IReadOnlyList<string> EnumerateAppFiles(string repoRoot, string pattern)
    {
        string[] excludedRoots =
        [
            "bin", "obj", "artifacts", "eng", "templates",
            "PluginSdk", "PluginCore", "PluginCore.Tests",
            "KoikatsuSceneGallery.Core", "KoikatsuSceneGallery.Tests",
            "KoikatsuSceneGallery.IntegrationTests",
        ];

        return
        [
            .. Directory.EnumerateFiles(repoRoot, pattern, SearchOption.AllDirectories)
                .Where(path =>
                {
                    var rel = Path.GetRelativePath(repoRoot, path);
                    var segments = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    return !segments.Take(segments.Length - 1)
                        .Any(s => excludedRoots.Contains(s, StringComparer.OrdinalIgnoreCase));
                })
        ];
    }

    [GeneratedRegex(@"\bnew\s+ResourceLoader\s*\(|\bResourceLoader\s+\w+", RegexOptions.CultureInvariant)]
    private static partial Regex ResourceLoaderUsageRegex();
}
