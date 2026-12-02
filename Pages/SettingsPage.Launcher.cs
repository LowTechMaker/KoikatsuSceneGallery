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
/// switches, and per install how the launcher page looks: the background (the
/// game's <c>LauncherBG.png</c> or a chosen picture, a random screenshot), the scene wall
/// switch (scene cards show only as the wall), and the character (<c>Chara.png</c>, a
/// chosen picture, or none). Everything is saved as soon as it changes, to
/// <c>launcher.json</c> through <see cref="LauncherService"/>.
/// </summary>
public sealed partial class SettingsPage
{
    private LauncherService? _launcherSettings;
    private bool _launcherAttached;
    private bool _fillingLauncher;
    /// <summary>The install the appearance cards edit; the active one at first.</summary>
    private string? _appearanceId;

    /// <summary>
    /// The background choices, in the drop-down's order. Scene cards are not here:
    /// they only show as the wall, which has its own switch (user decision).
    /// </summary>
    private static readonly (string Key, LauncherBackgroundMode Mode)[] BackgroundModes =
    [
        ("SC_LauncherBackground_Picture", LauncherBackgroundMode.Custom),
        ("SC_LauncherBackground_RandomScreenshot", LauncherBackgroundMode.RandomScreenshot),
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

            LauncherAppearanceInstall.Items.Clear();
            foreach (var install in state.Installs) LauncherAppearanceInstall.Items.Add(install.Name);
            var shown = state.Installs.FirstOrDefault(install => install.Id == _appearanceId) ?? state.Active;
            _appearanceId = shown?.Id;
            LauncherAppearanceInstall.SelectedIndex = shown is null ? -1 : state.Installs.IndexOf(shown);
            ShowAppearance(shown);
        }
        finally
        {
            _fillingLauncher = false;
        }
    }

    private void ShowAppearance(GameInstallation? install)
    {
        var has = install is not null;
        LauncherAppearanceInstall.IsEnabled = has;
        // The wall stands in for the background, so the background cards rest while it is on.
        var wall = has && LauncherCustomization.UsesSceneWall(install!);
        var pictureShown = has && !wall;
        LauncherBackgroundModePicker.IsEnabled = pictureShown;
        LauncherBackgroundModePicker.SelectedIndex = has ? Math.Max(0, Array.FindIndex(BackgroundModes, choice => choice.Mode == install!.BackgroundMode)) : -1;

        var background = install?.BackgroundImage;
        LauncherBackgroundImageName.Text = background is null ? UiText.Get("SC_LauncherDefaultBackground") : Path.GetFileName(background);
        ToolTipService.SetToolTip(LauncherBackgroundImageName, background);
        LauncherPickBackground.IsEnabled = pictureShown;
        LauncherResetBackground.IsEnabled = pictureShown && background is not null;
        LauncherSceneWallToggle.IsEnabled = has;
        LauncherSceneWallToggle.IsOn = wall;

        var chara = install?.CharaImage;
        var charaShown = has && !install!.HideChara;
        LauncherCharaName.Text = chara is null ? UiText.Get("SC_LauncherDefaultChara") : Path.GetFileName(chara);
        ToolTipService.SetToolTip(LauncherCharaName, chara);
        LauncherPickChara.IsEnabled = charaShown;
        LauncherResetChara.IsEnabled = charaShown && chara is not null;
        LauncherHideCharaToggle.IsEnabled = has;
        LauncherHideCharaToggle.IsOn = install?.HideChara ?? false;
    }

    /// <summary>Saves a change to the install the appearance cards show.</summary>
    private void ChangeAppearance(string operation, Func<GameInstallation, GameInstallation> change)
    {
        if (_fillingLauncher || _launcherSettings is null || _appearanceId is not { } id) return;
        _launcherSettings.UpdateInstallAsync(id, change).Observe(App.Services.GetRequiredService<IAppLogger>(), operation);
    }

    private void LauncherAppearanceInstall_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingLauncher || _launcherSettings is null) return;
        var installs = _launcherSettings.State.Installs;
        var index = LauncherAppearanceInstall.SelectedIndex;
        if (index < 0 || index >= installs.Count) return;
        _appearanceId = installs[index].Id;
        _fillingLauncher = true;
        try { ShowAppearance(installs[index]); }
        finally { _fillingLauncher = false; }
    }

    private void LauncherBackgroundModePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LauncherBackgroundModePicker.SelectedIndex < 0) return;
        var mode = BackgroundModes[LauncherBackgroundModePicker.SelectedIndex].Mode;
        ChangeAppearance("Settings.LauncherBackgroundMode", install => install with { BackgroundMode = mode });
    }

    private void LauncherPickBackground_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.LauncherPickBackground", async () =>
        {
            if (await LauncherInstallsDialog.PickImageAsync() is not { } image) return;
            // A chosen picture is shown as the picture, whatever random mode was on.
            ChangeAppearance("Settings.LauncherBackgroundImage",
                install => install with { BackgroundImage = image, BackgroundMode = LauncherBackgroundMode.Custom });
        });

    private void LauncherResetBackground_Click(object sender, RoutedEventArgs e)
        => ChangeAppearance("Settings.LauncherBackgroundImage", install => install with { BackgroundImage = null });

    private void LauncherSceneWallToggle_Toggled(object sender, RoutedEventArgs e)
    {
        var on = LauncherSceneWallToggle.IsOn;
        // Off also clears the old single-card mode, which reads as the wall.
        ChangeAppearance("Settings.LauncherSceneWall", install => install with
        {
            SceneWall = on,
            BackgroundMode = !on && install.BackgroundMode == LauncherBackgroundMode.RandomScene ? LauncherBackgroundMode.Custom : install.BackgroundMode,
        });
    }

    private void LauncherPickChara_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.LauncherPickChara", async () =>
        {
            if (await LauncherInstallsDialog.PickImageAsync() is not { } image) return;
            ChangeAppearance("Settings.LauncherChara", install => install with { CharaImage = image, HideChara = false });
        });

    private void LauncherResetChara_Click(object sender, RoutedEventArgs e)
        => ChangeAppearance("Settings.LauncherChara", install => install with { CharaImage = null });

    private void LauncherHideCharaToggle_Toggled(object sender, RoutedEventArgs e)
    {
        var hide = LauncherHideCharaToggle.IsOn;
        ChangeAppearance("Settings.LauncherHideChara", install => install with { HideChara = hide });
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
