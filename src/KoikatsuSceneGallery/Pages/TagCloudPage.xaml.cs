using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.Foundation;

namespace KoikatsuSceneGallery.Pages;

/// <summary>
/// The tag cloud: every platform's tags as words sized by use, each opening the
/// cards that carry it. The page keeps all of its state here and is split by
/// concern into partial files, with the logic that needs no XAML in collaborators:
/// <list type="bullet">
/// <item><c>TagCloudPage.Cloud.cs</c> builds the platform bar and the cloud, places the words and warms the dictionary.</item>
/// <item><c>TagCloudPage.Results.cs</c> opens a tag's cards and article, and plays the way back to the cloud.</item>
/// <item><c>TagCloudPage.Search.cs</c> filters every platform's tags by the search box.</item>
/// <item><see cref="TagArticleStore"/> holds the dictionary answers: labels, alias folding, warming and article addresses.</item>
/// <item><see cref="TagCloudProviderScope"/> picks the platforms the title bar allows and finds a platform's group.</item>
/// <item><see cref="TagCloudViewPolicy"/> decides what a new cloud or a return to the page should do.</item>
/// </list>
/// </summary>
public sealed partial class TagCloudPage : Page
{
    private readonly TagCloudService _tags = App.Services.GetRequiredService<TagCloudService>();
    private readonly SettingsViewModel _settings = App.Services.GetRequiredService<SettingsViewModel>();
    private readonly IAppLogger _logger = App.Services.GetRequiredService<IAppLogger>();
    private readonly TagCloudMotion _motion = new();
    private readonly DispatcherQueueTimer _searchTimer;

    private IReadOnlyList<TagCloudProviderGroup> _cloud = [];
    private IReadOnlyList<TagCloudProviderGroup> _allTags = [];
    private bool _syncing;
    private bool _loaded;
    private bool _active;
    private bool _transitioning;
    private bool _showingResults;
    private bool _openedFromSearch;
    private bool _layoutPending;
    /// <summary>
    /// Something finished while the page was off screen and must be built when
    /// it comes back. Touching the cloud's elements while the page is out of
    /// the visual tree is what this exists to avoid.
    /// </summary>
    private bool _rebuildPending;
    /// <summary>
    /// The sidecars were read again (a re-fetch wrote more) since this page
    /// built its cloud. Applied at once when the page is next entered; while it
    /// is on screen it is only offered, because re-placing the cloud moves every
    /// word the reader was looking at.
    /// </summary>
    private bool _cloudStale;
    private int _layoutGeneration;
    private int _transitionGeneration;
    private Size _layoutSize;
    private string? _renderedProviderId;
    private TagCloudMotion.CloudEntryPace _pendingBarPace;

    /// <summary>
    /// Platform dictionary answers. Only ever read from the plugin's own cache
    /// when the cloud is built, so a cold start renders at once; the background
    /// pass fills it and re-places the cloud in one go rather than nudging words
    /// about as each answer lands.
    /// </summary>
    private readonly TagArticleStore _articles = new(App.Services.GetRequiredService<TagDictionaryService>());
    private CancellationTokenSource? _warming;

    // Kept so going back can reverse the exact words that flew away, instead of
    // rebuilding the cloud and replaying its arrival.
    private Button? _chosenTag;
    private Point _revealCenter;

    public TagCloudPage()
    {
        InitializeComponent();
        // Cached so returning from a card's detail page does not rebuild the
        // cloud; the idle animation is stopped explicitly on the way out.
        NavigationCacheMode = NavigationCacheMode.Required;
        _searchTimer = DispatcherQueue.CreateTimer();
        _searchTimer.Interval = AppTiming.SearchDebounce;
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += (_, _) => ApplySearch();
        AutomationProperties.SetName(TagSearchBox, TagSearchBox.PlaceholderText);
        _settings.BrowseOriginChanged += OnBrowseOriginChanged;
        _tags.CloudChanged += OnCloudChanged;
    }

    private bool IsSearching => !string.IsNullOrWhiteSpace(TagSearchBox.Text);

    private TagCloudViewState ViewState => new(
        Loaded: _loaded,
        Active: _active,
        Transitioning: _transitioning,
        ShowingResults: _showingResults,
        CloudStale: _cloudStale,
        RebuildPending: _rebuildPending,
        CloudCount: _cloud.Count,
        Searching: IsSearching);

