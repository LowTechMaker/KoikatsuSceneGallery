using CommunityToolkit.Mvvm.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.ViewModels;

public partial class SettingsViewModel
{
    // ── Navigation visibility ──────────────────────────────────
    [ObservableProperty]
    public partial bool ShowGalleryNav { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowCharactersNav { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowCoordinatesNav { get; set; } = true;

    /// <summary>
    /// Browsing without the selected sections: hides the pages checked in the
    /// simple-mode list and adjusts the home page and mod-update checks
    /// accordingly. MainWindow, HomePage and HomeStats follow
    /// <see cref="SimpleModeChanged"/>; <see cref="NavItemVisibilityChanged"/>
    /// does not fire for it, because the entries are hidden by simple-mode
    /// policy rather than the navigation-tab toggles.
    /// </summary>
    [ObservableProperty]
    public partial bool SimpleModeEnabled { get; set; }

    [ObservableProperty]
    public partial bool SimpleModeHideLauncher { get; set; }

    [ObservableProperty]
    public partial bool SimpleModeHideRecommended { get; set; }

    [ObservableProperty]
    public partial bool SimpleModeHideAuthors { get; set; }

    [ObservableProperty]
    public partial bool SimpleModeHideDiscovery { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideTags { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideRating { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideUsage { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideAnalytics { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideImport { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideModUpdates { get; set; }

    private volatile HashSet<string> _simpleModeHiddenSnapshot = SimpleModePolicy.Normalize(null);

    /// <summary>
    /// Thread-safe check of whether <paramref name="tag"/> is currently hidden by simple mode.
    /// </summary>
    public bool IsSimpleModeHidden(string tag)
        => SimpleModePolicy.IsHidden(SimpleModeEnabled, _simpleModeHiddenSnapshot, tag);

    /// <summary>
    /// Which section to open at startup (or when leaving a newly hidden launcher).
    /// </summary>
    public string SimpleModeStartPage
        => SimpleModePolicy.StartPage(SimpleModeEnabled, _simpleModeHiddenSnapshot);

    /// <summary>
    /// The global online/local browse mode. Unlike the per-browser filters this
    /// one is persisted and fanned out to every gallery, so the title bar and
    /// the navigation pane agree with what the grids are showing.
    /// </summary>
    [ObservableProperty]
    public partial CardOriginSelection BrowseOrigin { get; set; } = CardOriginSelection.All;

    /// <summary>
    /// False when no platform plugin is installed. Set once at startup.
    /// </summary>
    public bool PlatformFilteringAvailable { get; set; } = true;

    /// <summary>
    /// The browse origin actually worth applying. Without a platform installed
    /// every card counts as not-local, so the stored choice would silently
    /// empty or not change the galleries. The stored value is deliberately left
    /// alone rather than reset, so reinstalling a plugin brings the user's own
    /// choice back.
    /// </summary>
    public CardOriginSelection EffectiveBrowseOrigin =>
        PlatformFilteringAvailable ? BrowseOrigin : CardOriginSelection.All;

    public event Action<string, bool>? NavItemVisibilityChanged;
    public event Action<CardOriginSelection>? BrowseOriginChanged;
    /// <summary>Raised on the setter's thread when simple mode toggles; MainWindow enqueues to the UI thread.</summary>
    public event Action<bool>? SimpleModeChanged;

    partial void OnBrowseOriginChanged(CardOriginSelection value)
    {
        if (_isLoading) return;
        ScheduleSave();
        BrowseOriginChanged?.Invoke(value);
    }

    partial void OnShowGalleryNavChanged(bool value) => OnNavVisibilityChanged("gallery", value);
    partial void OnShowCharactersNavChanged(bool value) => OnNavVisibilityChanged("characters", value);
    partial void OnShowCoordinatesNavChanged(bool value) => OnNavVisibilityChanged("coordinates", value);

    private void OnNavVisibilityChanged(string tag, bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
        NavItemVisibilityChanged?.Invoke(tag, value);
    }

    partial void OnSimpleModeEnabledChanged(bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
        SimpleModeChanged?.Invoke(value);
    }

    partial void OnSimpleModeHideLauncherChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideRecommendedChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideAuthorsChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideDiscoveryChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideTagsChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideRatingChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideUsageChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideAnalyticsChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideImportChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideModUpdatesChanged(bool value) => OnSimpleModeItemChanged();

    private void OnSimpleModeItemChanged()
    {
        RebuildSimpleModeHiddenSnapshot();
        if (_isLoading) return;
        ScheduleSave();
        SimpleModeChanged?.Invoke(SimpleModeEnabled);
    }

    private void RebuildSimpleModeHiddenSnapshot()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (SimpleModeHideLauncher) set.Add("home");
        if (SimpleModeHideRecommended) set.Add("recommended");
        if (SimpleModeHideAuthors) set.Add("authors");
        if (SimpleModeHideDiscovery) set.Add("discovery");
        if (SimpleModeHideTags) set.Add("tags");
        if (SimpleModeHideRating) set.Add("rating");
        if (SimpleModeHideUsage) set.Add("usage");
        if (SimpleModeHideAnalytics) set.Add("analytics");
        if (SimpleModeHideImport) set.Add("import");
        if (SimpleModeHideModUpdates) set.Add("modupdates");
        _simpleModeHiddenSnapshot = set;
    }

    private List<string> GetHiddenNavItems()
    {
        var list = new List<string>();
        if (!ShowGalleryNav) list.Add("gallery");
        if (!ShowCharactersNav) list.Add("characters");
        if (!ShowCoordinatesNav) list.Add("coordinates");
        return list;
    }
}
