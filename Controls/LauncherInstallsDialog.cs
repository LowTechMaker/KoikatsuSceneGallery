using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace KoikatsuSceneGallery.Controls;

/// <summary>
/// Edits the launcher's game installs: one row per game folder (one per plugin
/// branch), with its name, game, folder and background. Nothing is saved until
/// the user presses save; the mod folders in the settings are never touched.
/// </summary>
internal static class LauncherInstallsDialog
{
    public static async Task ShowAsync(XamlRoot xamlRoot, LauncherService launcher)
    {
        var logger = App.Services.GetRequiredService<IAppLogger>();
        var rows = new StackPanel { Spacing = 12 };
        var drafts = new List<Draft>();
        var secondary = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var empty = new TextBlock { Text = UiText.Get("LauncherInstalls_Empty"), Foreground = secondary, TextWrapping = TextWrapping.Wrap };

        void Refresh()
        {
            rows.Children.Clear();
            foreach (var draft in drafts) rows.Children.Add(draft.View);
            empty.Visibility = drafts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Add(GameInstallation install)
        {
            Draft? draft = null;
            draft = new Draft(install, secondary, launcher, logger, () => { drafts.Remove(draft!); Refresh(); });
            drafts.Add(draft);
        }

        foreach (var install in launcher.State.Installs) Add(install);

        var addButton = new Button { Content = UiText.Get("LauncherInstalls_Add") };
        AutomationProperties.SetAutomationId(addButton, "LauncherInstallsAdd");
        addButton.Click += (_, _) => UiEventGuard.Run(logger, "LauncherInstalls.Add", async () =>
        {
            if (await PickFolderAsync() is not { } folder) return;
            var (detected, _) = await launcher.ProbeFolderAsync(folder);
            Add(new GameInstallation { Name = Path.GetFileName(folder.TrimEnd('\\')), Game = detected ?? ModGame.Koikatsu, Folder = folder });
            Refresh();
        });
        Refresh();

        var content = new StackPanel { Spacing = 12, MinWidth = 560 };
        content.Children.Add(new TextBlock { Text = UiText.Get("LauncherInstalls_Intro"), Foreground = secondary, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(empty);
        content.Children.Add(rows);
        content.Children.Add(addButton);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = UiText.Get("LauncherInstalls_Title"),
            Content = new ScrollViewer { Content = content, MaxHeight = 520 },
            PrimaryButtonText = UiText.Get("LauncherInstalls_Save"),
            CloseButtonText = UiText.Get("LauncherInstalls_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await App.Services.GetRequiredService<IDialogService>().ShowAsync(dialog, "Launcher.ManageInstalls") != ContentDialogResult.Primary) return;

        var installs = drafts.Select(draft => draft.Result()).Where(install => install.Folder.Length > 0).ToList();
        var activeId = installs.Any(install => install.Id == launcher.State.ActiveId) ? launcher.State.ActiveId : installs.FirstOrDefault()?.Id;
        await launcher.UpdateAsync(launcher.State with { Installs = installs, ActiveId = activeId });
    }

    private static async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(MainWindow.Instance));
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private static async Task<string?> PickImageAsync()
    {
        var picker = new FileOpenPicker { ViewMode = PickerViewMode.Thumbnail };
        foreach (var type in new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp" }) picker.FileTypeFilter.Add(type);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(MainWindow.Instance));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    /// <summary>One install's row and what the user has typed into it.</summary>
    private sealed class Draft
    {
        private readonly GameInstallation _original;
        private readonly LauncherService _launcher;
        private readonly IAppLogger _logger;
        private readonly TextBox _name;
        private readonly ComboBox _game;
        private readonly ComboBox _mode;
        private readonly TextBlock _folder;
        private readonly TextBlock _status;
        private readonly TextBlock _image;
        private string _folderPath;
        private string? _imagePath;
        private int _probeVersion;

        public FrameworkElement View { get; }

        public Draft(GameInstallation install, Brush secondary, LauncherService launcher, IAppLogger logger, Action remove)
        {
            _original = install;
            _launcher = launcher;
            _logger = logger;
            _folderPath = install.Folder;
            _imagePath = install.BackgroundImage;

            _name = new TextBox { Header = UiText.Get("LauncherInstalls_Name"), Text = install.Name, MinWidth = 220 };
            _game = new ComboBox { Header = UiText.Get("LauncherInstalls_Game"), MinWidth = 180 };
            _game.Items.Add(UiText.Get("Launcher_Game_Koikatsu"));
            _game.Items.Add(UiText.Get("Launcher_Game_KoikatsuSunshine"));
            _game.SelectedIndex = install.Game == ModGame.KoikatsuSunshine ? 1 : 0;
            _mode = new ComboBox { Header = UiText.Get("LauncherInstalls_Background"), MinWidth = 180 };
            _mode.Items.Add(UiText.Get("LauncherInstalls_BackgroundCustom"));
            _mode.Items.Add(UiText.Get("LauncherInstalls_BackgroundRandom"));
            _mode.SelectedIndex = install.BackgroundMode == LauncherBackgroundMode.RandomScene ? 1 : 0;

            _folder = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"] };
            _image = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = secondary };

            var pickFolder = new Button { Content = UiText.Get("LauncherInstalls_PickFolder") };
            pickFolder.Click += (_, _) => UiEventGuard.Run(_logger, "LauncherInstalls.PickFolder", async () =>
            {
                if (await PickFolderAsync() is not { } folder) return;
                _folderPath = folder;
                var (detected, _) = await _launcher.ProbeFolderAsync(folder);
                if (detected is { } game) _game.SelectedIndex = game == ModGame.KoikatsuSunshine ? 1 : 0;
                await ShowFolderAsync();
            });
            var pickImage = new Button { Content = UiText.Get("LauncherInstalls_PickImage") };
            pickImage.Click += (_, _) => UiEventGuard.Run(_logger, "LauncherInstalls.PickImage", async () =>
            {
                if (await PickImageAsync() is not { } image) return;
                _imagePath = image;
                ShowImage();
            });
            var clearImage = new Button { Content = UiText.Get("LauncherInstalls_ClearImage") };
            clearImage.Click += (_, _) => { _imagePath = null; ShowImage(); };
            var removeButton = new Button { Content = UiText.Get("LauncherInstalls_Remove") };
            removeButton.Click += (_, _) => remove();

            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            top.Children.Add(_name);
            top.Children.Add(_game);
            top.Children.Add(_mode);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var button in new[] { pickFolder, pickImage, clearImage, removeButton }) buttons.Children.Add(button);

            var panel = new StackPanel { Spacing = 6 };
            panel.Children.Add(top);
            panel.Children.Add(_folder);
            panel.Children.Add(_status);
            panel.Children.Add(_image);
            panel.Children.Add(buttons);
            View = new Border
            {
                Child = panel,
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            };
            ShowImage();
            UiEventGuard.Run(_logger, "LauncherInstalls.Probe", ShowFolderAsync);
            _game.SelectionChanged += (_, _) => UiEventGuard.Run(_logger, "LauncherInstalls.Probe", ShowFolderAsync);
        }

        private ModGame Game => _game.SelectedIndex == 1 ? ModGame.KoikatsuSunshine : ModGame.Koikatsu;

        private async Task ShowFolderAsync()
        {
            var version = ++_probeVersion;
            var folderPath = _folderPath;
            var game = Game;

            _folder.Text = folderPath.Length > 0 ? folderPath : UiText.Get("Settings_Mods_NotSet");
            if (folderPath.Length == 0)
            {
                _status.Text = "";
                _status.Visibility = Visibility.Collapsed;
                return;
            }

            var (_, info) = await _launcher.ProbeFolderAsync(folderPath, game);
            if (version != _probeVersion) return;

            _status.Text = !info.Exists ? UiText.Get("Settings_Mods_FolderMissing")
                : info.Option(LaunchTarget.Game) is null ? UiText.Get("LauncherInstalls_NoGameExe")
                : info.PathTooLong ? UiText.Get("LauncherInstalls_PathTooLong")
                : "";
            _status.Visibility = _status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowImage()
            => _image.Text = UiText.Format("LauncherInstalls_ImageLabel", _imagePath ?? UiText.Get("LauncherInstalls_ImageDefault"));

        public GameInstallation Result() => _original with
        {
            Name = string.IsNullOrWhiteSpace(_name.Text) ? Path.GetFileName(_folderPath.TrimEnd('\\')) : _name.Text.Trim(),
            Game = Game,
            Folder = _folderPath,
            BackgroundImage = _imagePath,
            BackgroundMode = _mode.SelectedIndex == 1 ? LauncherBackgroundMode.RandomScene : LauncherBackgroundMode.Custom,
        };
    }
}
