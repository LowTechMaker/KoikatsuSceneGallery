using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace KoikatsuSceneGallery.Pages;

public sealed partial class UsageAnalyticsPage : Page
{
    private const double WideLayoutBreakpoint = 900;

    private readonly UsageRecordService _records;
    private readonly CardStateService _states;
    private readonly LibraryRegistry _libraries;
    private readonly TagCloudService _tagCloud;
    private readonly AuthorInfoService _authors;
    private readonly GalleryViewModel _gallery;
    private readonly SettingsViewModel _settings;
    private readonly IAppLogger _logger;

    private readonly UsageAnalyticsViewModel _viewModel;

    private readonly KeyedLazyPool<LibraryKind, LibraryBrowser> _browsers = new();
    private readonly DispatcherQueueTimer _stateDebounceTimer;
    private CancellationTokenSource? _loadCts;
    private LibraryBrowser? _activeBrowser;
    private LibraryKind _selectedDrillDownKind = LibraryKind.Scenes;
    private IReadOnlyDictionary<LibraryKind, IReadOnlyList<CardBase>>? _drillDownScope;
    private string _drillDownHeading = string.Empty;
    private bool _isDrilledDown;
    private bool _syncingControls;
    private bool _syncingDrillDownKind;
    private bool _isNavigatedTo;
    private bool _initialized;

    public UsageAnalyticsPage()
    {
        _records = App.Services.GetRequiredService<UsageRecordService>();
        _states = App.Services.GetRequiredService<CardStateService>();
        _libraries = App.Services.GetRequiredService<LibraryRegistry>();
        _tagCloud = App.Services.GetRequiredService<TagCloudService>();
        _authors = App.Services.GetRequiredService<AuthorInfoService>();
        _gallery = App.Services.GetRequiredService<GalleryViewModel>();
        _settings = App.Services.GetRequiredService<SettingsViewModel>();
        _logger = App.Services.GetRequiredService<IAppLogger>();
        _viewModel = new(
            _records,
            _states,
            _libraries,
            _gallery,
            App.Services.GetRequiredService<TagDictionaryService>(),
            App.Services.GetRequiredService<PostSidecarCache>(),
            App.Services.GetRequiredService<PluginService>().Capabilities,
            _logger);
        InitializeComponent();
        _initialized = true;
        NavigationCacheMode = NavigationCacheMode.Required;

        _stateDebounceTimer = DispatcherQueue.CreateTimer();
        _stateDebounceTimer.Interval = TimeSpan.FromMilliseconds(400);
        _stateDebounceTimer.IsRepeating = false;
        _stateDebounceTimer.Tick += (_, _) =>
        {
            if (_isNavigatedTo) Reload();
        };
    }

    private Visibility InvertBool(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _isNavigatedTo = true;

        _records.Recorded += OnRecordsChanged;
        _states.StateChanged += OnStateChanged;
        _tagCloud.CloudChanged += OnCloudChanged;
        foreach (var library in _libraries.All)
        {
            library.CardsChanged += OnLibraryCardsChanged;
            if (library.Cards.Count == 0)
                UiEventGuard.Run(_logger, "Analytics.LoadLibrary", () => library.LoadAsync());
        }

        _gallery.ActivateThumbnailRequests();
        SyncFilterControls();
        UpdateViewChrome();
        Reload();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _isNavigatedTo = false;
        _stateDebounceTimer.Stop();
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        _records.Recorded -= OnRecordsChanged;
        _states.StateChanged -= OnStateChanged;
        _tagCloud.CloudChanged -= OnCloudChanged;
        foreach (var library in _libraries.All)
            library.CardsChanged -= OnLibraryCardsChanged;

        _activeBrowser?.Deactivate();
        _activeBrowser = null;
        base.OnNavigatedFrom(e);
    }

