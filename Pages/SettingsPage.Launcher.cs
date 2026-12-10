using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace KoikatsuSceneGallery.Pages;

/// <summary>
/// The launcher's own category (user request: the launcher's settings in the app's
/// settings, as a category of their own): the installs, the VR and minimise
/// switches, and one appearance profile per install, picked from tabs over the
/// cards it edits (user request 2026-12-03: the install picker read as one more
/// setting). A profile holds the background (a picture, the game's <c>LauncherBG.png</c>
/// by default; a random screenshot from a folder, <c>UserData/cap</c> by default; or
/// the scene wall) and the character (<c>Chara.png</c>, a chosen picture, or none).
/// Each background's own card shows only with it. Everything is saved as soon as
/// it changes, to <c>launcher.json</c> through <see cref="LauncherService"/>.
/// </summary>
public sealed partial class SettingsPage
{
    private LauncherService? _launcherSettings;
    private bool _launcherAttached;
    private bool _fillingLauncher;
    /// <summary>The install the appearance cards edit; the active one at first.</summary>
    private string? _appearanceId;

    /// <summary>The background choices, in the drop-down's order; the scene wall is one of them.</summary>
    private static readonly (string Key, LauncherBackgroundMode Mode)[] BackgroundModes =
    [
        ("SC_LauncherBackground_Picture", LauncherBackgroundMode.Custom),
        ("SC_LauncherBackground_RandomScreenshot", LauncherBackgroundMode.RandomScreenshot),
        ("SC_LauncherBackground_SceneWall", LauncherBackgroundMode.SceneWall),
    ];

    private void AttachLauncherSettings()
    {
        _launcherSettings ??= App.Services.GetRequiredService<LauncherService>();
        if (!_launcherAttached)
        {
            _launcherSettings.Changed += OnLauncherSettingsChanged;
            _launcherAttached = true;
        }
        FillLauncherSettings();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (_launcherAttached && _launcherSettings is not null)
        {
            _launcherSettings.Changed -= OnLauncherSettingsChanged;
            _launcherAttached = false;
        }
        StopLauncherPreview();
        DetachModUpdateSettings();
        base.OnNavigatedFrom(e);
    }

