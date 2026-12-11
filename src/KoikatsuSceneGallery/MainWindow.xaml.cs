using System.ComponentModel;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Pages;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery;

public sealed partial class MainWindow : Window
{
    /// <summary>The app's one window, for controls that open a section (the library's "More" menu).</summary>
    private ElementTheme _userTheme = ElementTheme.Default;
    private Action<string>? _onThemeChanged;
    private readonly IAppLogger _logger;
    private readonly SettingsViewModel _settings;
    private readonly LibraryRegistry _libraries;
    private readonly PluginService _pluginService;
    private readonly TagCloudService _tagCloud;
    private readonly AuthorsViewModel _authors;
    private readonly GalleryViewModel _gallery;
    private readonly LauncherService _launcher;
    private readonly PluginServicesReadiness _pluginServices;
    private bool _importHooked;

    internal static MainWindow? Instance { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;

        // The pane's settings entry is built by NavigationView itself; its text has to be
        // replaced once the template has run, which is what Loaded marks (MainWindow.Navigation.cs).
        NavView.Loaded += (_, _) => ApplySettingsItemText();

        _logger = App.Services.GetRequiredService<IAppLogger>();
        _settings = App.Services.GetRequiredService<SettingsViewModel>();
        _libraries = App.Services.GetRequiredService<LibraryRegistry>();
        _pluginService = App.Services.GetRequiredService<PluginService>();
        _tagCloud = App.Services.GetRequiredService<TagCloudService>();
        _authors = App.Services.GetRequiredService<AuthorsViewModel>();
        _gallery = App.Services.GetRequiredService<GalleryViewModel>();
        _launcher = App.Services.GetRequiredService<LauncherService>();
        _pluginServices = App.Services.GetRequiredService<PluginServicesReadiness>();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        UpdateTitleBarCaptionTheme();
        RootLayout.ActualThemeChanged += (_, _) => UpdateTitleBarCaptionTheme();
        // The frame is worked out again after a scale or resolution change (MainWindow.Frame.cs).
        InitializeFrameRefresh();
        AppWindow.SetIcon("Assets/AppIcon.ico");
        AppToast.Attach(ToastHost);
        BackNavigation.Attach(RootLayout, NavFrame);
        InitializePalette();
        InitializeWindowDrop();

        // Online import exists only once the plugins have loaded, which may be after
        // the window opens (startup performance phase 2): hooked up when it does.
        HookImportViewModel();
        _pluginServices.Ready += OnPluginServicesReady;

        InitializeActivity();

        var settings = _settings;
        _onThemeChanged = theme => DispatcherQueue.TryEnqueue(() => ApplyUserTheme(ParseElementTheme(theme)));
        settings.ThemeChanged += _onThemeChanged;
        ApplyUserTheme(ParseElementTheme(settings.SelectedTheme));

        // Play-first: the title bar no longer offers an origin switch. The user
        // browses everything and found a platform switch beside the rating
        // filter redundant (2026-11-18); the Authors and Tags pages keep their
        // own platform tabs, which appear under "all". This reuses the path
        // that already existed for "no platform plugin": browsing is pinned to
        // all, the switch is hidden, and the stored choice is left untouched
        // so it is not lost if the switch comes back.
        var installed = _tagCloud.InstalledProviderIds();
        var platforms = PlatformAvailability.Online(installed);
        settings.PlatformFilteringAvailable = false;
        _originSelectorAvailable = false;
        BuildOriginSelector(platforms);
        UpdateOriginSelectorLayout();

        SelectOriginItem(settings.EffectiveBrowseOrigin);
        ApplyBrowseOrigin(settings.EffectiveBrowseOrigin);
        PlatformAccent.Apply(settings.EffectiveBrowseOrigin, Content as FrameworkElement);
        ApplyNavVisibility();
        settings.NavItemVisibilityChanged += OnNavItemVisibilityChanged;
        // Simple mode hides whole entry groups by policy, not by the per-page
        // choice. Applied once now and again on every change, always through
        // SetNavItemVisibility: ApplyNavVisibility runs again on every tag-cloud
        // or origin change and would otherwise re-show the hidden entries.
        settings.SimpleModeChanged += enabled => DispatcherQueue.TryEnqueue(() => ApplySimpleMode(enabled));
        ApplySimpleMode(settings.SimpleModeEnabled);
        // Which platforms carry tags is a fact about the sidecars, so it takes a
        // scan to know. Start it now rather than on the first visit: until it
        // finishes the tag entry is offered for every platform, and a platform
        // that turns out to have none would otherwise keep offering an empty
        // page for the whole session.
        _tagCloud.CloudChanged += OnTagCloudChanged;
        WarmTagCloudWhenCardsArrive(_tagCloud);
        // The author tabs are built from the installed providers, but not until
        // the author scan runs, so the entry would otherwise stay hidden from
        // startup until something else happened to recompute visibility.
        _authors.ProviderTabs.CollectionChanged +=
            (_, _) => DispatcherQueue.TryEnqueue(ApplyNavVisibility);
        settings.BrowseOriginChanged += OnBrowseOriginChanged;
        BuildRatingFilterMenu();
        ApplyRatingFilter();
        settings.RatingFilterChanged += () => DispatcherQueue.TryEnqueue(ApplyRatingFilter);
        Closed += (_, _) =>
        {
            if (_onThemeChanged is not null)
                settings.ThemeChanged -= _onThemeChanged;
            _pluginServices.Ready -= OnPluginServicesReady;
            CleanupFrameRefresh();
            CleanupLauncherChrome();
            CleanupActivity();
            CleanupModUpdates();
        };

        HookModUpdates();
        NavigateToStartPage();
    }

