using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ToggleButton = Microsoft.UI.Xaml.Controls.Primitives.ToggleButton;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Navigation;
using CommunityToolkit.WinUI.Controls;
using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Pages;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using KoikatsuSceneGallery.ViewModels;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery;

public sealed partial class MainWindow : Window
{
    private bool _suppressLibrarySelectionChanged;
    private bool _suppressOriginSelectionChanged;
    private bool _originSelectorAvailable;

    // The title and window buttons also need room beside the platform choices.
    private const double CompactOriginSelectorWidth = UiMetrics.WideLayoutWidth;

    /// <summary>The app's one window, for controls that open a section (the library's "More" menu).</summary>
    private ElementTheme _userTheme = ElementTheme.Default;
    private Action<string>? _onThemeChanged;
    private readonly SettingsViewModel _settings;

    internal static MainWindow? Instance { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;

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
        var pluginServices = App.Services.GetRequiredService<PluginServicesReadiness>();
        pluginServices.Ready += OnPluginServicesReady;

        InitializeActivity();

        var settings = App.Services.GetRequiredService<SettingsViewModel>();
        _settings = settings;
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
        var installed = App.Services.GetRequiredService<TagCloudService>().InstalledProviderIds();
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
        var tagCloud = App.Services.GetRequiredService<TagCloudService>();
        tagCloud.CloudChanged += OnTagCloudChanged;
        WarmTagCloudWhenCardsArrive(tagCloud);
        // The author tabs are built from the installed providers, but not until
        // the author scan runs, so the entry would otherwise stay hidden from
        // startup until something else happened to recompute visibility.
        App.Services.GetRequiredService<AuthorsViewModel>().ProviderTabs.CollectionChanged +=
            (_, _) => DispatcherQueue.TryEnqueue(ApplyNavVisibility);
        settings.BrowseOriginChanged += OnBrowseOriginChanged;
        BuildRatingFilterMenu();
        ApplyRatingFilter();
        settings.RatingFilterChanged += () => DispatcherQueue.TryEnqueue(ApplyRatingFilter);
        Closed += (_, _) =>
        {
            if (_onThemeChanged is not null)
                settings.ThemeChanged -= _onThemeChanged;
            pluginServices.Ready -= OnPluginServicesReady;
            CleanupFrameRefresh();
            CleanupLauncherChrome();
            CleanupActivity();
            CleanupModUpdates();
        };

        HookModUpdates();
        NavigateToStartPage();
    }

    private bool _importHooked;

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

    private void ApplyNavVisibility()
    {
        var vm = App.Services.GetRequiredService<SettingsViewModel>();
        SetNavItemVisibility("gallery", vm.ShowGalleryNav);
        SetNavItemVisibility("characters", vm.ShowCharactersNav);
        SetNavItemVisibility("coordinates", vm.ShowCoordinatesNav);

        // The two source-specific entries answer to the browse origin instead of
        // to HiddenNavItems, which only ever covers the four library entries —
        // so the two policies never contend for the same item.
        // Not AuthorInfoService.IsAvailable: the built-in local provider makes
        // that permanently true, and this page no longer shows local sources.
        // Both pages show one platform's data, so each is offered only while the
        // selected platform is one that has that data. Authors go by capability
        // — a plugin that resolves authors, whether or not any were found yet —
        // while tags exist only as sidecars on disk, so they go by what is
        // actually there.
        // Without the plugin at all, the entry stays and explains itself
        // instead (CardOriginNavPolicy.Authors).
        var capabilities = App.Services.GetRequiredService<PluginService>().Capabilities;
        var tagCloud = App.Services.GetRequiredService<TagCloudService>();
        var authors = App.Services.GetRequiredService<AuthorsViewModel>().ProvidersWithAuthors;
        _authorsEntry = CardOriginNavPolicy.Authors(
            vm.EffectiveBrowseOrigin,
            PlatformAvailability.HasAny(capabilities.All<IAuthorSource>().Select(provider => provider.ProviderId)),
            authors);
        _tagsEntry = CardOriginNavPolicy.Tags(
            vm.EffectiveBrowseOrigin, tagCloud.HasAnyPlatform, tagCloud.PlatformsOfferingTags);
        _importEntry = CardOriginNavPolicy.Import(App.Services.GetService<ImportViewModel>() is not null);
        // Authors is always in the pane (local sources are authors too: without
        // a platform plugin the entry opens them). Tags sit in the explore
        // section when the platform has any (or a plugin would bring them).
        SetNavItemVisibility("authors", true);
        SetNavItemVisibility("tags", _tagsEntry != NavEntryState.Hidden);
        UpdateExploreHeaderVisibility();
    }

