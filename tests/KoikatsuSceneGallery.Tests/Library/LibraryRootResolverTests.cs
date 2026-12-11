using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class LibraryRootResolverTests
{
    [Fact]
    public void FindDeepest_ReturnsDeepestContainingRoot()
    {
        string[] roots = [@"C:\Library", @"C:\Library\Sub"];

        Assert.Equal(@"C:\Library\Sub", LibraryRootResolver.FindDeepest(roots, @"C:\Library\Sub\card.png"));
    }

    [Fact]
    public void FindDeepest_IsCaseInsensitiveAndAcceptsForwardSlashes()
    {
        string[] roots = [@"C:\Library\Sub"];

        Assert.Equal(@"C:\Library\Sub", LibraryRootResolver.FindDeepest(roots, "c:/library/sub/card.png"));
    }

    [Fact]
    public void FindDeepest_ReturnsNullForPathOutsideRoots()
    {
        string[] roots = [@"C:\Library"];

        Assert.Null(LibraryRootResolver.FindDeepest(roots, @"D:\Other\card.png"));
    }

    [Fact]
    public void FindDeepest_DoesNotMatchSiblingWithCommonPrefix()
    {
        string[] roots = [@"C:\Lib"];

        Assert.Null(LibraryRootResolver.FindDeepest(roots, @"C:\Library\card.png"));
    }
}