    /// <summary>Any thread: the installs can change from the launcher page or the installs dialog.</summary>
    private void OnLauncherSettingsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (_launcherAttached) FillLauncherSettings();
    });

    private void LauncherTabContent_Loaded(object sender, RoutedEventArgs e) => FillLauncherSettings();

    private void FillLauncherSettings()
    {
        if (_launcherSettings is null || LauncherTabContent is null) return;
        _fillingLauncher = true;
        try
        {
            var state = _launcherSettings.State;
            LauncherHideVrToggle.IsOn = state.HideVr;
            LauncherMinimizeToggle.IsOn = state.MinimizeWhileRunning;

            if (LauncherBackgroundModePicker.Items.Count == 0)
                foreach (var (key, _) in BackgroundModes) LauncherBackgroundModePicker.Items.Add(UiText.Get(key));

            var shown = state.Installs.FirstOrDefault(install => install.Id == _appearanceId) ?? state.Active;
            _appearanceId = shown?.Id;
            FillProfileTabs(state.Installs, shown);
            ShowAppearance(shown);
        }
        finally
        {
            _fillingLauncher = false;
        }
    }

    /// <summary>
    /// One tab per install. Rebuilt only when the installs' names or order change, so
    /// a save from these cards does not flicker the tabs; the selection always follows.
    /// </summary>
    private void FillProfileTabs(IReadOnlyList<GameInstallation> installs, GameInstallation? shown)
    {
        var items = LauncherProfileBar.Items;
        var same = items.Count == installs.Count && installs.Select((install, i) =>
            items[i].Tag as string == install.Id && items[i].Text == install.Name).All(match => match);
        if (!same)
        {
            items.Clear();
            foreach (var install in installs)
            {
                var item = new SelectorBarItem { Text = install.Name, Tag = install.Id };
                ToolTipService.SetToolTip(item, install.Folder);
                items.Add(item);
            }
        }
        var selected = shown is null ? null : items.FirstOrDefault(item => item.Tag as string == shown.Id);
        if (!ReferenceEquals(LauncherProfileBar.SelectedItem, selected)) LauncherProfileBar.SelectedItem = selected;

        var has = installs.Count > 0;
        LauncherProfilePanel.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        LauncherNoProfiles.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowAppearance(GameInstallation? install)
    {
        if (install is null) return;

        var wall = LauncherCustomization.UsesSceneWall(install);
        var mode = wall ? LauncherBackgroundMode.SceneWall : install.BackgroundMode;
        LauncherBackgroundModePicker.SelectedIndex = Math.Max(0, Array.FindIndex(BackgroundModes, choice => choice.Mode == mode));
        LauncherBackgroundImageCard.Visibility = mode == LauncherBackgroundMode.Custom ? Visibility.Visible : Visibility.Collapsed;
        LauncherScreenshotFolderCard.Visibility = mode == LauncherBackgroundMode.RandomScreenshot ? Visibility.Visible : Visibility.Collapsed;
        LauncherWallStyleExpander.Visibility = wall ? Visibility.Visible : Visibility.Collapsed;
        ShowWallTuning(install.WallTuning);

        var background = install.BackgroundImage;
        LauncherBackgroundImageName.Text = background is null ? UiText.Get("SC_LauncherDefaultBackground") : Path.GetFileName(background);
        ToolTipService.SetToolTip(LauncherBackgroundImageName, background ?? LauncherCustomization.FindDefaultBackgroundImage(install.Folder));
        LauncherResetBackground.IsEnabled = background is not null;

        var screenshots = install.ScreenshotFolder;
        LauncherScreenshotFolderName.Text = screenshots is null ? UiText.Get("SC_LauncherDefaultScreenshotFolder") : Path.GetFileName(screenshots.TrimEnd('\\', '/'));
        ToolTipService.SetToolTip(LauncherScreenshotFolderName, screenshots ?? LauncherCustomization.DefaultScreenshotFolder(install.Folder));
        LauncherResetScreenshotFolder.IsEnabled = screenshots is not null;

        var chara = install.CharaImage;
        var charaShown = !install.HideChara;
        LauncherCharaName.Text = chara is null ? UiText.Get("SC_LauncherDefaultChara") : Path.GetFileName(chara);
        ToolTipService.SetToolTip(LauncherCharaName, chara ?? LauncherCustomization.FindCharaImage(install.Folder));
        // The switch turns the character off; the picture is kept for when it comes back.
        LauncherCharaName.Opacity = charaShown ? 1 : 0.5;
        LauncherPickChara.IsEnabled = charaShown;
        LauncherResetChara.IsEnabled = chara is not null;
        LauncherCharaToggle.IsOn = charaShown;

        UpdateLauncherPreview(install);
    }

    /// <summary>Saves a change to the install the appearance cards show.</summary>
    private void ChangeAppearance(string operation, Func<GameInstallation, GameInstallation> change)
    {
        if (_fillingLauncher || _launcherSettings is null || _appearanceId is not { } id) return;
        _launcherSettings.UpdateInstallAsync(id, change).Observe(App.Services.GetRequiredService<IAppLogger>(), operation);
    }

    private void LauncherProfileBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_fillingLauncher || _launcherSettings is null) return;
        if (sender.SelectedItem?.Tag is not string id) return;
        if (_launcherSettings.State.Installs.FirstOrDefault(install => install.Id == id) is not { } install) return;
        // A slider's look still waiting to be saved belongs to the tab being left.
        _wallTuningTimer?.Stop();
        SavePendingWallTuning();
        _appearanceId = id;
        _fillingLauncher = true;
        try { ShowAppearance(install); }
        finally { _fillingLauncher = false; }
    }

    private void LauncherBackgroundModePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LauncherBackgroundModePicker.SelectedIndex < 0) return;
        var mode = BackgroundModes[LauncherBackgroundModePicker.SelectedIndex].Mode;
        // The old wall switch is cleared with any choice, so the drop-down alone decides.
        ChangeAppearance("Settings.LauncherBackgroundMode", install => install with { BackgroundMode = mode, SceneWall = false });
    }

    private void LauncherPickBackground_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.LauncherPickBackground", async () =>
        {
            if (await LauncherInstallsDialog.PickImageAsync() is not { } image) return;
            ChangeAppearance("Settings.LauncherBackgroundImage",
                install => install with { BackgroundImage = image, BackgroundMode = LauncherBackgroundMode.Custom, SceneWall = false });
        });

    private void LauncherResetBackground_Click(object sender, RoutedEventArgs e)
        => ChangeAppearance("Settings.LauncherBackgroundImage", install => install with { BackgroundImage = null });

    private void LauncherPickScreenshotFolder_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.LauncherPickScreenshotFolder", async () =>
        {
            if (await LauncherInstallsDialog.PickFolderAsync() is not { } folder) return;
            ChangeAppearance("Settings.LauncherScreenshotFolder", install => install with { ScreenshotFolder = folder });
        });

    private void LauncherResetScreenshotFolder_Click(object sender, RoutedEventArgs e)
        => ChangeAppearance("Settings.LauncherScreenshotFolder", install => install with { ScreenshotFolder = null });

    private void LauncherPickChara_Click(SplitButton sender, SplitButtonClickEventArgs args)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.LauncherPickChara", async () =>
        {
            if (await LauncherInstallsDialog.PickImageAsync() is not { } image) return;
            ChangeAppearance("Settings.LauncherChara", install => install with { CharaImage = image, HideChara = false });
        });

    private void LauncherResetChara_Click(object sender, RoutedEventArgs e)
        => ChangeAppearance("Settings.LauncherChara", install => install with { CharaImage = null });

    private void LauncherCharaToggle_Toggled(object sender, RoutedEventArgs e)
    {
        var show = LauncherCharaToggle.IsOn;
        ChangeAppearance("Settings.LauncherHideChara", install => install with { HideChara = !show });
    }

    private void LauncherInstalls_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.LauncherInstalls", async () =>
            await LauncherInstallsDialog.ShowAsync(XamlRoot, App.Services.GetRequiredService<LauncherService>()));

    private void LauncherHideVrToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_fillingLauncher || _launcherSettings is null) return;
        _launcherSettings.SetHideVrAsync(LauncherHideVrToggle.IsOn)
            .Observe(App.Services.GetRequiredService<IAppLogger>(), "Settings.LauncherHideVr");
    }

    private void LauncherMinimizeToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_fillingLauncher || _launcherSettings is null) return;
        _launcherSettings.SetMinimizeWhileRunningAsync(LauncherMinimizeToggle.IsOn)
            .Observe(App.Services.GetRequiredService<IAppLogger>(), "Settings.LauncherMinimize");
    }
}