    /// <summary>
    /// Hides the library's tab heading while a card is open large over the
    /// library (the loupe takes the whole content area); shown again after.
    /// </summary>
    internal void SetLibraryHeadingHidden(bool hidden)
    {
        if (!IsLibraryPage(NavFrame.CurrentSourcePageType)) return;
        LibrarySelectorBar.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Whether the tag page has something to show (the "More" menu and the palette offer it then).</summary>
    internal bool TagsOffered => _tagsEntry != NavEntryState.Hidden;

    private NavEntryState _authorsEntry = NavEntryState.Hidden;
    private NavEntryState _tagsEntry = NavEntryState.Hidden;
    private NavEntryState _importEntry = NavEntryState.Hidden;

    /// <summary>Applies simple mode to the pane and the explore header, and leaves any page it just hid.</summary>
    private void ApplySimpleMode(bool _)
    {
        ApplyNavVisibility();
        foreach (var tag in (string[])["home", "recommended", "discovery", "rating", "usage", "analytics", "import", "modupdates"])
            SetNavItemVisibility(tag, visible: true);
        UpdateExploreHeaderVisibility();
        LeaveHiddenPage();
    }

    private void UpdateExploreHeaderVisibility()
    {
        // NavigationViewItemHeader never collapses along with its children; set it directly.
        var anyExploreVisible =
            DiscoveryNavItem.Visibility == Visibility.Visible
            || TagsNavItem.Visibility == Visibility.Visible
            || RatingNavItem.Visibility == Visibility.Visible
            || UsageNavItem.Visibility == Visibility.Visible
            || AnalyticsNavItem.Visibility == Visibility.Visible;
        ExploreNavHeader.Visibility = anyExploreVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnNavItemVisibilityChanged(string tag, bool visible)
    {
        DispatcherQueue.TryEnqueue(() => SetNavItemVisibility(tag, visible));
    }

    private void SetNavItemVisibility(string tag, bool visible)
    {
        // Simple mode is the single exit point for the policy-hidden entries:
        // re-checking here keeps ApplyNavVisibility's later calls from showing
        // tags or authors again.
        if (_settings.IsSimpleModeHidden(tag))
            visible = false;

        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        switch (tag)
        {
            case "home":
                HomeNavItem.Visibility = visibility;
                break;
            case "recommended":
                RecommendedNavItem.Visibility = visibility;
                break;
            case "gallery":
                ScenesSelectorItem.Visibility = visibility;
                UpdateLibraryNavVisibility();
                break;
            case "characters":
                CharactersSelectorItem.Visibility = visibility;
                UpdateLibraryNavVisibility();
                break;
            case "coordinates":
                CoordinatesSelectorItem.Visibility = visibility;
                UpdateLibraryNavVisibility();
                break;
            case "authors":
                AuthorsNavItem.Visibility = visibility;
                break;
            case "tags":
                TagsNavItem.Visibility = visibility;
                break;
            case "discovery":
                DiscoveryNavItem.Visibility = visibility;
                break;
            case "rating":
                RatingNavItem.Visibility = visibility;
                break;
            case "usage":
                UsageNavItem.Visibility = visibility;
                break;
            case "analytics":
                AnalyticsNavItem.Visibility = visibility;
                break;
            case "import":
                ImportNavItem.Visibility = visibility;
                break;
            case "modupdates":
                ModUpdatesNavItem.Visibility = visibility;
                break;
        }
    }

    /// <summary>
    /// One item per installed platform, plus All and local.
    /// </summary>
    /// <remarks>
    /// Local is offered unconditionally: it is the built-in provider, its cards
    /// exist whether or not any plugin does, and it has a page of its own. The
    /// remote platforms come from the plugins actually loaded, so a platform
    /// whose plugin was removed stops being offered — the same rule the tag
    /// page follows.
    /// </remarks>
    private void BuildOriginSelector(IReadOnlyList<string> platforms)
    {
        _suppressOriginSelectionChanged = true;
        OriginSelectorBar.Items.Clear();
        OriginSelectorMenu.Items.Clear();
        AddOriginItem(CardOriginSelection.All, UiText.Get("Platform_All"), "OriginAllItem");
        foreach (var providerId in platforms)
        {
            AddOriginItem(
                CardOriginSelection.For(providerId),
                PlatformDisplayName.For(providerId),
                $"OriginItem_{providerId}");
        }
        AddOriginItem(
            CardOriginSelection.Local,
            PlatformDisplayName.For(LocalSourceIdentity.ProviderId),
            "OriginItem_local");
        _suppressOriginSelectionChanged = false;
    }

    private void AddOriginItem(CardOriginSelection selection, string label, string automationId)
    {
        var tag = selection.ToConfigValue();
        var segment = new SegmentedItem { Content = label, Tag = tag };
        AutomationProperties.SetAutomationId(segment, automationId);
        AutomationProperties.SetName(segment, label);
        OriginSelectorBar.Items.Add(segment);

        var option = new RadioMenuFlyoutItem
        {
            Text = label,
            Tag = tag,
            GroupName = "origin",
        };
        AutomationProperties.SetAutomationId(option, $"{automationId}Picker");
        AutomationProperties.SetName(option, label);
        option.Click += OriginSelectorPicker_Click;
        OriginSelectorMenu.Items.Add(option);
    }

    private void RootLayout_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateOriginSelectorLayout();

    private void UpdateOriginSelectorLayout()
    {
        if (OriginSelectorBar is null || OriginSelectorPicker is null) return;

        var compact = RootLayout.ActualWidth > 0
            && RootLayout.ActualWidth < CompactOriginSelectorWidth;
        OriginSelectorBar.Visibility = _originSelectorAvailable && !compact
            ? Visibility.Visible : Visibility.Collapsed;
        OriginSelectorPicker.Visibility = _originSelectorAvailable && compact
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateRatingFilterLayout();
    }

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
        var scenes = App.Services.GetRequiredService<LibraryRegistry>().Get(LibraryKind.Scenes);
        void OnReloaded()
        {
            if (tagCloud.Cloud is not null) return;
            scenes.ViewModel.CardsReloaded -= OnReloaded;
            tagCloud.BuildAsync()
                .Observe(App.Services.GetRequiredService<IAppLogger>(), "MainWindow.WarmTagCloud");
        }

        if (!scenes.ViewModel.IsLoading && scenes.Cards.Count > 0) OnReloaded();
        else scenes.ViewModel.CardsReloaded += OnReloaded;
    }

    private void OnTagCloudChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        ApplyNavVisibility();
        LeaveHiddenPage();
    });

    private void OnBrowseOriginChanged(CardOriginSelection origin)
    {
        var effective = App.Services.GetRequiredService<SettingsViewModel>().EffectiveBrowseOrigin;
        DispatcherQueue.TryEnqueue(() =>
        {
            SelectOriginItem(effective);
            ApplyBrowseOrigin(effective);
            PlatformAccent.Apply(effective, Content as FrameworkElement);
            ApplyNavVisibility();
            LeaveHiddenPage();
        });
    }

    // ------------------------------------------------------------ rating filter

    // Set while ApplyRatingFilter marks the stored set, so the Checked/Unchecked
    // events it causes are not read as the user's.
    private bool _syncingRatingToggles;

    private (ToggleButton Button, RatingSet Rating, string Label, FrameworkElement On, FrameworkElement Off)[] RatingToggles =>
    [
        (RatingToggleG, RatingSet.General, RatingLabels.General, RatingToggleGOn, RatingToggleGOff),
        (RatingToggleR18, RatingSet.R18, RatingLabels.R18, RatingToggleR18On, RatingToggleR18Off),
        (RatingToggleR18G, RatingSet.R18G, RatingLabels.R18G, RatingToggleR18GOn, RatingToggleR18GOff),
    ];

    /// <summary>
    /// The three rating toggles in the title bar: one badge per rating, on
    /// (coloured) or off (grey outline). Any non-empty combination is a choice.
    /// </summary>
    private void BuildRatingFilterMenu()
    {
        AutomationProperties.SetName(RatingFilterGroup, UiText.Get("TitleBar_RatingFilter"));
        foreach (var (button, _, _, _, _) in RatingToggles)
            // Its own tooltip object, so a refused click can open it.
            ToolTipService.SetToolTip(button, new ToolTip());
        ShapeRatingSegments();
    }

    /// <summary>
    /// Gives all three pills the frame's inside corner, so a lifted pill's
    /// fill follows the track instead of poking past its rounded ends. Read
    /// from the resource, so the square-corners setting squares them too.
    /// </summary>
    private void ShapeRatingSegments()
    {
        var frame = (CornerRadius)Application.Current.Resources["ControlCornerRadius"];
        var radius = new CornerRadius(Math.Max(0, frame.TopLeft - 2));
        foreach (var (button, _, _, _, _) in RatingToggles)
            button.CornerRadius = radius;
    }

    /// <summary>
    /// A toggle changed by click, keyboard (Space/Enter) or UI Automation's
    /// Toggle pattern; all three raise Checked/Unchecked. The last rating that
    /// is on cannot be turned off: the button is put back on at once and its
    /// tooltip ("\u81F3\u5C11\u8981\u986F\u793A\u4E00\u7A2E\u5206\u7D1A") is shown, which reads better than a button
    /// that looks disabled while it is the only one on and would no longer
    /// explain itself on hover.
    /// </summary>
    private void RatingToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingRatingToggles || sender is not ToggleButton { Tag: string tag } button) return;
        if (!Enum.TryParse<RatingSet>(tag, out var rating)) return;
        var settings = App.Services.GetRequiredService<SettingsViewModel>();
        if (button.IsChecked != true && RatingFilterRule.IsLast(settings.RatingFilter, rating))
        {
            _syncingRatingToggles = true;
            button.IsChecked = true;
            _syncingRatingToggles = false;
            if (ToolTipService.GetToolTip(button) is ToolTip tip)
            {
                tip.Content = UiText.Get("TitleBar_RatingLast");
                tip.IsOpen = true;
            }
            return;
        }
        settings.RatingFilter = RatingFilterRule.Toggle(settings.RatingFilter, rating);
        // Shown at once; ApplyRatingFilter follows through the settings event.
        PaintRatingToggle(button);
    }

    private void PaintRatingToggle(ToggleButton button)
    {
        foreach (var (b, _, _, on, off) in RatingToggles)
        {
            if (!ReferenceEquals(b, button)) continue;
            on.Visibility = b.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            off.Visibility = b.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>
    /// Shows the stored set on the three toggles (hidden while filtering is
    /// switched off in the settings) and pushes the filter that applies into
    /// the scene gallery, which every scene view reads.
    /// </summary>
    private void ApplyRatingFilter()
    {
        var settings = App.Services.GetRequiredService<SettingsViewModel>();
        UpdateRatingFilterLayout();
        var set = RatingFilterRule.Effective(enabled: true, settings.RatingFilter);
        _syncingRatingToggles = true;
        foreach (var (button, rating, label, _, _) in RatingToggles)
        {
            var on = (set & rating) != 0;
            button.IsChecked = on;
            PaintRatingToggle(button);
            var name = UiText.Format(on ? "TitleBar_RatingOn" : "TitleBar_RatingOff", label);
            AutomationProperties.SetName(button, name);
            var last = RatingFilterRule.IsLast(set, rating);
            // The only one on says why it will not turn off, to the eye and to a screen reader.
            AutomationProperties.SetHelpText(button, last ? UiText.Get("TitleBar_RatingLast") : "");
            if (ToolTipService.GetToolTip(button) is ToolTip tip)
            {
                tip.IsOpen = false;
                tip.Content = last ? $"{name}\n{UiText.Get("TitleBar_RatingLast")}" : name;
            }
        }
        _syncingRatingToggles = false;
        App.Services.GetRequiredService<GalleryViewModel>().RatingFilter = settings.EffectiveRatingFilter;
    }

    /// <summary>
    /// The segments, unless rating filtering is switched off in the settings. At
    /// about 150 px they need no narrow-window fallback.
    /// </summary>
    private void UpdateRatingFilterLayout()
    {
        if (RatingFilterFrame is null) return;
        var enabled = App.Services.GetRequiredService<SettingsViewModel>().RatingFilterEnabled;
        // The launcher has nothing to filter: the segments step aside there.
        RatingFilterFrame.Visibility = enabled && !_launcherChrome ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Pushes the mode into every gallery. Each view model already rebuilds its
    /// shuffle queue and re-filters when the value lands.
    /// </summary>
    private static void ApplyBrowseOrigin(CardOriginSelection origin)
    {
        foreach (var library in App.Services.GetRequiredService<LibraryRegistry>().All)
            library.ViewModel.OriginFilter = origin;
    }

    /// <summary>
    /// Leaves a page the switch just hid, so the user is never stranded on a
    /// page with no matching entry in the pane.
    /// </summary>
    private void LeaveHiddenPage()
    {
        var current = NavFrame?.CurrentSourcePageType;
        if (current == typeof(LauncherPage) && HomeNavItem.Visibility != Visibility.Visible)
        {
            NavigateToStartPage();
            return;
        }

        var stranded =
            ((current == typeof(HomePage) || current == typeof(ShelfPage)) && RecommendedNavItem.Visibility != Visibility.Visible)
            || ((current == typeof(AuthorsPage) || current == typeof(AuthorDetailPage)) && AuthorsNavItem.Visibility != Visibility.Visible)
            || (current == typeof(TagCloudPage) && TagsNavItem.Visibility != Visibility.Visible)
            || (current == typeof(RandomDiscoveryPage) && DiscoveryNavItem.Visibility != Visibility.Visible)
            || (current == typeof(CardRatingPage) && RatingNavItem.Visibility != Visibility.Visible)
            || (current == typeof(UsageHistoryPage) && UsageNavItem.Visibility != Visibility.Visible)
            || (current == typeof(UsageAnalyticsPage) && AnalyticsNavItem.Visibility != Visibility.Visible)
            || (current == typeof(ImportPage) && ImportNavItem.Visibility != Visibility.Visible)
            || (current == typeof(ModUpdatesPage) && ModUpdatesNavItem.Visibility != Visibility.Visible)
            || (NavFrame?.Content is FeatureUnavailablePage { Feature: "authors" } && AuthorsNavItem.Visibility != Visibility.Visible)
            || (NavFrame?.Content is FeatureUnavailablePage { Feature: "tags" } && TagsNavItem.Visibility != Visibility.Visible)
            || (NavFrame?.Content is FeatureUnavailablePage { Feature: "import" } && ImportNavItem.Visibility != Visibility.Visible);
        if (stranded) NavigateToSelectedLibraryPage();
    }

    private void NavigateToStartPage()
    {
        switch (_settings.SimpleModeStartPage)
        {
            case "home":
                if (NavFrame.CurrentSourcePageType != typeof(LauncherPage))
                    NavFrame.Navigate(typeof(LauncherPage));
                break;
            case "recommended":
                if (NavFrame.CurrentSourcePageType != typeof(HomePage))
                    NavFrame.Navigate(typeof(HomePage));
                break;
            default:
                NavigateToSelectedLibraryPage();
                break;
        }
    }

    internal void ShowLibraryFacet(
        LibraryFacetKind kind,
        AuthorKey? authorKey,
        string label,
        LibraryKind? preferredLibrary = null,
        IReadOnlySet<string>? cardPaths = null)
    {
        var targetKind = preferredLibrary ?? (
            ScenesSelectorItem.Visibility == Visibility.Visible ? LibraryKind.Scenes
            : CharactersSelectorItem.Visibility == Visibility.Visible ? LibraryKind.Characters
            : CoordinatesSelectorItem.Visibility == Visibility.Visible ? LibraryKind.Coordinates
            : LibraryKind.Scenes);

        var pageType = targetKind switch
        {
            LibraryKind.Characters => typeof(CharacterGalleryPage),
            LibraryKind.Coordinates => typeof(CoordinateGalleryPage),
            _ => typeof(GalleryPage),
        };

        if (NavFrame.CurrentSourcePageType != pageType)
            NavFrame.Navigate(pageType, null, new SuppressNavigationTransitionInfo());

        var key = authorKey is { } a ? $"{a.ProviderId}\u001F{a.Id}" : label;
        var filter = new LibraryFacetFilter(kind, key, label, authorKey, cardPaths);

        var browser = NavFrame.Content switch
        {
            GalleryPage g => g.BrowserControl,
            CharacterGalleryPage c => c.BrowserControl,
            CoordinateGalleryPage o => o.BrowserControl,
            _ => null,
        };

        if (browser is not null)
            browser.ApplyLibraryFacet(filter);
        else
            App.Services.GetRequiredService<LibraryRegistry>().Get(targetKind).ViewModel.FacetFilter = filter;
    }

    /// <summary>
    /// Highlights the stored platform, falling back to All when its plugin is
    /// no longer installed.
    /// </summary>
    /// <remarks>
    /// The fallback is display only. The stored value is left untouched so that
    /// reinstalling the plugin brings the user's own choice back, which is the
    /// same reason <see cref="SettingsViewModel.EffectiveBrowseOrigin"/> does
    /// not write either.
    /// </remarks>
    private void SelectOriginItem(CardOriginSelection origin)
    {
        _suppressOriginSelectionChanged = true;
        var wanted = origin.ToConfigValue();
        OriginSelectorBar.SelectedItem = OriginSelectorBar.Items
            .OfType<FrameworkElement>()
            .FirstOrDefault(item => item.Tag as string == wanted)
            ?? OriginSelectorBar.Items.OfType<FrameworkElement>().FirstOrDefault();
        var options = OriginSelectorMenu.Items.OfType<RadioMenuFlyoutItem>().ToArray();
        var picked = options.FirstOrDefault(item => item.Tag as string == wanted)
            ?? options.FirstOrDefault();
        foreach (var option in options)
            option.IsChecked = ReferenceEquals(option, picked);
        OriginSelectorPicker.Content = picked?.Text;
        if (picked is not null)
            AutomationProperties.SetName(OriginSelectorPicker,
                $"{UiText.Get("Origin_SelectorBar.AutomationProperties.Name")}: {picked.Text}");
        _suppressOriginSelectionChanged = false;
    }

    private void OriginSelectorBar_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressOriginSelectionChanged) return;
        if ((sender as Segmented)?.SelectedItem is not FrameworkElement { Tag: string tag }) return;
        App.Services.GetRequiredService<SettingsViewModel>().BrowseOrigin =
            CardOriginSelection.Parse(tag);
    }

    private void OriginSelectorPicker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioMenuFlyoutItem { Tag: string tag }) return;
        var settings = App.Services.GetRequiredService<SettingsViewModel>();
        settings.BrowseOrigin = CardOriginSelection.Parse(tag);
        SelectOriginItem(settings.EffectiveBrowseOrigin);
    }

    private void UpdateLibraryNavVisibility()
    {
        var visibleItems = new[]
        {
            ScenesSelectorItem,
            CharactersSelectorItem,
            CoordinatesSelectorItem,
        }.Where(item => item.Visibility == Visibility.Visible).ToList();

        LibraryNavItem.Visibility = visibleItems.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (LibrarySelectorBar.SelectedItem is SelectorBarItem selected
            && selected.Visibility == Visibility.Visible)
        {
            return;
        }

        var next = visibleItems.FirstOrDefault() ?? ScenesSelectorItem;
        _suppressLibrarySelectionChanged = true;
        LibrarySelectorBar.SelectedItem = next;
        _suppressLibrarySelectionChanged = false;

        if (NavFrame is not null
            && ReferenceEquals(NavView.SelectedItem, LibraryNavItem)
            && IsLibraryPage(NavFrame.CurrentSourcePageType))
        {
            NavigateToSelectedLibraryPage(replaceCurrentLibraryPage: true);
        }
    }

    private void LibrarySelectorBar_SelectionChanged(
        SelectorBar sender,
        SelectorBarSelectionChangedEventArgs args)
    {
        if (_suppressLibrarySelectionChanged
            || NavFrame is null
            || !ReferenceEquals(NavView.SelectedItem, LibraryNavItem))
        {
            return;
        }

        NavigateToSelectedLibraryPage(replaceCurrentLibraryPage: true);
    }

    private void NavigateToSelectedLibraryPage(bool replaceCurrentLibraryPage = false)
    {
        var pageType = LibrarySelectorBar.SelectedItem switch
        {
            var item when item == CharactersSelectorItem => typeof(CharacterGalleryPage),
            var item when item == CoordinatesSelectorItem => typeof(CoordinateGalleryPage),
            _ => typeof(GalleryPage),
        };

        var previousPageType = NavFrame.CurrentSourcePageType;
        if (previousPageType == pageType)
            return;

        if (!NavFrame.Navigate(pageType, null, new SuppressNavigationTransitionInfo()))
            return;

        if (replaceCurrentLibraryPage
            && IsLibraryPage(previousPageType)
            && NavFrame.BackStack.Count > 0)
        {
            NavFrame.BackStack.RemoveAt(NavFrame.BackStack.Count - 1);
        }
    }

    /// <summary>
    /// True while the page being navigated to replaces another of the
    /// library's tabs (scenes, characters, coordinates): then only the grid
    /// moves, under a heading that stays put. Coming from anywhere else, the
    /// whole library arrives like any page. Read by LibraryBrowser.Activate.
    /// </summary>
    internal bool ArrivingFromLibraryTab { get; private set; }

    /// <summary>How many tabs along the library moved (negative to the left): which side the new tab comes in from.</summary>
    internal int LibraryTabStep { get; private set; }

    private void NavFrame_Navigating(object sender, NavigatingCancelEventArgs e)
    {
        ArrivingFromLibraryTab = IsLibraryPage(NavFrame.CurrentSourcePageType) && IsLibraryPage(e.SourcePageType);
        LibraryTabStep = ArrivingFromLibraryTab ? LibraryTabIndex(e.SourcePageType) - LibraryTabIndex(NavFrame.CurrentSourcePageType) : 0;
    }

    private static int LibraryTabIndex(Type? pageType)
        => pageType == typeof(CharacterGalleryPage) ? 1 : pageType == typeof(CoordinateGalleryPage) ? 2 : 0;

    private void NavFrame_Navigated(object sender, NavigationEventArgs e)
    {
        ShowLauncherChrome(e.Content as LauncherPage);

        // Every page arrives the same way (CardMotion.Entrance). The home page
        // arrives panel by panel itself (CardMotion.EnterStaggered); a library
        // tab replacing another moves only its grid (LibraryBrowser.Activate).
        // The launcher brings its parts in one by one itself (LauncherPage.PlayEntrance).
        if (e.SourcePageType != typeof(HomePage) && e.SourcePageType != typeof(LauncherPage)
            && !(IsLibraryPage(e.SourcePageType) && ArrivingFromLibraryTab)
            && e.Content is UIElement page)
        {
            CardMotion.Entrance(page);
            // The library's tab heading lives here, over the frame: it arrives with its page.
            if (IsLibraryPage(e.SourcePageType)) CardMotion.Entrance(LibrarySelectorBar);
        }

        if (e.SourcePageType == typeof(SettingsPage))
            NavView.SelectedItem = NavView.SettingsItem;
        else if (e.SourcePageType == typeof(LauncherPage))
            NavView.SelectedItem = HomeNavItem;
        // A recommended page panel's "see all" belongs to the recommended page.
        else if (e.SourcePageType == typeof(HomePage) || e.SourcePageType == typeof(ShelfPage))
            NavView.SelectedItem = RecommendedNavItem;
        else if (e.SourcePageType == typeof(FeatureUnavailablePage))
            NavView.SelectedItem = e.Parameter switch
            {
                "authors" => AuthorsNavItem,
                "tags" => TagsNavItem,
                _ => ImportNavItem,
            };
        else if (e.SourcePageType == typeof(AuthorsPage))
            NavView.SelectedItem = AuthorsNavItem;
        else if (e.SourcePageType == typeof(ImportPage))
            NavView.SelectedItem = ImportNavItem;
        // The explore section's pages select their own entry.
        else if (e.SourcePageType == typeof(RandomDiscoveryPage))
            NavView.SelectedItem = DiscoveryNavItem;
        // The tag cloud hosts a scoped browser that navigates on to a detail
        // page, so coming back has to reselect this entry.
        else if (e.SourcePageType == typeof(TagCloudPage))
            NavView.SelectedItem = TagsNavItem;
        else if (e.SourcePageType == typeof(UsageHistoryPage))
            NavView.SelectedItem = UsageNavItem;
        else if (e.SourcePageType == typeof(UsageAnalyticsPage))
            NavView.SelectedItem = AnalyticsNavItem;
        else if (e.SourcePageType == typeof(CardRatingPage))
            NavView.SelectedItem = RatingNavItem;
        else if (e.SourcePageType == typeof(ModUpdatesPage))
            NavView.SelectedItem = ModUpdatesNavItem;
        var isLibraryPage = IsLibraryPage(e.SourcePageType);
        LibrarySelectorBar.Visibility = isLibraryPage
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!isLibraryPage)
            return;

        var selectedItem = e.SourcePageType switch
        {
            var type when type == typeof(CharacterGalleryPage) => CharactersSelectorItem,
            var type when type == typeof(CoordinateGalleryPage) => CoordinatesSelectorItem,
            _ => ScenesSelectorItem,
        };

        if (LibrarySelectorBar.SelectedItem != selectedItem)
        {
            _suppressLibrarySelectionChanged = true;
            LibrarySelectorBar.SelectedItem = selectedItem;
            _suppressLibrarySelectionChanged = false;
        }

        NavView.SelectedItem = LibraryNavItem;
    }

    private static bool IsLibraryPage(Type? pageType) =>
        pageType == typeof(GalleryPage)
        || pageType == typeof(CharacterGalleryPage)
        || pageType == typeof(CoordinateGalleryPage);

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        // Not unconditional: a page that navigates to settings itself (the
        // filter link, the plugin page's button) selects this entry afterwards,
        // and navigating again here would drop the parameter it was opened with.
        if (args.IsSettingsSelected)
        {
            if (NavFrame.CurrentSourcePageType != typeof(SettingsPage))
                NavFrame.Navigate(typeof(SettingsPage));
        }
        else if (args.SelectedItem is NavigationViewItem item)
            NavigateToNavItem(item);
    }

    /// <summary>
    /// Handles clicking the entry that is already selected.
    /// </summary>
    /// <remarks>
    /// <see cref="NavigationView.SelectionChanged"/> does not fire when the
    /// invoked entry is the selected one, and opening a card's details leaves
    /// the pane still highlighting the section it came from. Clicking that
    /// highlighted entry to get back therefore did nothing at all.
    ///
    /// Deliberately limited to that case: an ordinary click on another entry
    /// raises both events, and acting on both would navigate twice and leave a
    /// duplicate on the back stack.
    /// </remarks>
    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            if (NavFrame.CurrentSourcePageType != typeof(SettingsPage))
                NavFrame.Navigate(typeof(SettingsPage));
            return;
        }

        if (args.InvokedItemContainer is NavigationViewItem item
            && ReferenceEquals(sender.SelectedItem, item))
        {
            NavigateToNavItem(item);
        }
    }

    private void ShowFeatureUnavailable(string feature)
    {
        if (NavFrame.Content is FeatureUnavailablePage { Feature: var shown } && shown == feature) return;
        NavFrame.Navigate(typeof(FeatureUnavailablePage), feature);
    }

    private void NavigateToNavItem(NavigationViewItem item) => NavigateToSection(item.Tag as string ?? "");

    /// <summary>
    /// Opens a section by its pane tag, whether or not it has a pane entry (the
    /// pages wave 16 took out of the pane are opened from menus and the palette).
    /// </summary>
    internal void NavigateToSection(string tag)
    {
        // Simple mode: the pages are hidden by policy, and every entry point
        // (the title bar's recording button, the home stats, the palette) funnels
        // through here, so one guard covers them all.
        if (_settings.IsSimpleModeHidden(tag))
            return;

        switch (tag)
        {
            case "home":
                if (NavFrame.CurrentSourcePageType != typeof(LauncherPage))
                    NavFrame.Navigate(typeof(LauncherPage));
                break;
            // The former home page: the launcher took its place (2026-12-01).
            case "recommended":
                if (NavFrame.CurrentSourcePageType != typeof(HomePage))
                    NavFrame.Navigate(typeof(HomePage));
                break;
            case "discovery":
                if (NavFrame.CurrentSourcePageType != typeof(RandomDiscoveryPage))
                    NavFrame.Navigate(typeof(RandomDiscoveryPage));
                break;
            case "rating":
                if (NavFrame.CurrentSourcePageType != typeof(CardRatingPage))
                    NavFrame.Navigate(typeof(CardRatingPage));
                break;
            case "library":
                NavigateToSelectedLibraryPage();
                break;
            case "authors":
                if (NavFrame.CurrentSourcePageType != typeof(AuthorsPage))
                    NavFrame.Navigate(typeof(AuthorsPage));
                break;
            case "tags" when _tagsEntry == NavEntryState.NeedsPlugin:
            case "import" when _importEntry == NavEntryState.NeedsPlugin:
                ShowFeatureUnavailable(tag);
                break;
            case "localsources":
                if (NavFrame.Content is AuthorsPage localPage)
                    localPage.SelectProvider(LocalSourceIdentity.ProviderId);
                else
                    NavFrame.Navigate(typeof(AuthorsPage), LocalSourceIdentity.ProviderId);
                break;
            case "usage":
                if (NavFrame.CurrentSourcePageType != typeof(UsageHistoryPage))
                    NavFrame.Navigate(typeof(UsageHistoryPage));
                break;
            case "analytics":
                if (NavFrame.CurrentSourcePageType != typeof(UsageAnalyticsPage))
                    NavFrame.Navigate(typeof(UsageAnalyticsPage));
                break;
            case "tags":
                if (NavFrame.CurrentSourcePageType != typeof(TagCloudPage))
                    NavFrame.Navigate(typeof(TagCloudPage));
                break;
            case "modupdates":
                if (NavFrame.CurrentSourcePageType != typeof(ModUpdatesPage))
                    NavFrame.Navigate(typeof(ModUpdatesPage));
                break;
            case "import" when App.Services.GetService<ImportViewModel>() is not null:
                if (NavFrame.CurrentSourcePageType != typeof(ImportPage))
                    NavFrame.Navigate(typeof(ImportPage));
                break;
        }
    }
}
