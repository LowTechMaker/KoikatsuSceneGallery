using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class PathNamingTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sg-pathnaming-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Unique_ReturnsOriginalPathWhenFree()
    {
        var path = Path.Combine(_directory, "scene.png");

        Assert.Equal(path, PathNaming.Unique(path));
    }

    [Fact]
    public void Unique_NumbersFromTwoAndSkipsTakenSlots()
    {
        var path = Path.Combine(_directory, "scene.png");
        File.WriteAllText(path, "original");
        File.WriteAllText(Path.Combine(_directory, "scene (2).png"), "second");

        Assert.Equal(Path.Combine(_directory, "scene (3).png"), PathNaming.Unique(path));
    }

    [Fact]
    public void Unique_KeepsExtensionWhenNumbering()
    {
        var path = Path.Combine(_directory, "archive.zipmod");
        File.WriteAllText(path, "mod");

        Assert.Equal(Path.Combine(_directory, "archive (2).zipmod"), PathNaming.Unique(path));
    }
}