    private void HookImportViewModel()
    {
        if (_importHooked || App.Services.GetService<ImportViewModel>() is not { } importViewModel) return;
        _importHooked = true;
        importViewModel.PropertyChanged += ImportViewModel_PropertyChanged;
        UpdateImportNavBadge();
    }

    /// <summary>
    /// The plugins have loaded and the services built on them are registered (or are
    /// known not to exist): the import entry and its badge follow, and a "needs a
    /// plugin" page shown for import in the meantime gives way to the real page.
    /// </summary>
    private void OnPluginServicesReady()
    {
        HookImportViewModel();
        ApplyNavVisibility();
        if (NavFrame.Content is FeatureUnavailablePage { Feature: "import" }
            && App.Services.GetService<ImportViewModel>() is not null)
        {
            NavigateToSection("import");
        }
    }

    private void ImportViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ViewModels.ImportViewModel.IsImporting)
            or nameof(ViewModels.ImportViewModel.Intake.IsAnalyzing)
            or nameof(ViewModels.ImportViewModel.AnalysisPendingCount)
            or nameof(ViewModels.ImportViewModel.Intake.AnalysisStatusText))
        {
            UpdateImportNavBadge();
        }
    }

    private void UpdateImportNavBadge()
    {
        if (App.Services.GetService<ImportViewModel>() is not { } viewModel)
            return;

        if (viewModel.IsImporting)
        {
            ImportNavItem.InfoBadge = CreateImportStatusBadge();
            ToolTipService.SetToolTip(ImportNavItem, UiText.Get("Nav_ImportBusy"));
            return;
        }

        if (viewModel.Intake.IsAnalyzing)
        {
            var pendingCount = viewModel.AnalysisPendingCount;
            ImportNavItem.InfoBadge = pendingCount > 0
                ? CreateImportStatusBadge(pendingCount)
                : CreateImportStatusBadge();
            ToolTipService.SetToolTip(ImportNavItem, UiText.Format("Nav_ImportAnalyzing", pendingCount));
            return;
        }

        ImportNavItem.InfoBadge = null;
        ToolTipService.SetToolTip(ImportNavItem, null);
    }

    private static InfoBadge CreateImportStatusBadge(int? value = null)
    {
        var badge = new InfoBadge
        {
            Style = (Style)Application.Current.Resources["AttentionIconInfoBadgeStyle"],
        };

        if (value is not null)
            badge.Value = value.Value;

        return badge;
    }

    private static ElementTheme ParseElementTheme(string? value) => value switch
    {
        "light" => ElementTheme.Light,
        "dark" => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    private void ApplyUserTheme(ElementTheme theme)
    {
        _userTheme = theme;
        if (!_launcherChrome)
        {
            RootLayout.RequestedTheme = _userTheme;
            UpdateTitleBarCaptionTheme();
        }
    }

    internal void UpdateTitleBarCaptionTheme()
    {
        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        if (RootLayout.ActualTheme == ElementTheme.Light)
        {
            titleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A);
            titleBar.ButtonHoverForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0x5C, 0x5C, 0x5C);
            titleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0x8A, 0x8A, 0x8A);
            titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(0x0A, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(0x14, 0x00, 0x00, 0x00);
        }
        else
        {
            titleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonHoverForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonPressedForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0xC8, 0xC8, 0xC8);
            titleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0x7A, 0x7A, 0x7A);
            titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF);
        }
    }

    private void TitleBar_PaneToggleRequested(TitleBar sender, object args)
    {
        NavView.IsPaneOpen = !NavView.IsPaneOpen;
    }

    private void TitleBar_BackRequested(TitleBar sender, object args)
    {
        if (NavFrame.CanGoBack)
            NavFrame.GoBack();
    }

    private void RootLayout_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateOriginSelectorLayout();

    /// <summary>
    /// Builds the tag cloud once the library has something in it.
    /// </summary>
    /// <remarks>
    /// Not at startup: the author folders it reads are derived from the paths
    /// of the cards in memory, and at that point nothing has been scanned, so
    /// it would find nothing and answer "no platform has tags" — hiding the
    /// page for the session.
    /// </remarks>
    private void WarmTagCloudWhenCardsArrive(TagCloudService tagCloud)
    {
        if (!tagCloud.HasAnyPlatform || tagCloud.Cloud is not null) return;

        // CardsReloaded, not the collection changing: the scan publishes in
        // batches, so the collection is non-empty long before it is complete.
        // Building then reads only the author folders of whatever arrived first
        // and records the platforms missing from that batch as having no tags.
        var scenes = _libraries.Get(LibraryKind.Scenes);
        void OnReloaded()
        {
            if (tagCloud.Cloud is not null) return;
            scenes.ViewModel.CardsReloaded -= OnReloaded;
            tagCloud.BuildAsync()
                .Observe(_logger, "MainWindow.WarmTagCloud");
        }

        if (!scenes.ViewModel.IsLoading && scenes.Cards.Count > 0) OnReloaded();
        else scenes.ViewModel.CardsReloaded += OnReloaded;
    }

    private void OnTagCloudChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        ApplyNavVisibility();
        LeaveHiddenPage();
    });
}
