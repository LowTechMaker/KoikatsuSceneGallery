namespace KoikatsuSceneGallery.Helpers;

/// <summary>The tag cloud page's state, as its decisions need it.</summary>
/// <param name="Loaded">The first load has been started.</param>
/// <param name="Active">The page is on screen.</param>
/// <param name="Transitioning">A reveal, return or platform swap is animating.</param>
/// <param name="ShowingResults">A tag's results are open instead of the cloud.</param>
/// <param name="CloudStale">The service built a newer cloud than the one shown.</param>
/// <param name="RebuildPending">Something finished while the page was away and must be built on return.</param>
/// <param name="CloudCount">Platforms in the cloud the page holds.</param>
/// <param name="Searching">The search box has text.</param>
public readonly record struct TagCloudViewState(
    bool Loaded,
    bool Active,
    bool Transitioning,
    bool ShowingResults,
    bool CloudStale,
    bool RebuildPending,
    int CloudCount,
    bool Searching);

/// <summary>What to do when the service reports a new cloud.</summary>
public enum TagCloudChangeAction
{
    /// <summary>Not loaded yet, nothing new, or the page's own first build.</summary>
    Ignore,
    /// <summary>The page shows an empty cloud and nothing else: the new one simply arrives.</summary>
    ApplyArrival,
    /// <summary>Offer it, since re-placing the cloud moves every word being read.</summary>
    MarkStale,
}

/// <summary>What to do when the page is navigated to.</summary>
public enum TagCloudReentryAction
{
    /// <summary>First visit: start the load.</summary>
    Load,
    /// <summary>A newer cloud came while nobody was looking: let it arrive.</summary>
    ApplyArrival,
    /// <summary>Build what finished while the page was away.</summary>
    RebuildPending,
    /// <summary>Show the search results for the text still in the box.</summary>
    Search,
    /// <summary>Show the cloud of the platform the bar now selects.</summary>
    SwapProvider,
    /// <summary>Show the same cloud again, re-placed for the current size.</summary>
    Relayout,
    /// <summary>Results stay open, or there is no cloud to show.</summary>
    Nothing,
}

/// <summary>
/// The tag cloud page's branching, kept apart from XAML so it can be tested.
/// The page carries out the answer; these only decide.
/// </summary>
public static class TagCloudViewPolicy
{
    /// <summary>Whether the "newer tags available" bar is open.</summary>
    public static bool StaleBarOpen(TagCloudViewState state)
        => state.CloudStale && state.Active && !state.ShowingResults && state.CloudCount > 0;

    /// <param name="state">The page as it is now.</param>
    /// <param name="isNewCloud">The service holds a cloud, and it is not the one the page shows.</param>
    /// <param name="newCloudCount">Platforms in the service's cloud.</param>
    public static TagCloudChangeAction OnCloudChanged(TagCloudViewState state, bool isNewCloud, int newCloudCount)
    {
        // The first build raises this too, and the page asked for it.
        if (!state.Loaded || !isNewCloud) return TagCloudChangeAction.Ignore;
        if (state.Active && !state.ShowingResults && !state.Transitioning
            && state.CloudCount == 0 && newCloudCount > 0)
            return TagCloudChangeAction.ApplyArrival;
        return TagCloudChangeAction.MarkStale;
    }

    /// <param name="state">The page as it is when navigated to.</param>
    /// <param name="selectedProviderId">The platform the bar selects, if any.</param>
    /// <param name="renderedProviderId">The platform whose cloud was built last, if any.</param>
    public static TagCloudReentryAction OnNavigatedTo(
        TagCloudViewState state, string? selectedProviderId, string? renderedProviderId)
    {
        if (!state.Loaded) return TagCloudReentryAction.Load;
        if (state.CloudStale && !state.ShowingResults) return TagCloudReentryAction.ApplyArrival;
        if (state.RebuildPending) return TagCloudReentryAction.RebuildPending;
        if (state.ShowingResults || state.CloudCount == 0) return TagCloudReentryAction.Nothing;
        if (state.Searching) return TagCloudReentryAction.Search;
        return selectedProviderId is not null
            && !TagCloudProviderScope.SameProvider(selectedProviderId, renderedProviderId)
            ? TagCloudReentryAction.SwapProvider
            : TagCloudReentryAction.Relayout;
    }
}
