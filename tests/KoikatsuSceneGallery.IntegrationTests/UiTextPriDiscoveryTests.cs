using System;
using System.IO;
using KoikatsuSceneGallery.Helpers;
using Xunit;

namespace KoikatsuSceneGallery.IntegrationTests;

/// <summary>
/// The published layout of an unpackaged app carries the PRI under the module name
/// (KoikatsuSceneGallery.pri), while MRT Core only resolves "resources.pri" on its own.
/// These tests pin the discovery order that closes that gap on the shipping layout.
/// </summary>
public sealed class UiTextPriDiscoveryTests
{
    [Fact]
    public void FindPriFile_PrefersResourcesPri()
    {
        using var directory = new TempDirectory();
        File.WriteAllText(Path.Combine(directory.DirectoryPath, "resources.pri"), string.Empty);
        File.WriteAllText(Path.Combine(directory.DirectoryPath, "KoikatsuSceneGallery.pri"), string.Empty);

        var found = UiText.FindPriFile(directory.DirectoryPath, "KoikatsuSceneGallery");

        Assert.Equal(Path.Combine(directory.DirectoryPath, "resources.pri"), found);
    }

    [Fact]
    public void FindPriFile_FallsBackToModulePriForPublishedLayout()
    {
        using var directory = new TempDirectory();
        File.WriteAllText(Path.Combine(directory.DirectoryPath, "KoikatsuSceneGallery.pri"), string.Empty);

        var found = UiText.FindPriFile(directory.DirectoryPath, "KoikatsuSceneGallery");

        Assert.Equal(Path.Combine(directory.DirectoryPath, "KoikatsuSceneGallery.pri"), found);
    }

    [Fact]
    public void FindPriFile_ReturnsNullWhenNoPriWasShipped()
    {
        using var directory = new TempDirectory();

        Assert.Null(UiText.FindPriFile(directory.DirectoryPath, "KoikatsuSceneGallery"));
        Assert.Null(UiText.FindPriFile(directory.DirectoryPath, moduleName: null));
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            DirectoryPath = Path.Combine(Path.GetTempPath(), "uittext-pri-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
        }

        public string DirectoryPath { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
