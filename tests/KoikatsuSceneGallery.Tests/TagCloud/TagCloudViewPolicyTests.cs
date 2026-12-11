using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class TagCloudViewPolicyTests
{
    /// <summary>Loaded, on screen, idle, showing a two-platform cloud.</summary>
    private static readonly TagCloudViewState Idle = new(
        Loaded: true,
        Active: true,
        Transitioning: false,
        ShowingResults: false,
        CloudStale: false,
        RebuildPending: false,
        CloudCount: 2,
        Searching: false);

    // ---- stale bar ----

    [Fact]
    public void TheStaleBarOpensOverAShownCloud()
        => Assert.True(TagCloudViewPolicy.StaleBarOpen(Idle with { CloudStale = true }));

    [Fact]
    public void TheStaleBarStaysClosedWhenNothingIsNewer()
        => Assert.False(TagCloudViewPolicy.StaleBarOpen(Idle));

    [Fact]
    public void TheStaleBarStaysClosedOffScreen()
        => Assert.False(TagCloudViewPolicy.StaleBarOpen(Idle with { CloudStale = true, Active = false }));

    [Fact]
    public void TheStaleBarStaysClosedOverResults()
        => Assert.False(TagCloudViewPolicy.StaleBarOpen(Idle with { CloudStale = true, ShowingResults = true }));

    [Fact]
    public void TheStaleBarStaysClosedWithoutACloud()
        => Assert.False(TagCloudViewPolicy.StaleBarOpen(Idle with { CloudStale = true, CloudCount = 0 }));

    // ---- a new cloud from the service ----

    [Fact]
    public void ANewCloudBeforeTheFirstLoadIsIgnored()
        => Assert.Equal(TagCloudChangeAction.Ignore,
            TagCloudViewPolicy.OnCloudChanged(Idle with { Loaded = false }, isNewCloud: true, newCloudCount: 3));

    [Fact]
    public void TheCloudThePageAlreadyHoldsIsIgnored()
        => Assert.Equal(TagCloudChangeAction.Ignore,
            TagCloudViewPolicy.OnCloudChanged(Idle, isNewCloud: false, newCloudCount: 2));

    [Fact]
    public void ANewCloudOverAnEmptyPageArrivesAtOnce()
        => Assert.Equal(TagCloudChangeAction.ApplyArrival,
            TagCloudViewPolicy.OnCloudChanged(Idle with { CloudCount = 0 }, isNewCloud: true, newCloudCount: 1));

    [Fact]
    public void ANewCloudOverAShownCloudIsOnlyOffered()
        // Re-placing it would move every word being read.
        => Assert.Equal(TagCloudChangeAction.MarkStale,
            TagCloudViewPolicy.OnCloudChanged(Idle, isNewCloud: true, newCloudCount: 3));

    [Fact]
    public void AnEmptyNewCloudOverAnEmptyPageIsOnlyMarked()
        => Assert.Equal(TagCloudChangeAction.MarkStale,
            TagCloudViewPolicy.OnCloudChanged(Idle with { CloudCount = 0 }, isNewCloud: true, newCloudCount: 0));

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void AnEmptyPageThatIsBusyOrAwayOnlyMarksTheNewCloud(bool active, bool showingResults, bool transitioning)
    {
        var state = Idle with
        {
            Active = active,
            ShowingResults = showingResults,
            Transitioning = transitioning,
            CloudCount = 0,
        };
        Assert.Equal(TagCloudChangeAction.MarkStale,
            TagCloudViewPolicy.OnCloudChanged(state, isNewCloud: true, newCloudCount: 1));
    }

    // ---- coming back to the page ----

    [Fact]
    public void TheFirstVisitLoads()
    {
        // Whatever else the state says, nothing has been loaded to show yet.
        var state = Idle with { Loaded = false, CloudStale = true, RebuildPending = true };
        Assert.Equal(TagCloudReentryAction.Load, TagCloudViewPolicy.OnNavigatedTo(state, "pixiv", "pixiv"));
    }

    [Fact]
    public void ANewerCloudArrivesWhenNoResultsAreOpen()
    {
        var state = Idle with { CloudStale = true, RebuildPending = true, Searching = true };
        Assert.Equal(TagCloudReentryAction.ApplyArrival, TagCloudViewPolicy.OnNavigatedTo(state, "pixiv", "pixiv"));
    }

    [Fact]
    public void ANewerCloudWaitsWhileResultsAreOpen()
    {
        var state = Idle with { CloudStale = true, ShowingResults = true };
        Assert.Equal(TagCloudReentryAction.Nothing, TagCloudViewPolicy.OnNavigatedTo(state, "pixiv", "pixiv"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WorkFinishedWhileAwayIsBuiltEvenOverResults(bool showingResults)
    {
        var state = Idle with { RebuildPending = true, ShowingResults = showingResults };
        Assert.Equal(TagCloudReentryAction.RebuildPending, TagCloudViewPolicy.OnNavigatedTo(state, "pixiv", "pixiv"));
    }

    [Fact]
    public void OpenResultsAreLeftAsTheyWere()
        => Assert.Equal(TagCloudReentryAction.Nothing,
            TagCloudViewPolicy.OnNavigatedTo(Idle with { ShowingResults = true }, "pixiv", "pixiv"));

    [Fact]
    public void AnEmptyCloudHasNothingToShow()
        => Assert.Equal(TagCloudReentryAction.Nothing,
            TagCloudViewPolicy.OnNavigatedTo(Idle with { CloudCount = 0, Searching = true }, "pixiv", null));

    [Fact]
    public void TextInTheSearchBoxShowsItsResults()
        => Assert.Equal(TagCloudReentryAction.Search,
            TagCloudViewPolicy.OnNavigatedTo(Idle with { Searching = true }, "fanbox", "pixiv"));

    [Fact]
    public void AnotherSelectedPlatformSwapsTheCloud()
        => Assert.Equal(TagCloudReentryAction.SwapProvider,
            TagCloudViewPolicy.OnNavigatedTo(Idle, "fanbox", "pixiv"));

    [Fact]
    public void ASelectedPlatformWithNoCloudYetSwapsTheCloud()
        => Assert.Equal(TagCloudReentryAction.SwapProvider,
            TagCloudViewPolicy.OnNavigatedTo(Idle, "pixiv", null));

    [Theory]
    [InlineData("pixiv", "pixiv")]
    [InlineData("PIXIV", "pixiv")]
    [InlineData(null, "pixiv")]
    [InlineData(null, null)]
    public void TheSameOrNoSelectedPlatformRelaysTheCloud(string? selected, string? rendered)
        => Assert.Equal(TagCloudReentryAction.Relayout,
            TagCloudViewPolicy.OnNavigatedTo(Idle, selected, rendered));
}
