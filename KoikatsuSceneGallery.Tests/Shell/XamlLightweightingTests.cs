using System.Text.RegularExpressions;
using System.Xml.Linq;
using KoikatsuSceneGallery.Helpers;
using Xunit;

namespace KoikatsuSceneGallery.Tests.Shell;

public sealed class XamlLightweightingTests
{
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace ControlsNs = "using:KoikatsuSceneGallery.Controls";

    [Fact]
    public void SettingsPageTabsAllUseDeferredXLoad()
    {
        var doc = XDocument.Load(RepoFile("Pages", "SettingsPage.xaml"));
        var tabs = doc.Descendants(ControlsNs + "SettingsTab").ToList();

        Assert.Equal(SettingsSearchIndex.TabKeys.Count, tabs.Count);
        for (var i = 0; i < tabs.Count; i++)
        {
            var expectedLoad = $"{{x:Bind TabLoad.{SettingsTabLoadState.PropertyNameFor(i)}, Mode=OneWay}}";
            var content = tabs[i].Elements().FirstOrDefault();
            Assert.NotNull(content);
            Assert.Equal(expectedLoad, content!.Attribute(XamlNs + "Load")?.Value);
        }
    }

    [Fact]
    public void AuthorDetailAndUsageHistoryPagesDoNotEagerlyDeclareLibraryBrowsers()
    {
        foreach (var page in new[] { "AuthorDetailPage.xaml", "UsageHistoryPage.xaml" })
        {
            var doc = XDocument.Load(RepoFile("Pages", page));
            Assert.Empty(doc.Descendants(ControlsNs + "LibraryBrowser"));
            Assert.Contains(doc.Descendants(PresentationNs + "Grid"),
                grid => grid.Attribute(XamlNs + "Name")?.Value == "BrowserHost");
        }
    }

    [Fact]
    public void LibraryBrowserAndAppLimitsUseReducedCacheLength()
    {
        Assert.Equal(2, AppLimits.DefaultCacheLength);

        var doc = XDocument.Load(RepoFile("Controls", "LibraryBrowser.xaml"));
        var itemsWrapGrid = doc.Descendants(PresentationNs + "ItemsWrapGrid").Single();
        Assert.Equal("2", itemsWrapGrid.Attribute("CacheLength")?.Value);
    }

    [Fact]
    public void PostDetailPageLocalImagesGridIsNotInsideScrollViewerAndUsesHeader()
    {
        var doc = XDocument.Load(RepoFile("Pages", "PostDetailPage.xaml"));
        var grid = doc.Descendants(PresentationNs + "GridView")
            .Single(el => el.Attribute(XamlNs + "Name")?.Value == "LocalImagesGrid");

        Assert.DoesNotContain(grid.Ancestors(PresentationNs + "ScrollViewer"), _ => true);
        Assert.NotNull(grid.Element(PresentationNs + "GridView.Header"));
    }

    [Fact]
    public void ShelfPageAndCardRatingPageUseRequiredNavigationCache()
    {
        foreach (var page in new[] { "ShelfPage.xaml.cs", "CardRatingPage.xaml.cs" })
        {
            var source = File.ReadAllText(RepoFile("Pages", page));
            Assert.Matches(new Regex(@"NavigationCacheMode\s*=\s*NavigationCacheMode\.Required\s*;"), source);
        }
    }

    private static string RepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "KoikatsuSceneGallery.sln")))
                return Path.Combine([dir.FullName, .. parts]);
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
