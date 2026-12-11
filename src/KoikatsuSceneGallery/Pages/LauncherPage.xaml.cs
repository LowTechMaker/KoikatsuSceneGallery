using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;

namespace KoikatsuSceneGallery.Pages;

/// <summary>
/// The launcher: starts the active game install (one per plugin branch), switches
/// between installs, opens its folders and edits its display and BepInEx settings.
/// The recommended cards sit where a launcher keeps its news.
/// </summary>
/// <remarks>
/// State, visual path resolution, health check orchestration and disk I/O live in
/// <see cref="LauncherViewModel"/> and <see cref="LauncherService"/>; this page
/// handles layout, parallax motion, dialogs and navigation only.
/// </remarks>
public sealed partial class LauncherPage : Page
{
    private readonly LauncherViewModel _viewModel = App.Services.GetRequiredService<LauncherViewModel>();
    private readonly HomeViewModel _home = App.Services.GetRequiredService<HomeViewModel>();
    private readonly CardStateService _states = App.Services.GetRequiredService<CardStateService>();
    private readonly GalleryViewModel _gallery = App.Services.GetRequiredService<GalleryViewModel>();
    private readonly ThumbnailBitmapCache _bitmapCache = App.Services.GetRequiredService<ThumbnailBitmapCache>();
    private readonly IAppLogger _logger = App.Services.GetRequiredService<IAppLogger>();
    private readonly IDialogService _dialogs = App.Services.GetRequiredService<IDialogService>();
    private readonly HomeFeatured _featured;
    private readonly CardLoupe _loupe = new();
    private System.Numerics.Vector2 _depthTarget;
    private System.Numerics.Vector2 _depthNow;
    private bool _depthTicking;
    private TimeSpan? _depthLastFrame;
    /// <summary>Between OnNavigatedTo and OnNavigatedFrom; queued work checks it before touching the page.</summary>
    private bool _onPage;
    private bool _refreshQueued;

    public LauncherPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;

        _featured = new HomeFeatured(_home, compact: true);
        _featured.CardInvoked += OpenInLoupe;
        NewsStack.Children.Add(_featured);

        // The loupe was made for an opaque gallery page; here the art would show
        // through it (user report), so the art and the character, both in the
        // backdrop layer, dim behind it (LoupeDim, the whole window, no edges).
        var fade = TimeSpan.FromMilliseconds(200);
        LoupeDim.OpacityTransition = new ScalarTransition { Duration = fade };
        PageRoot.Children.Add(_loupe);
        _loupe.TileBounds = TileBounds;
        _loupe.Closing += () => ShowLauncher(true);
        _loupe.Closed += _ => { ShowLauncher(true); _featured.Resume(); };
        PageRoot.PreviewKeyDown += (_, e) =>
        {
            if (_loupe.IsOpen && _loupe.HandleKey(e.Key)) e.Handled = true;
        };

        LowIntegrityBar.IsOpen = _viewModel.RunsAtLowIntegrity;

