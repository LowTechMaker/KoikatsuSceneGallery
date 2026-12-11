using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KoikatsuSceneGallery.Controls;

/// <summary>
/// The install's own settings, as IllusionLaunchers offers them: the game's
/// display settings (<c>UserData/setup.xml</c> and the matching registry values)
/// and the BepInEx switches (console window, a few plugins). Nothing is written
/// until the user saves.
/// </summary>
internal static class GameSettingsDialog
{
    /// <summary>Common sizes, offered up to the largest monitor (IllusionLaunchers lists the monitor's modes).</summary>
    private static readonly (int Width, int Height)[] Sizes =
    [
        (1280, 720), (1366, 768), (1600, 900), (1920, 1080), (2560, 1440), (3840, 2160),
        (1280, 800), (1440, 900), (1680, 1050), (1920, 1200), (2560, 1600),
    ];

    public static async Task ShowAsync(XamlRoot xamlRoot, GameInstallation install, LauncherService? launcher = null)
    {
        launcher ??= App.Services.GetRequiredService<LauncherService>();
        var secondary = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var snapshot = await launcher.LoadGameSettingsAsync(install);
        var read = snapshot.SetupRead;
        var setup = read.Setup;

        // ---------------------------------------------------------------- display
        var displays = DisplayArea.FindAll();
        var maxWidth = 0;
        var maxHeight = 0;
        for (var i = 0; i < displays.Count; i++)
        {
            maxWidth = Math.Max(maxWidth, displays[i].OuterBounds.Width);
            maxHeight = Math.Max(maxHeight, displays[i].OuterBounds.Height);
        }
        var sizes = Sizes.Where(size => maxWidth == 0 || (size.Width <= maxWidth && size.Height <= maxHeight)).ToList();
        if (!sizes.Contains((setup.Width, setup.Height))) sizes.Add((setup.Width, setup.Height));
        sizes = [.. sizes.OrderBy(size => size.Width).ThenBy(size => size.Height)];

        // First entry: follow the chosen monitor (user request), kept up to date
        // before every start by LauncherService; the fixed sizes follow it.
        var size = new ComboBox { Header = UiText.Get("GameSettings_Resolution"), MinWidth = 260 };
        size.Items.Add(string.Empty);
        foreach (var (width, height) in sizes) size.Items.Add(GameSetup.FormatSize(width, height));
        size.SelectedIndex = install.MatchDisplayResolution ? 0 : sizes.IndexOf((setup.Width, setup.Height)) + 1;
        AutomationProperties.SetAutomationId(size, "GameSettingsResolution");

        var quality = new ComboBox { Header = UiText.Get("GameSettings_Quality"), MinWidth = 260 };
        foreach (var key in new[] { "GameSettings_QualityPerformance", "GameSettings_QualityNormal", "GameSettings_QualityHigh" })
            quality.Items.Add(UiText.Get(key));
        quality.SelectedIndex = Math.Clamp(setup.Quality, 0, 2);

        var display = new ComboBox { Header = UiText.Get("GameSettings_Display"), MinWidth = 260 };
        for (var i = 0; i < Math.Max(1, displays.Count); i++) display.Items.Add(UiText.Format("GameSettings_DisplayN", i + 1));
        display.SelectedIndex = setup.Display < display.Items.Count ? setup.Display : 0;

        void ShowMatchEntry()
        {
            var monitor = LauncherPlatform.DisplaySize(Math.Max(0, display.SelectedIndex));
            var selected = size.SelectedIndex;
            size.Items[0] = monitor is { } found
                ? UiText.Format("GameSettings_ResolutionMatch", GameSetup.FormatSize(found.Width, found.Height))
                : UiText.Get("GameSettings_ResolutionMatchUnknown");
            size.SelectedIndex = selected;
        }
        ShowMatchEntry();
        display.SelectionChanged += (_, _) => ShowMatchEntry();

        var fullScreen = new ToggleSwitch { Header = UiText.Get("GameSettings_FullScreen"), IsOn = setup.FullScreen };

        var displayPanel = new StackPanel { Spacing = 12 };
        displayPanel.Children.Add(Heading("GameSettings_DisplayHeader"));
        if (read.Corrupted)
            displayPanel.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Message = UiText.Get("GameSettings_Corrupted") });
        foreach (var control in new FrameworkElement[] { size, quality, display, fullScreen }) displayPanel.Children.Add(control);

        // ---------------------------------------------------------------- BepInEx
        var bepPanel = new StackPanel { Spacing = 8 };
        bepPanel.Children.Add(Heading("GameSettings_BepInExHeader"));
        var consoleState = snapshot.ConsoleEnabled;
        var console = new ToggleSwitch { Header = UiText.Get("GameSettings_Console"), IsOn = consoleState == true, IsEnabled = consoleState is not null };
        bepPanel.Children.Add(console);
        if (consoleState is null)
            bepPanel.Children.Add(new TextBlock { Text = UiText.Get("GameSettings_ConsoleUnknown"), Foreground = secondary, TextWrapping = TextWrapping.Wrap });

        var pluginSwitches = new List<(PluginToggle Toggle, ToggleSwitch Switch)>();
        if (snapshot.Plugins.Count > 0)
        {
            bepPanel.Children.Add(new TextBlock { Text = UiText.Get("GameSettings_Plugins"), Margin = new Thickness(0, 8, 0, 0) });
            foreach (var plugin in snapshot.Plugins)
            {
                var toggle = new ToggleSwitch { Header = plugin.Name, IsOn = plugin.Enabled };
                pluginSwitches.Add((plugin, toggle));
                bepPanel.Children.Add(toggle);
            }
        }

        var content = new StackPanel { Spacing = 24, MinWidth = 420 };
        content.Children.Add(new TextBlock { Text = install.Name + "  ·  " + install.Folder, Foreground = secondary, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        content.Children.Add(displayPanel);
        content.Children.Add(bepPanel);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = UiText.Get("GameSettings_Title"),
            Content = new ScrollViewer { Content = content, MaxHeight = 560 },
            PrimaryButtonText = UiText.Get("LauncherInstalls_Save"),
            CloseButtonText = UiText.Get("LauncherInstalls_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await App.Services.GetRequiredService<IDialogService>().ShowAsync(dialog, "Launcher.GameSettings") != ContentDialogResult.Primary) return;

        var matchDisplay = size.SelectedIndex == 0;
        var (chosenWidth, chosenHeight) = matchDisplay
            ? LauncherPlatform.DisplaySize(Math.Max(0, display.SelectedIndex)) ?? (setup.Width, setup.Height)
            : size.SelectedIndex > 0 ? sizes[size.SelectedIndex - 1] : (setup.Width, setup.Height);
        var newSetup = setup with
        {
            Width = chosenWidth,
            Height = chosenHeight,
            Quality = Math.Max(0, quality.SelectedIndex),
            Display = Math.Max(0, display.SelectedIndex),
            FullScreen = fullScreen.IsOn,
        };
        var pluginChanges = pluginSwitches.Select(pair => (pair.Toggle, pair.Switch.IsOn)).ToList();
        var failures = await launcher.SaveGameSettingsAsync(install, newSetup, consoleState, console.IsOn, pluginChanges, matchDisplay);

        if (failures.Count > 0)
            AppToast.Show(UiText.Format("GameSettings_SaveFailed", string.Join(", ", failures)), InfoBarSeverity.Error, key: "game-settings");
        else
            AppToast.Show(UiText.Get("GameSettings_Saved"), InfoBarSeverity.Success, key: "game-settings");
    }

    private static TextBlock Heading(string key) => new()
    {
        Text = UiText.Get(key),
        Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
    };
}
