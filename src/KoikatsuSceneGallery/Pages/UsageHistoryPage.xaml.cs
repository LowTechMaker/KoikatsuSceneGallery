using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace KoikatsuSceneGallery.Pages;

public sealed partial class UsageHistoryPage : Page
{
    private readonly UsageRecordService _records;
    private readonly LibraryRegistry _libraries;
    private readonly GalleryViewModel _gallery;
    private readonly IDialogService _dialogs;
    private readonly IAppLogger _logger;
    private readonly UsageHistoryViewModel _viewModel;

    private readonly KeyedLazyPool<LibraryKind, LibraryBrowser> _browsers = new();
    private LibraryBrowser? _activeBrowser;
    private LibraryKind _selectedKind = LibraryKind.Scenes;
    private bool _isGridMode = true;
    private bool _syncingKind;
    private bool _isNavigatedTo;
    private bool _initialized;

    public UsageHistoryPage()
    {
        _records = App.Services.GetRequiredService<UsageRecordService>();
        _libraries = App.Services.GetRequiredService<LibraryRegistry>();
        _gallery = App.Services.GetRequiredService<GalleryViewModel>();
        _dialogs = App.Services.GetRequiredService<IDialogService>();
        _logger = App.Services.GetRequiredService<IAppLogger>();
        _viewModel = new(
            _records,
            App.Services.GetRequiredService<CardStateService>(),
            _libraries);
        InitializeComponent();
        _initialized = true;
        NavigationCacheMode = NavigationCacheMode.Required;
        HistoryList.ItemsSource = _viewModel.FilteredRows;
    }

    private IReadOnlyList<CardBase> ScopeFor(LibraryKind kind) => kind switch
    {
        LibraryKind.Scenes => _viewModel.SceneCards,
        LibraryKind.Characters => _viewModel.CharacterCards,
        LibraryKind.Coordinates => _viewModel.CoordinateCards,
        _ => [],
    };

    private LibraryBrowser GetOrCreateBrowser(LibraryKind kind)
    {
        return _browsers.GetOrCreate(kind, targetKind =>
        {
            var browser = new LibraryBrowser
            {
                Visibility = Visibility.Collapsed,
                ShowKindHeading = false,
            };
            browser.Initialize(targetKind, ScopeFor(targetKind), UiText.Get("Usage_Header.Title"));
            browser.SetLastUsedOrder(_viewModel.LastUsedByPath, selectAsDefault: true);
            BrowserHost.Children.Add(browser);
            return browser;
        });
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _isNavigatedTo = true;
        _records.Recorded += OnRecorded;
        foreach (var library in _libraries.All)
        {
            library.CardsChanged += OnLibraryCardsChanged;
            if (library.Cards.Count == 0)
                UiEventGuard.Run(_logger, "Usage.LoadLibrary", () => library.LoadAsync());
        }
        _gallery.ActivateThumbnailRequests();
        Reload();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _isNavigatedTo = false;
        _records.Recorded -= OnRecorded;
        foreach (var library in _libraries.All)
            library.CardsChanged -= OnLibraryCardsChanged;
        _activeBrowser?.Deactivate();
        _activeBrowser = null;
        base.OnNavigatedFrom(e);
    }

    private void OnRecorded() => DispatcherQueue.TryEnqueue(() =>
    {
        if (_isNavigatedTo) Reload();
    });

