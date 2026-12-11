using System.Text.RegularExpressions;
using Xunit;

namespace KoikatsuSceneGallery.Tests.Infrastructure;

public sealed partial class ServiceLocatorBoundaryTests
{
    [Fact]
    public void CoreModelsServicesAndViewModels_MustNotReferenceAppServices()
    {
        var repoRoot = RepoRoot();
        string[] restrictedDirs = [Path.Combine("src", "KoikatsuSceneGallery", "ViewModels"), Path.Combine("src", "KoikatsuSceneGallery", "Models"), Path.Combine("src", "KoikatsuSceneGallery", "Services"), Path.Combine("src", "KoikatsuSceneGallery.Core")];
        var violations = new List<string>();

        foreach (var dirName in restrictedDirs)
        {
            var dirPath = Path.Combine(repoRoot, dirName);
            Assert.True(Directory.Exists(dirPath), $"Expected directory '{dirName}' to exist under '{repoRoot}'.");

            var files = Directory.GetFiles(dirPath, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildArtifact(path, dirPath))
                .ToArray();
            Assert.NotEmpty(files);

            foreach (var file in files)
            {
                var content = File.ReadAllText(file);
                var stripped = StripComments(content);
                var lines = stripped.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (AppServicesPattern().IsMatch(lines[i]))
                        violations.Add($"{Path.GetRelativePath(repoRoot, file)}:{i + 1}");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "Restricted layers must not reference App.Services (use constructor/method injection instead):" +
            Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    private static string StripComments(string source)
    {
        var noBlocks = BlockCommentPattern().Replace(source, match =>
            new string('\n', match.Value.Count(c => c == '\n')));
        return LineCommentPattern().Replace(noBlocks, string.Empty);
    }

    private static bool IsBuildArtifact(string filePath, string rootDir)
    {
        var relative = Path.GetRelativePath(rootDir, filePath);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(p => p.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || p.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "KoikatsuSceneGallery.sln"))) return dir.FullName;
        }
        throw new InvalidOperationException("Repository root not found.");
    }

    [GeneratedRegex(@"\bApp\.Services\b")]
    private static partial Regex AppServicesPattern();

    [GeneratedRegex(@"/\*[\s\S]*?\*/")]
    private static partial Regex BlockCommentPattern();

    [GeneratedRegex(@"//[^\r\n]*")]
    private static partial Regex LineCommentPattern();
}