    private void OnCloudChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        var next = _tags.Cloud;
        var action = TagCloudViewPolicy.OnCloudChanged(
            ViewState,
            isNewCloud: next is not null && !ReferenceEquals(next, _cloud),
            newCloudCount: next?.Count ?? 0);
        switch (action)
        {
            case TagCloudChangeAction.ApplyArrival:
                ApplyNewCloud(TagCloudMotion.CloudEntryPace.Arrival);
                break;
            case TagCloudChangeAction.MarkStale:
                _cloudStale = true;
                UpdateStaleBar();
                break;
        }
    });

    private void UpdateStaleBar()
    {
        if (TagCloudViewPolicy.StaleBarOpen(ViewState))
        {
            FindName(nameof(CloudStaleBar));
            CloudStaleBar.IsOpen = true;
        }
        else if (CloudStaleBar is not null)
        {
            CloudStaleBar.IsOpen = false;
        }
    }

    private void StaleRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (!_active || _transitioning || _showingResults) return;
        ApplyNewCloud(TagCloudMotion.CloudEntryPace.Swap);
    }

    private void ApplyNewCloud(TagCloudMotion.CloudEntryPace pace)
    {
        _cloudStale = false;
        _cloud = _tags.Cloud ?? _cloud;
        _allTags = _tags.AllTags ?? _cloud;
        UpdateStaleBar();
        _transitionGeneration++;
        _layoutGeneration++;
        _motion.StopIdle();
        ShowCloud();
        BuildProviderBar(pace);
        if (IsSearching) ApplySearch();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _active = true;
        var selectedProviderId = (ProviderSwitcher.SelectedItem as FrameworkElement)?.Tag as string;
        switch (TagCloudViewPolicy.OnNavigatedTo(ViewState, selectedProviderId, _renderedProviderId))
        {
            case TagCloudReentryAction.Load:
                _loaded = true;
                Load();
                break;
            case TagCloudReentryAction.ApplyArrival:
                // Nobody was looking at the old cloud, so there is nothing to
                // disturb: the new one simply arrives.
                _rebuildPending = false;
                ApplyNewCloud(TagCloudMotion.CloudEntryPace.Arrival);
                break;
            case TagCloudReentryAction.RebuildPending:
                // Something finished while the page was away and could not be shown
                // then. Now it can.
                _rebuildPending = false;
                ShowCloud();
                BuildProviderBar(TagCloudMotion.CloudEntryPace.Arrival);
                if (IsSearching) ApplySearch();
                break;
            case TagCloudReentryAction.Search:
                ApplySearch();
                break;
            case TagCloudReentryAction.SwapProvider:
                ShowCloud();
                BuildCloud(TagCloudProviderScope.Find(_cloud, selectedProviderId),
                    TagCloudMotion.CloudEntryPace.Swap);
                break;
            case TagCloudReentryAction.Relayout:
                ShowCloud();
                LayoutCloud(entry: null);
                break;
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _active = false;
        _searchTimer.Stop();
        _layoutGeneration++;
        _transitionGeneration++;
        SetTransitioning(false);
        // Keep the revealed endpoints when returning from a card's details.
        // An interrupted cloud transition instead resumes as a settled cloud.
        _motion.StopIdle(resetVisuals: !_showingResults);
        // The lookups are paced seconds apart; letting a pass run on for a page
        // nobody is looking at would keep pixiv busy for nothing.
        _warming?.Cancel();
        base.OnNavigatedFrom(e);
    }

    private void Load() => UiEventGuard.Run(_logger, "TagCloud.Load", async () =>
    {
        BusyPanel.Visibility = Visibility.Visible;
        BusyRing.IsActive = true;
        CloudHost.Visibility = Visibility.Collapsed;
        SearchResultsHost.Visibility = Visibility.Collapsed;
        try
        {
            _cloud = _tags.Cloud ?? await _tags.BuildAsync();
            _allTags = _tags.AllTags ?? _cloud;
        }
        finally
        {
            BusyRing.IsActive = false;
            BusyPanel.Visibility = Visibility.Collapsed;
        }

        // The scan reads every sidecar on disk, so this await lasts seconds and
        // the page can be left during it. Building then puts sixty buttons into
        // a panel that is no longer in the visual tree and starts composition
        // animations and a scoped batch against their visuals — which is a
        // native fault, not an exception anything here could catch.
        if (!_active) { _rebuildPending = true; return; }
        BuildProviderBar(TagCloudMotion.CloudEntryPace.Arrival);
        if (IsSearching) ApplySearch();
    });

    /// <summary>
    /// Rebuilds for the platform the title bar now names.
    /// </summary>
    private void OnBrowseOriginChanged(CardOriginSelection origin)
    {
        _ = origin;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_loaded) return;
            if (!_active) { _rebuildPending = true; return; }
            // A platform switch is a different question, not a step back inside
            // the current one, so any open result set is abandoned.
            _transitionGeneration++;
            _layoutGeneration++;
            _openedFromSearch = false;
            SetTransitioning(false);
            _motion.StopIdle();
            ShowCloud();
            BuildProviderBar(TagCloudMotion.CloudEntryPace.Swap);
            if (IsSearching) ApplySearch();
        });
    }

    private static string ProviderName(string providerId) => PlatformDisplayName.For(providerId);

    private void HeaderBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < UiMetrics.DiscoveryNarrowWidth;
        Grid.SetRow(HeaderActions, narrow ? 1 : 0);
        Grid.SetColumn(HeaderActions, narrow ? 0 : 1);
        Grid.SetColumnSpan(HeaderActions, narrow ? 2 : 1);
        TagSearchBox.Width = narrow ? Math.Max(160, Math.Min(320, e.NewSize.Width - 24)) : 240;
    }

    private void ShowEmpty(string titleKey, string descriptionKey)
    {
        EmptyTitle.Text = UiText.Get(titleKey);
        EmptyDescription.Text = UiText.Get(descriptionKey);
    }

    private static Point CenterIn(FrameworkElement element, UIElement target)
    {
        try
        {
            return element.TransformToVisual(target)
                .TransformPoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        }
        catch (ArgumentException)
        {
            return new(0, 0);
        }
    }
}