    private void OnLibraryCardsChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_isNavigatedTo) Reload();
    });

    private void Reload() => UiEventGuard.Run(_logger, "Usage.Load", async () =>
    {
        await _viewModel.LoadAsync();
        SyncScopesToBrowsers();
        UpdateChrome();
    });

    private void SyncScopesToBrowsers()
    {
        foreach (var (kind, browser) in _browsers.CreatedEntries)
            browser.UpdateScope(ScopeFor(kind), _viewModel.LastUsedByPath);
    }

    private void UpdateChrome()
    {
        var empty = _viewModel.IsEmpty;
        EmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        Header.Subtitle = empty
            ? UiText.Format("Usage_Count", 0)
            : UiText.Format("Usage_SubtitleSummary", _viewModel.LiveCardCount, _viewModel.Rows.Count);
        ExportButton.IsEnabled = _viewModel.HasAnyOrigin;
        ClearButton.IsEnabled = !empty;

        GridViewContainer.Visibility = !empty && _isGridMode ? Visibility.Visible : Visibility.Collapsed;
        TimelineViewContainer.Visibility = !empty && !_isGridMode ? Visibility.Visible : Visibility.Collapsed;
        GridUnavailablePanel.Visibility = !empty && _isGridMode && _viewModel.LiveCardCount == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateKindTabs();
        SyncActiveBrowser();
    }

    private void UpdateKindTabs()
    {
        var kinds = new (LibraryKind Kind, SelectorBarItem Item, string LabelKey, int Count)[]
        {
            (LibraryKind.Scenes, ScenesKindItem, "Library_Scenes.Text", _viewModel.SceneCards.Count),
            (LibraryKind.Characters, CharactersKindItem, "Library_Characters.Text", _viewModel.CharacterCards.Count),
            (LibraryKind.Coordinates, CoordinatesKindItem, "Library_Coordinates.Text", _viewModel.CoordinateCards.Count),
        };

        var nonEmptyCount = 0;
        LibraryKind? firstNonEmpty = null;
        var selectedStillHasCards = false;

        foreach (var (kind, item, labelKey, count) in kinds)
        {
            item.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            item.Text = UiText.Format("Usage_KindTabFormat", UiText.Get(labelKey), count);
            if (count > 0)
            {
                nonEmptyCount++;
                firstNonEmpty ??= kind;
                if (kind == _selectedKind) selectedStillHasCards = true;
            }
        }

        if (!selectedStillHasCards && firstNonEmpty is { } fallback)
            _selectedKind = fallback;

        KindSelectorBar.Visibility = nonEmptyCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        _syncingKind = true;
        try
        {
            KindSelectorBar.SelectedItem = _selectedKind switch
            {
                LibraryKind.Characters => CharactersKindItem,
                LibraryKind.Coordinates => CoordinatesKindItem,
                _ => ScenesKindItem,
            };
        }
        finally
        {
            _syncingKind = false;
        }
    }

    private void SyncActiveBrowser()
    {
        LibraryKind? targetKind = _isNavigatedTo && !_viewModel.IsEmpty && _isGridMode && ScopeFor(_selectedKind).Count > 0
            ? _selectedKind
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

    private void ViewMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || ViewModeSwitcher?.SelectedItem is not FrameworkElement { Tag: string mode }) return;
        _isGridMode = mode == "grid";
        UpdateChrome();
    }

    private void KindSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_initialized || _syncingKind || sender.SelectedItem?.Tag is not string tag) return;
        if (!Enum.TryParse<LibraryKind>(tag, out var kind)) return;
        _selectedKind = kind;
        SyncActiveBrowser();
    }

    private void OnlyWithOrigin_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initialized) return;
        _viewModel.OnlyWithOrigin = OnlyWithOriginCheck.IsChecked == true;
    }

    /// <summary>Opens the page the card came from. Local cards never have one.</summary>
    private void Row_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not UsageHistoryRow row || row.Record.OriginUrl is not { } url) return;
        UiEventGuard.Run(_logger, "Usage.OpenOrigin",
            async () => await Windows.System.Launcher.LaunchUriAsync(new Uri(url)));
    }

    /// <summary>
    /// Exports entries that have a derivable origin URL through the clipboard.
    /// </summary>
    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.HasAnyOrigin) return;
        DetailNavigationHelper.CopyText(
            _viewModel.ToPlainText(), UiText.Format("Usage_Copied", _viewModel.OriginCount));
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => UiEventGuard.Run(
        _logger, "Usage.Clear", async () =>
        {
            var confirm = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = UiText.Get("Usage_ClearConfirmTitle"),
                Content = UiText.Get("Usage_ClearConfirmBody"),
                PrimaryButtonText = UiText.Get("Usage_ClearConfirmYes"),
                CloseButtonText = UiText.Get("Usage_ClearConfirmNo"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await _dialogs.ShowAsync(confirm, "Usage.ClearConfirm") != ContentDialogResult.Primary) return;
            await _viewModel.ClearAsync();
            SyncScopesToBrowsers();
            UpdateChrome();
            AppToast.Show(UiText.Get("Usage_Cleared"), InfoBarSeverity.Success);
        });
}