        PageRoot.SizeChanged += (_, _) => FitToWindow();
        // The backdrop is lent to the window, so it has its own size.
        BackdropLayer.SizeChanged += (_, _) => ScheduleSceneWallLayout();
        PageRoot.PointerMoved += (_, e) =>
        {
            var point = e.GetCurrentPoint(PageRoot).Position;
            Parallax(point.X / Math.Max(1, PageRoot.ActualWidth) * 2 - 1, point.Y / Math.Max(1, PageRoot.ActualHeight) * 2 - 1);
        };
        PageRoot.PointerExited += (_, _) => Parallax(0, 0);
    }

    // ------------------------------------------------------------ size and depth

    /// <summary>The logo and the character grow and shrink with the window (user request).</summary>
    private void FitToWindow()
    {
        var height = PageRoot.ActualHeight;
        var width = PageRoot.ActualWidth;
        if (height <= 0) return;
        GameLogo.Height = Math.Clamp(height * 0.28, 140, 340);
        // On the bottom edge, nearly as tall as the page, a little in from the right
        // so the start button stays clear of her.
        CharaImage.Height = height * 0.94 + CharaSink;
        CharaHost.Margin = new Thickness(0, 0, Math.Max(width * 0.1, 260), 0);
        PlaceDepth();
    }

    /// <summary>
    /// An iOS-style depth effect: the character moves against the pointer and the
    /// background a little less the other way, so the two layers seem apart.
    /// <paramref name="x"/> and <paramref name="y"/> run from -1 to 1 across the
    /// page; (0, 0) settles both back. The pointer only sets where the layers are
    /// heading; <see cref="DepthFrame"/> glides them there once per frame, so a
    /// stream of pointer moves reads as one smooth motion (restarting an eased
    /// animation on every move stuttered: user report).
    /// </summary>
    private void Parallax(double x, double y)
    {
        // Nothing follows the pointer during a launch or while the game runs.
        if (!CardMotion.AnimationsEnabled || _stage.Phase != LauncherStagePhase.Idle) return;
        _depthTarget = new System.Numerics.Vector2((float)x, (float)y);
        if (_depthTicking) return;
        _depthTicking = true;
        _depthLastFrame = null;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += DepthFrame;
    }

    private void StopDepth()
    {
        if (!_depthTicking) return;
        _depthTicking = false;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= DepthFrame;
    }

    /// <summary>How long the layers take to close most of the gap (a time constant, seconds).</summary>
    private const double DepthLag = 0.12;

    private void DepthFrame(object? sender, object e)
    {
        var now = (e as Microsoft.UI.Xaml.Media.RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
        var dt = _depthLastFrame is { } last ? Math.Clamp((now - last).TotalSeconds, 0, 0.05) : 1.0 / 60;
        _depthLastFrame = now;
        // Frame-rate independent easing: the same feel at 60 Hz and 144 Hz.
        var step = (float)(1 - Math.Exp(-dt / DepthLag));
        var gap = _depthTarget - _depthNow;
        if (gap.LengthSquared() < 1e-6f)
        {
            _depthNow = _depthTarget;
            StopDepth();
        }
        else
        {
            _depthNow += gap * step;
        }
        PlaceDepth();
    }

    /// <summary>How far the character can rise with the pointer (pixels).</summary>
    private const float CharaRise = 10;

    /// <summary>
    /// The character always stands this far below the window's edge, more than
    /// she ever rises, so her cut-off bottom never lifts into view (user report:
    /// a gap opened under her and broke the effect).
    /// </summary>
    private const float CharaSink = CharaRise + 4;

    private void PlaceDepth()
    {
        PlaceLayer(CharaImage, new System.Numerics.Vector3(-_depthNow.X * 22, CharaSink - _depthNow.Y * CharaRise, 0), 1f);
        PlaceLayer(BackgroundImage, new System.Numerics.Vector3(_depthNow.X * 10, _depthNow.Y * 6, 0), 1.04f);
        PlaceLayer(SceneWallHost, new System.Numerics.Vector3(_depthNow.X * 10, _depthNow.Y * 6, 0), 1.04f);
    }

    private static void PlaceLayer(UIElement element, System.Numerics.Vector3 offset, float scale)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (element is FrameworkElement { ActualWidth: > 0 } framed)
        {
            // Scaled about its centre (the background, so moving it shows no edge).
            visual.CenterPoint = new System.Numerics.Vector3((float)framed.ActualWidth / 2, (float)framed.ActualHeight / 2, 0);
            visual.Scale = new System.Numerics.Vector3(scale, scale, 1);
        }
        visual.Properties.InsertVector3("Translation", offset);
    }

    /// <summary>Everything arrives in turn: the logo, the panel, the character, the start button.</summary>
    private void PlayEntrance()
    {
        CardMotion.Entrance(InstallSwitcher, -12, TimeSpan.Zero);
        CardMotion.Entrance(NewsPanel, 24, TimeSpan.FromMilliseconds(80));
        CardMotion.Entrance(CharaHost, 40, TimeSpan.FromMilliseconds(140));
        CardMotion.Entrance(StartArea, 24, TimeSpan.FromMilliseconds(200));
    }

    /// <summary>
    /// The page comes up in layers that never wait on each other (performance phase 1):
    /// the controls from the state already in memory at once; then, each on its own,
    /// what the active install's folder says (folders, character, background, which
    /// the view model sets property by property and <see cref="OnViewModelChanged"/>
    /// applies as each arrives), the quick health check, and the recommended cards
    /// (card states and the deal), which used to hold up all the rest.
    /// </summary>
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _onPage = true;
        _viewModel.StateChanged += OnLauncherChanged;
        _viewModel.PropertyChanged += OnViewModelChanged;
        _gallery.CardsReloaded += RefreshRecommended;
        _gallery.CachedCardsShown += RefreshRecommended;
        _featured.Resume();
        _viewModel.ResetVisitCache();
        ShowImmediateChrome();
        FitToWindow();
        PlayEntrance();
        // What the view model already holds (the page is cached between visits).
        ApplyChara();
        ApplyBackground();
        // The game may have started or ended while the page was away.
        if (_viewModel.IsLoaded) SyncStageWithGame();
        // Still running from before: the recommended cards keep resting, and what the
        // entrance just faded in (panel, character) goes back out.
        if (_stage.Phase == LauncherStagePhase.GameRunningHidden)
        {
            _featured.Suspend();
            SetFrontOpacity(0, buttons: 1);
        }
        PrepareSceneWallVisit();
        ApplySceneWall();

        _gallery.ActivateThumbnailRequests();
        if (_gallery.Cards.Count == 0) _gallery.LoadCardsCommand.ExecuteAsync(null).Observe(_logger, "Launcher.LoadCards");
        RequestRefresh();
        UiEventGuard.Run(_logger, "Launcher.Recommended", LoadRecommendedAsync);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _onPage = false;
        _loupe.Close(animate: false);
        _featured.Suspend();
        StopDepth();
        StopLaunchTransition();
        StopSceneWall();
        _viewModel.CancelHealthCheck();
        _viewModel.StateChanged -= OnLauncherChanged;
        _viewModel.PropertyChanged -= OnViewModelChanged;
        _gallery.CardsReloaded -= RefreshRecommended;
        _gallery.CachedCardsShown -= RefreshRecommended;
        base.OnNavigatedFrom(e);
    }

    /// <summary>The recommended panel's layer: the card states, then the deal.</summary>
    private async Task LoadRecommendedAsync()
    {
        await _states.EnsureLoadedAsync();
        if (!_onPage) return;
        _home.Refresh();
    }

    /// <summary>
    /// The background layers, taken out of the page so MainWindow can lay them
    /// under the title bar and the pane as well (CakePlease's launcher layout).
    /// </summary>
    internal FrameworkElement TakeBackdrop()
    {
        // Out of the page explicitly: during the first navigation (inside
        // MainWindow's constructor) Parent can read null while the element is
        // still in PageRoot, and adding it elsewhere then fails (0x800F1000).
        PageRoot.Children.Remove(BackdropLayer);
        return BackdropLayer;
    }

    /// <summary>Puts the background back into the page, when the window could not take it.</summary>
    internal void ReturnBackdrop()
    {
        if (!PageRoot.Children.Contains(BackdropLayer)) PageRoot.Children.Insert(0, BackdropLayer);
    }

    /// <summary>
    /// Any change to the launcher (loaded, install switched, game started...). Several in
    /// a row, or one arriving with the page's own first refresh, make one refresh.
    /// </summary>
    private void OnLauncherChanged() => RequestRefresh();

    private void RequestRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        if (!DispatcherQueue.TryEnqueue(RunRefresh)) _refreshQueued = false;
    }

    private void RunRefresh()
    {
        _refreshQueued = false;
        if (!_onPage) return;
        ShowImmediateChrome();
        // Until the installs are read there is nothing to look up; the load's own
        // change brings the page back here.
        if (!_viewModel.IsLoaded) return;
        // A game this app started came up or ended: the wall goes down or comes back.
        SyncStageWithGame();
        UiEventGuard.Run(_logger, "Launcher.RefreshActive", () => _viewModel.RefreshActiveAsync(SceneCardPaths()));
        UiEventGuard.Run(_logger, "Launcher.QuickHealth", async () =>
        {
            await _viewModel.RefreshQuickHealthAsync();
            if (_onPage) ShowFindings();
        });
    }

    /// <summary>Applies each picture, and the folders, as the view model's layers finish.</summary>
    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnViewModelChanged(sender, e));
            return;
        }
        if (!_onPage) return;
        switch (e.PropertyName)
        {
            case nameof(LauncherViewModel.CharaImagePath):
                ApplyChara();
                break;
            case nameof(LauncherViewModel.BackgroundImagePath):
            case nameof(LauncherViewModel.UseBackgroundVeil):
            case nameof(LauncherViewModel.UsePlainBackground):
                ApplyBackground();
                break;
            case nameof(LauncherViewModel.SceneWallPaths):
                ApplySceneWall();
                break;
            case nameof(LauncherViewModel.WallTuning):
                ApplySceneWallTuning();
                break;
            case nameof(LauncherViewModel.ActiveFolders):
                BuildMorePanel(_viewModel.ActiveFolders);
                break;
        }
    }

    private void RefreshRecommended() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_onPage) return;
        _home.Refresh();
        // The scene wall waits for the cards; and a reload brings new card objects.
        if (!_viewModel.TryResolveRandomBackground(SceneCardPaths())) RebindSceneWallCards();
    });

    // ------------------------------------------------------------ the install

    private string[] SceneCardPaths()
        => [.. _gallery.Cards.OfType<SceneCard>().Select(card => card.FilePath)];

    private void ShowImmediateChrome()
    {
        // Not read yet (the load runs beside the app's start-up): no name, no logo and
        // a resting start button, rather than a flash of "no install" and "set up".
        if (!_viewModel.IsLoaded)
        {
            ToolTipService.SetToolTip(InstallSwitcher, null);
            GameLogo.Source = null;
            StudioButton.Visibility = Visibility.Collapsed;
            StartLabel.Text = UiText.Get("Launcher_Start");
            StartIcon.Glyph = "";
            StartButton.IsEnabled = false;
            return;
        }

        var install = _viewModel.Active;
        var name = install?.Name ?? UiText.Get("Launcher_NoInstall");
        ToolTipService.SetToolTip(InstallSwitcher, name);
        AutomationProperties.SetName(InstallSwitcher, name);
        var logo = install?.Game == ModGame.KoikatsuSunshine
            ? "ms-appx:///Assets/Launcher/KoikatsuSunshineLogo.png"
            : "ms-appx:///Assets/Launcher/KoikatsuLogo.png";
        if ((GameLogo.Source as BitmapImage)?.UriSource?.OriginalString != logo)
            GameLogo.Source = new BitmapImage(new Uri(logo));
        BuildInstallMenu();
        BuildMorePanel(_viewModel.ActiveFolders);

        var gameRunning = _viewModel.IsGameRunning;
        var main = _viewModel.PrimaryLaunchOption;
        StartLabel.Text = UiText.Get(install is null || main is null ? "Launcher_SetUp" : gameRunning ? "Launcher_Running" : "Launcher_Start");
        StartIcon.Glyph = install is null || main is null ? "" : "";
        // Locked from the click until the transition ends, so a second click starts nothing.
        StartButton.IsEnabled = !_viewModel.IsGameBusy && !_stage.LocksLaunch;
        StudioLabel.Text = UiText.Get(_viewModel.IsStudioRunning ? "Launcher_StudioRunning" : "Launcher_Target_Studio");
        StudioButton.IsEnabled = !_viewModel.IsStudioBusy && !_stage.LocksLaunch;

        ShowStats();
        ShowSession();
    }

    /// <summary>The screen the window is on, in physical pixels: no picture is decoded larger.</summary>
    private (int Width, int Height) ScreenPixels()
    {
        try
        {
            if (MainWindow.Instance is { } window)
            {
                var bounds = Microsoft.UI.Windowing.DisplayArea
                    .GetFromWindowId(window.AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).OuterBounds;
                if (bounds.Width > 0 && bounds.Height > 0) return (bounds.Width, bounds.Height);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            _logger.LogError("Launcher.ScreenSize", ex);
        }
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var size = XamlRoot?.Size ?? new Windows.Foundation.Size(3840, 2160);
        return ((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale));
    }

    private string? _appliedChara;
    private string? _appliedBackground;

    /// <summary>The character, decoded no taller than the screen (a tall Chara.png is several thousand pixels).</summary>
    private void ApplyChara()
    {
        var path = _viewModel.CharaImagePath;
        if (path == _appliedChara) return;
        _appliedChara = path;
        if (string.IsNullOrEmpty(path))
        {
            CharaImage.Source = null;
            CharaImage.Visibility = Visibility.Collapsed;
            return;
        }
        var picture = new BitmapImage { DecodePixelType = DecodePixelType.Physical };
        if (LauncherImageSizing.FitDecodeHeight(_viewModel.CharaImagePixelSize, ScreenPixels().Height) is { } height)
            picture.DecodePixelHeight = height;
        if (!TrySetSource(picture, path, "Launcher.Chara")) return;
        CharaImage.Source = picture;
        CharaImage.Visibility = Visibility.Visible;
    }

    /// <summary>The background, decoded only as large as it covers the screen (4K and 8K screenshots).</summary>
    private void ApplyBackground()
    {
        BackgroundVeil.Visibility = _viewModel.UseBackgroundVeil ? Visibility.Visible : Visibility.Collapsed;
        var plain = _viewModel.UsePlainBackground;
        PlainBackdrop.Visibility = plain ? Visibility.Visible : Visibility.Collapsed;
        GradientBackdrop.Visibility = plain ? Visibility.Collapsed : Visibility.Visible;
        var path = _viewModel.BackgroundImagePath;
        if (path == _appliedBackground) return;
        _appliedBackground = path;
        if (string.IsNullOrEmpty(path))
        {
            BackgroundImage.Source = null;
            return;
        }
        var screen = ScreenPixels();
        var picture = new BitmapImage { DecodePixelType = DecodePixelType.Physical };
        if (LauncherImageSizing.CoverDecodeWidth(_viewModel.BackgroundImagePixelSize, screen.Width, screen.Height) is { } width)
            picture.DecodePixelWidth = width;
        BackgroundImage.Source = TrySetSource(picture, path, "Launcher.Background") ? picture : null;
    }

    private bool TrySetSource(BitmapImage picture, string path, string operation)
    {
        try
        {
            picture.UriSource = new Uri(path);
            return true;
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            _logger.LogError(operation, ex, path);
            return false;
        }
    }

    private void BuildInstallMenu()
    {
        InstallMenu.Items.Clear();
        foreach (var install in _viewModel.State.Installs)
        {
            var item = new RadioMenuFlyoutItem
            {
                // The game only when the name does not already say it (installs
                // seeded from the mod folders are named after their game).
                Text = install.Name.Contains(GameName(install.Game), StringComparison.OrdinalIgnoreCase)
                    ? install.Name
                    : $"{install.Name} · {GameName(install.Game)}",
                IsChecked = install.Id == _viewModel.Active?.Id,
                GroupName = "LauncherInstalls",
            };
            var id = install.Id;
            item.Click += (_, _) => _viewModel.SetActiveAsync(id).Observe(_logger, "Launcher.SetActive");
            InstallMenu.Items.Add(item);
        }
        if (InstallMenu.Items.Count > 0) InstallMenu.Items.Add(new MenuFlyoutSeparator());
        // No icon: one icon in a menu makes every item keep an empty icon column,
        // which left a wide gap between the check mark and the names (user report).
        var manage = new MenuFlyoutItem { Text = UiText.Get("Launcher_ManageInstalls") };
        manage.Click += (_, _) => ManageInstalls();
        InstallMenu.Items.Add(manage);
    }

    /// <summary>
    /// Studio beside the start button, and the "…" panel for the rest, grouped
    /// (user's pick over one long menu): Launch (the VR ways in) as tiles, the
    /// install's folders as chips, then the tools. Empty groups are left out.
    /// </summary>
    private void BuildMorePanel(IReadOnlyList<GameFolder> folders)
    {
        var studio = _viewModel.StudioLaunchOption;
        StudioButton.Visibility = studio is null ? Visibility.Collapsed : Visibility.Visible;
        StudioLabel.Text = UiText.Get("Launcher_Target_Studio");
        ToolTipService.SetToolTip(StudioButton, studio is null ? null : Path.GetFileName(studio.ExePath));

        MoreStack.Children.Clear();

        var launches = _viewModel.SecondaryLaunchOptions;
        if (launches.Count > 0)
        {
            var tiles = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 170, ItemHeight = 72 };
            foreach (var option in launches)
            {
                var target = option;
                var tile = Tile(UiText.Get($"Launcher_Target_{option.Target}"), "", () => Launch(target));
                tile.IsEnabled = !(_viewModel.IsSlotBusy(option.Slot) || _stage.LocksLaunch);
                tiles.Children.Add(tile);
            }
            AddSection("Launcher_Section_Launch", tiles);
        }

        if (_viewModel.Active is not null && _viewModel.ActiveInfo is { Exists: true } info)
        {
            var chips = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 113, ItemHeight = 40 };
            foreach (var folder in folders)
            {
                var path = folder.Path;
                chips.Children.Add(Chip(UiText.Get($"Launcher_Folder_{folder.Kind}"), path, () => LauncherPlatform.OpenFolder(path)));
            }
            if (chips.Children.Count > 0) AddSection("Launcher_Folders.Text", chips);

            var tools = new StackPanel { Spacing = 2 };
            tools.Children.Add(Row(UiText.Get("Launcher_GameSettings.Text"), "", () => GameSettings_Click(this, new RoutedEventArgs())));
            if (info.KKManagerPath is { } kkManager)
                tools.Children.Add(Row(UiText.Get("Launcher_KKManager"), "",
                    () => Launch(new LaunchOption(LaunchTarget.Game, kkManager), trackAsGame: false)));
            tools.Children.Add(Row(UiText.Get("Launcher_HealthCheck"), "",
                () => UiEventGuard.Run(_logger, "Launcher.HealthDialog", ShowHealthDialogAsync)));
            tools.Children.Add(MinimizeSwitch());
            tools.Children.Add(Row(UiText.Get("Launcher_Appearance"), "", () => MainWindow.Instance?.OpenLauncherSettings()));
            tools.Children.Add(Row(UiText.Get("Launcher_ManageInstalls"), "", ManageInstalls));
            AddSection("Launcher_Section_Tools", tools);
        }
        else
        {
            var tools = new StackPanel();
            tools.Children.Add(Row(UiText.Get("Launcher_ManageInstalls"), "", ManageInstalls));
            AddSection("Launcher_Section_Tools", tools);
        }
    }

    private void AddSection(string headerKey, UIElement body)
    {
        var section = new StackPanel { Spacing = 6 };
        section.Children.Add(new TextBlock
        {
            Text = UiText.Get(headerKey),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Opacity = 0.7,
        });
        section.Children.Add(body);
        MoreStack.Children.Add(section);
    }

    /// <summary>Runs <paramref name="action"/> after the panel closes, so a dialog it opens is not under it.</summary>
    private RoutedEventHandler Then(Action action) => (_, _) =>
    {
        MorePanel.Hide();
        action();
    };

    private Button Tile(string text, string glyph, Action action)
    {
        var content = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Left };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Left });
        content.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis });
        var tile = new Button
        {
            Content = content,
            Margin = new Thickness(0, 0, 6, 6),
            Padding = new Thickness(12, 8, 12, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetName(tile, text);
        tile.Click += Then(action);
        return tile;
    }

    private Button Chip(string text, string path, Action action)
    {
        var chip = new Button
        {
            Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
            Margin = new Thickness(0, 0, 4, 4),
            Padding = new Thickness(10, 4, 10, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = new CornerRadius(16),
        };
        AutomationProperties.SetName(chip, text);
        ToolTipService.SetToolTip(chip, path);
        chip.Click += Then(action);
        return chip;
    }

    private Button Row(string text, string glyph, Action action)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var row = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 8, 10, 8),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(row, text);
        row.Click += Then(action);
        return row;
    }

    private void Studio_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.StudioLaunchOption is { } studio) Launch(studio);
    }

    private static string GameName(ModGame game)
        => UiText.Get(game == ModGame.KoikatsuSunshine ? "Launcher_Game_KoikatsuSunshine" : "Launcher_Game_Koikatsu");

    // ------------------------------------------------------------ actions

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.PrimaryLaunchOption is { } main) Launch(main);
        else ManageInstalls();
    }

    private void Launch(LaunchOption option, bool trackAsGame = true)
        => UiEventGuard.Run(_logger, "Launcher.Launch", () => LaunchCoreAsync(option, trackAsGame));

    private async Task LaunchCoreAsync(LaunchOption option, bool trackAsGame)
    {
        try
        {
            if (trackAsGame)
            {
                if (_viewModel.IsSlotBusy(option.Slot) || await _viewModel.Service.IsSlotExternalProcessRunningAsync(option.Slot))
                {
                    ShowAlreadyRunningToast(option.Slot);
                    ShowImmediateChrome();
                    return;
                }
                // The health check first (user request): asks only when something would stop the game.
                if (!await ConfirmLaunchAsync(option.Slot)) return;
                // The start and its transition (LauncherPage.Launch.cs); a failure there has
                // already brought the launcher back when it lands here.
                await LaunchGameAsync(option);
            }
            else
            {
                LauncherPlatform.OpenFolder(option.ExePath);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _logger.LogError("Launcher.Launch", ex, option.ExePath);
            AppToast.Show(UiText.Format("Launcher_StartFailed", Path.GetFileName(option.ExePath)), InfoBarSeverity.Error, key: "launcher-start");
        }
    }

    private static void ShowAlreadyRunningToast(LaunchSlot slot)
        => AppToast.Show(
            UiText.Get(slot == LaunchSlot.Studio ? "Launcher_StudioAlreadyRunning" : "Launcher_GameAlreadyRunning"),
            InfoBarSeverity.Warning,
            key: "launcher-already-running");

    private void ManageInstalls()
        => UiEventGuard.Run(_logger, "Launcher.ManageInstalls", async () => await LauncherInstallsDialog.ShowAsync(XamlRoot, _viewModel.Service));

    private void GameSettings_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(_logger, "Launcher.GameSettings", async () =>
        {
            if (_viewModel.Active is { } install) await GameSettingsDialog.ShowAsync(XamlRoot, install, _viewModel.Service);
            await _viewModel.RefreshAsync();
        });

    private void SeeMore_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.NavigateToSection("recommended");

    // ------------------------------------------------------------ the loupe

    private void OpenInLoupe(HomeShelf shelf, CardBase card)
    {
        var cards = shelf.Cards.ToArray();
        var index = Array.FindIndex(cards, c => ReferenceEquals(c, card));
        if (index < 0) return;
        _loupe.Open(cards, index);
        ShowLauncher(false);
        _featured.Suspend();
    }

    private void ShowLauncher(bool show)
    {
        LauncherContent.Opacity = show ? 1 : 0;
        LauncherContent.IsHitTestVisible = show;
        LoupeDim.Opacity = show ? 0 : 1;
    }

    private Windows.Foundation.Rect? TileBounds(CardBase card)
    {
        if (_featured.PictureOf(card) is not { ActualWidth: > 0 } tile) return null;
        return tile.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, tile.ActualWidth, tile.ActualHeight));
    }
}