    private void OnRecordsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (_isNavigatedTo) Reload();
    });

    private void OnStateChanged(string _) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_isNavigatedTo) return;
        _stateDebounceTimer.Stop();
        _stateDebounceTimer.Start();
    });

    private void OnCloudChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (_isNavigatedTo) Reload();
    });

    private void OnLibraryCardsChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_isNavigatedTo) Reload();
    });

    private void Reload()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _loadCts = cts;

        UiEventGuard.Run(_logger, "Analytics.Load", async () =>
        {
            await _viewModel.LoadAsync(cts.Token);
            if (!_isNavigatedTo || cts.IsCancellationRequested) return;
            UpdateDashboardVisibility();
        });
    }

    private void UpdateDashboardVisibility()
    {
        DashboardScroll.Visibility = _viewModel.HasData ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateViewChrome()
    {
        Header.Visibility = _isDrilledDown ? Visibility.Collapsed : Visibility.Visible;
        DrillDownHeader.Visibility = _isDrilledDown ? Visibility.Visible : Visibility.Collapsed;
        DashboardRoot.Visibility = _isDrilledDown ? Visibility.Collapsed : Visibility.Visible;
        DrillDownRoot.Visibility = _isDrilledDown ? Visibility.Visible : Visibility.Collapsed;
        UpdateDashboardVisibility();
        SyncActiveBrowser();
    }

    private void SyncFilterControls()
    {
        _syncingControls = true;
        try
        {
            RangeSwitcher.SelectedIndex = _viewModel.SelectedRange switch
            {
                UsageAnalyticsTimeRange.Last7Days => 1,
                UsageAnalyticsTimeRange.Last30Days => 2,
                UsageAnalyticsTimeRange.Last90Days => 3,
                _ => 0,
            };
            KindSwitcher.SelectedIndex = _viewModel.SelectedKind switch
            {
                UsageAnalyticsCardKind.Scene => 1,
                UsageAnalyticsCardKind.Character => 2,
                UsageAnalyticsCardKind.Coordinate => 3,
                _ => 0,
            };
            SourceSwitcher.SelectedIndex = _viewModel.SelectedSource switch
            {
                UsageAnalyticsSource.App => 1,
                UsageAnalyticsSource.Studio => 2,
                _ => 0,
            };
            IncludeHiddenCheck.IsChecked = _viewModel.IncludeHidden;
        }
        finally
        {
            _syncingControls = false;
        }
    }

    private void RangeSwitcher_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _syncingControls || RangeSwitcher?.SelectedItem is not FrameworkElement { Tag: string tag }) return;
        if (!Enum.TryParse<UsageAnalyticsTimeRange>(tag, out var range)) return;
        if (_viewModel.SelectedRange == range) return;
        _viewModel.SelectedRange = range;
        Reload();
    }

    private void KindSwitcher_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _syncingControls || KindSwitcher?.SelectedItem is not FrameworkElement { Tag: string tag }) return;
        if (!Enum.TryParse<UsageAnalyticsCardKind>(tag, out var kind)) return;
        if (_viewModel.SelectedKind == kind) return;
        _viewModel.SelectedKind = kind;
        Reload();
    }

    private void SourceSwitcher_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _syncingControls || SourceSwitcher?.SelectedItem is not FrameworkElement { Tag: string tag }) return;
        if (!Enum.TryParse<UsageAnalyticsSource>(tag, out var source)) return;
        if (_viewModel.SelectedSource == source) return;
        _viewModel.SelectedSource = source;
        Reload();
    }

    private void IncludeHidden_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _syncingControls) return;
        var includeHidden = IncludeHiddenCheck.IsChecked == true;
        if (_viewModel.IncludeHidden == includeHidden) return;
        _viewModel.IncludeHidden = includeHidden;
        Reload();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => Reload();

    private void ResetFilters_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ResetFilters();
        SyncFilterControls();
        Reload();
    }

    private void KpiTopTag_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.TopTagRow is { } row)
            OpenTagDrillDown(row);
    }

    private void TagRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TagUsageRow row })
            OpenTagDrillDown(row);
    }

    private void OpenTagDrillDown(TagUsageRow row)
    {
        var matches = _viewModel.ResolveCardsByKind(row.CardPaths);
        if (matches.Count == 0) return;
        EnterDrillDown(row.DisplayName, matches);
    }

    private void KpiTopAuthor_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.TopAuthorRow is { } row)
            OpenAuthor(row);
    }

    private void AuthorRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AuthorUsageRow row })
            OpenAuthor(row);
    }

    private void OpenAuthor(AuthorUsageRow row)
    {
        if (_settings.IsSimpleModeHidden("authors"))
        {
            MainWindow.Instance?.ShowLibraryFacet(LibraryFacetKind.Author, row.AuthorKey, row.DisplayName);
            return;
        }

        var summary = _authors.GetSummaries()
            .FirstOrDefault(item => item.Display.Key == row.AuthorKey);
        if (summary is not null)
        {
            Frame.Navigate(typeof(AuthorDetailPage), new AuthorDetailNavigationParameter(summary));
            return;
        }

        var matches = _viewModel.ResolveCardsByKind(row.CardPaths);
        if (matches.Count > 0)
            EnterDrillDown(row.DisplayName, matches);
    }

    private void CardRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CardUsageRow { Card: { } card } }) return;
        var contextCards = _viewModel.TopCards
            .Select(row => row.Card)
            .OfType<CardBase>()
            .ToArray();
        if (contextCards.Length > 0)
            new BrowseContext(UiText.Get("Analytics_SectionCards.Text"), contextCards).Open(Frame, card);
        else
            BrowseContexts.From(card).Open(Frame, card);
    }

    private void EnterDrillDown(string title, IReadOnlyDictionary<LibraryKind, IReadOnlyList<CardBase>> matches)
    {
        _drillDownHeading = title;
        _drillDownScope = matches;
        _isDrilledDown = true;

        var totalCards = matches.Values.Sum(list => list.Count);
        DrillDownTitle.Text = title;
        DrillDownSubtitle.Text = UiText.Format("Analytics_DrillDownCount", totalCards.ToString("N0"));

        UpdateDrillDownTabs(matches);
        foreach (var (kind, browser) in _browsers.CreatedEntries)
        {
            var scope = matches.TryGetValue(kind, out var cards) ? cards : [];
            browser.ResetScope(scope, title);
        }

        UpdateViewChrome();
    }

    private void DrillDownBack_Click(object sender, RoutedEventArgs e)
    {
        if (!_isDrilledDown) return;
        _isDrilledDown = false;
        _drillDownScope = null;
        UpdateViewChrome();
    }

    private void UpdateDrillDownTabs(IReadOnlyDictionary<LibraryKind, IReadOnlyList<CardBase>> matches)
    {
        var kinds = new (LibraryKind Kind, SelectorBarItem Item, string LabelKey)[]
        {
            (LibraryKind.Scenes, ScenesKindItem, "Library_Scenes.Text"),
            (LibraryKind.Characters, CharactersKindItem, "Library_Characters.Text"),
            (LibraryKind.Coordinates, CoordinatesKindItem, "Library_Coordinates.Text"),
        };

        var nonEmptyCount = 0;
        LibraryKind? firstNonEmpty = null;
        var selectedHasCards = false;

        foreach (var (kind, item, labelKey) in kinds)
        {
            var count = matches.TryGetValue(kind, out var cards) ? cards.Count : 0;
            item.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            item.Text = UiText.Format("Analytics_KindTabFormat", UiText.Get(labelKey), count);
            if (count > 0)
            {
                nonEmptyCount++;
                firstNonEmpty ??= kind;
                if (kind == _selectedDrillDownKind) selectedHasCards = true;
            }
        }

        if (!selectedHasCards && firstNonEmpty is { } fallback)
            _selectedDrillDownKind = fallback;

        KindSelectorBar.Visibility = nonEmptyCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        _syncingDrillDownKind = true;
        try
        {
            KindSelectorBar.SelectedItem = _selectedDrillDownKind switch
            {
                LibraryKind.Characters => CharactersKindItem,
                LibraryKind.Coordinates => CoordinatesKindItem,
                _ => ScenesKindItem,
            };
        }
        finally
        {
            _syncingDrillDownKind = false;
        }
    }

    private void KindSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_initialized || _syncingDrillDownKind || sender.SelectedItem?.Tag is not string tag) return;
        if (!Enum.TryParse<LibraryKind>(tag, out var kind)) return;
        _selectedDrillDownKind = kind;
        SyncActiveBrowser();
    }

    private LibraryBrowser GetOrCreateBrowser(LibraryKind kind)
    {
        return _browsers.GetOrCreate(kind, targetKind =>
        {
            var scope = _drillDownScope is not null && _drillDownScope.TryGetValue(targetKind, out var cards)
                ? cards
                : [];
            var browser = new LibraryBrowser
            {
                Visibility = Visibility.Collapsed,
                ShowKindHeading = false,
            };
            browser.Initialize(targetKind, scope, _drillDownHeading);
            BrowserHost.Children.Add(browser);
            return browser;
        });
    }

    private void SyncActiveBrowser()
    {
        IReadOnlyList<CardBase>? scope = null;
        LibraryKind? targetKind = _isNavigatedTo
            && _isDrilledDown
            && _drillDownScope is not null
            && _drillDownScope.TryGetValue(_selectedDrillDownKind, out scope)
            && scope.Count > 0
            ? _selectedDrillDownKind
            : null;

        var target = targetKind is { } kind ? GetOrCreateBrowser(kind) : null;
        foreach (var browser in _browsers.CreatedValues)
            browser.Visibility = ReferenceEquals(browser, target) ? Visibility.Visible : Visibility.Collapsed;

        if (!ReferenceEquals(_activeBrowser, target))
        {
            _activeBrowser?.Deactivate();
            _activeBrowser = target;
            _activeBrowser?.Activate(Frame);
        }
    }

    private void FilterBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 740;
        Grid.SetRow(SourceSwitcher, narrow ? 1 : 0);
        Grid.SetColumn(SourceSwitcher, narrow ? 0 : 1);
        Grid.SetRow(IncludeHiddenCheck, narrow ? 1 : 0);
        Grid.SetColumn(IncludeHiddenCheck, narrow ? 1 : 2);
        Grid.SetColumnSpan(IncludeHiddenCheck, narrow ? 2 : 1);
    }

    private void KpiGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < WideLayoutBreakpoint;
        if (narrow)
        {
            Grid.SetRow(KpiTotalCard, 0);
            Grid.SetColumn(KpiTotalCard, 0);
            Grid.SetColumnSpan(KpiTotalCard, 2);

            Grid.SetRow(KpiCardsCard, 0);
            Grid.SetColumn(KpiCardsCard, 2);
            Grid.SetColumnSpan(KpiCardsCard, 2);

            Grid.SetRow(KpiTopTagCard, 1);
            Grid.SetColumn(KpiTopTagCard, 0);
            Grid.SetColumnSpan(KpiTopTagCard, 2);

            Grid.SetRow(KpiTopAuthorCard, 1);
            Grid.SetColumn(KpiTopAuthorCard, 2);
            Grid.SetColumnSpan(KpiTopAuthorCard, 2);
        }
        else
        {
            Grid.SetRow(KpiTotalCard, 0);
            Grid.SetColumn(KpiTotalCard, 0);
            Grid.SetColumnSpan(KpiTotalCard, 1);

            Grid.SetRow(KpiCardsCard, 0);
            Grid.SetColumn(KpiCardsCard, 1);
            Grid.SetColumnSpan(KpiCardsCard, 1);

            Grid.SetRow(KpiTopTagCard, 0);
            Grid.SetColumn(KpiTopTagCard, 2);
            Grid.SetColumnSpan(KpiTopTagCard, 1);

            Grid.SetRow(KpiTopAuthorCard, 0);
            Grid.SetColumn(KpiTopAuthorCard, 3);
            Grid.SetColumnSpan(KpiTopAuthorCard, 1);
        }
    }

    private void RankingsGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < WideLayoutBreakpoint;
        if (narrow)
        {
            Grid.SetRow(TagsSectionCard, 0);
            Grid.SetColumn(TagsSectionCard, 0);
            Grid.SetColumnSpan(TagsSectionCard, 2);

            Grid.SetRow(AuthorsSectionCard, 1);
            Grid.SetColumn(AuthorsSectionCard, 0);
            Grid.SetColumnSpan(AuthorsSectionCard, 2);
        }
        else
        {
            Grid.SetRow(TagsSectionCard, 0);
            Grid.SetColumn(TagsSectionCard, 0);
            Grid.SetColumnSpan(TagsSectionCard, 1);

            Grid.SetRow(AuthorsSectionCard, 0);
            Grid.SetColumn(AuthorsSectionCard, 1);
            Grid.SetColumnSpan(AuthorsSectionCard, 1);
        }
    }
}
