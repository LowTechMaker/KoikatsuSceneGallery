using System.Text.RegularExpressions;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Mods;
using Xunit;

namespace KoikatsuSceneGallery.Tests.Infrastructure;

public sealed partial class ViewModelSyncIoBoundaryTests
{
    [Fact]
    public void ViewModels_MustNotCallSynchronousDiskIo()
    {
        var repoRoot = RepoRoot();
        var viewModelsDir = Path.Combine(repoRoot, "src", "KoikatsuSceneGallery", "ViewModels");
        Assert.True(Directory.Exists(viewModelsDir), $"Expected directory '{viewModelsDir}' to exist.");

        var files = Directory.GetFiles(viewModelsDir, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildArtifact(path, viewModelsDir))
            .ToArray();
        Assert.NotEmpty(files);

        var violations = new List<string>();
        foreach (var file in files)
        {
            var content = File.ReadAllText(file);
            var stripped = StripComments(content);
            var lines = stripped.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (SyncDiskIoPattern().IsMatch(lines[i]))
                    violations.Add($"{Path.GetRelativePath(repoRoot, file)}:{i + 1}");
            }
        }

        Assert.True(violations.Count == 0,
            "ViewModels must not perform direct File/Directory disk I/O (use async Core/Service helpers instead):" +
            Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void GameFolderValidation_ReturnsExpectedStatuses()
    {
        Assert.Equal(GameFolderStatus.None, GameFolderValidation.Check(null));
        Assert.Equal(GameFolderStatus.None, GameFolderValidation.Check("  "));

        var missing = Path.Combine(Path.GetTempPath(), "sg-missing-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(GameFolderStatus.Missing, GameFolderValidation.Check(missing));

        var tempDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sg-gf-" + Guid.NewGuid().ToString("N")));
        try
        {
            Assert.Equal(GameFolderStatus.NotAGameFolder, GameFolderValidation.Check(tempDir.FullName));
            Directory.CreateDirectory(Path.Combine(tempDir.FullName, "BepInEx"));
            Assert.Equal(GameFolderStatus.None, GameFolderValidation.Check(tempDir.FullName));
        }
        finally
        {
            PathExistence.TryDeleteDirectory(tempDir.FullName);
        }
    }

    [Fact]
    public async Task PathExistence_MissingFilesAsync_IdentifiesMissingPaths()
    {
        var tempDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sg-pe-" + Guid.NewGuid().ToString("N")));
        try
        {
            var present = Path.Combine(tempDir.FullName, "present.txt");
            var missing = Path.Combine(tempDir.FullName, "missing.txt");
            await File.WriteAllTextAsync(present, "ok");

            var missingSet = await PathExistence.MissingFilesAsync([present, missing]);
            Assert.DoesNotContain(present, missingSet);
            Assert.Contains(missing, missingSet);
        }
        finally
        {
            PathExistence.TryDeleteDirectory(tempDir.FullName);
        }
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
            if (File.Exists(Path.Combine(dir.FullName, "KoikatsuSceneGallery.sln")))
                return dir.FullName;
        }
        throw new InvalidOperationException("Repository root not found.");
    }

    [GeneratedRegex(@"\b(?:System\.IO\.)?(?:File|Directory)\.(?:Exists|Delete|ReadAll\w*|WriteAll\w*|Move|Copy|CreateDirectory|GetFiles|GetDirectories|Enumerate\w*)\b")]
    private static partial Regex SyncDiskIoPattern();

    [GeneratedRegex(@"/\*[\s\S]*?\*/")]
    private static partial Regex BlockCommentPattern();

    [GeneratedRegex(@"//[^\r\n]*")]
    private static partial Regex LineCommentPattern();
}
