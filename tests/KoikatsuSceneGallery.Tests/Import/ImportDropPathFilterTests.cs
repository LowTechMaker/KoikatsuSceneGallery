using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class ImportDropPathFilterTests
{
    [Theory]
    [InlineData("card.png", true)]
    [InlineData("CARD.PNG", true)]
    [InlineData(@"C:\downloads\card.png", true)]
    [InlineData("mod.zipmod", true)]
    [InlineData("pack.zip", true)]
    [InlineData("preview.jpg", false)]
    [InlineData("notes.txt", false)]
    [InlineData("", false)]
    public void AcceptsCardsAndModsOnly(string path, bool expected)
        => Assert.Equal(expected, ImportDropPathFilter.IsSupported(path));
}
