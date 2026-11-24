using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KoikatsuSceneGallery.Controls;

/// <summary>
/// Which zipmods a card needs that are not installed, in the card's details. A scene's own
/// mods and those only the characters inside it need are listed apart.
/// </summary>
/// <remarks>
/// Silent unless there is something to say: a card that needs no mods, one that cannot be
/// read, and an index that failed all show nothing. While the mods folders are first read
/// it says so, and without a game folder it says that instead of calling everything missing.
/// </remarks>
internal sealed class MissingModsPanel : StackPanel
{
    private readonly InstalledModService? _installed = App.Services.GetService<InstalledModService>();
    private readonly IAppLogger _logger = App.Services.GetRequiredService<IAppLogger>();
    private readonly SettingsViewModel? _settings = App.Services.GetService<SettingsViewModel>();
    private int _version;
    private string? _filePath;

    public MissingModsPanel()
    {
        Spacing = 8;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(this, "MissingModsPanel");
        // Flipping the setting updates the card already shown; subscribed only while in
        // the tree so the long-lived settings object does not keep a closed pane alive.
        Loaded += (_, _) =>
        {
            if (_settings is not null) _settings.ModAnalysisEnabledChanged += OnModAnalysisChanged;
            if (_installed is not null) _installed.Changed += OnInstalledChanged;
        };
        Unloaded += (_, _) =>
        {
            if (_settings is not null) _settings.ModAnalysisEnabledChanged -= OnModAnalysisChanged;
            if (_installed is not null) _installed.Changed -= OnInstalledChanged;
        };
    }

    private void OnModAnalysisChanged(bool enabled) => Show(_filePath);

    // A rescan (Settings, an install, the start-up read) ends on a background thread: show the
    // card already on screen again with what is installed now.
    private void OnInstalledChanged() => DispatcherQueue?.TryEnqueue(() => Show(_filePath));

    /// <summary>Shows what <paramref name="filePath"/> is missing; null clears the panel.</summary>
    public void Show(string? filePath)
    {
        int version = ++_version;
        _filePath = filePath;
        Children.Clear();
        Visibility = Visibility.Collapsed;
        if (filePath is null || _installed is null) return;
        // Turned off in Settings (analysis page): say nothing and read nothing.
        if (_settings is { ModAnalysisEnabled: false }) return;
        UiEventGuard.Run(_logger, "Inspector.MissingMods", () => LoadAsync(filePath, version));
    }

    private async Task LoadAsync(string filePath, int version)
    {
        var required = await Task.Run(() => CardModRequirementsReader.TryRead(filePath));
        if (version != _version || required is null || required.IsEmpty) return;

        var all = required.Own.Concat(required.Embedded).ToArray();
        if (_installed!.Check(all).State != ModAvailabilityState.Ready)
        {
            Display([Note(UiText.Get("Mods_Scanning"))]);
            await _installed.EnsureScannedAsync();
            if (version != _version) return;
        }

        var own = _installed.Check(required.Own);
        var embedded = _installed.Check(required.Embedded);
        if (own.State == ModAvailabilityState.Scanning) { Display([]); return; }
        if (own.State == ModAvailabilityState.NotConfigured) { Display([Note(UiText.Get("Mods_NotConfigured"))]); return; }

        var sections = new List<UIElement>();
        if (own.Missing.Count > 0) sections.Add(Section(UiText.Format("Mods_Missing", own.Missing.Count), own.Missing));
        if (embedded.Missing.Count > 0) sections.Add(Section(UiText.Format("Mods_MissingEmbedded", embedded.Missing.Count), embedded.Missing));
        if (sections.Count == 0) sections.Add(Note(UiText.Format("Mods_AllInstalled", all.Length)));
        Display(sections);
    }

    private void Display(IReadOnlyList<UIElement> parts)
    {
        Children.Clear();
        foreach (var part in parts) Children.Add(part);
        Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static UIElement Section(string title, IReadOnlyList<string> guids)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["SectionTitleTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"],
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(Note(UiText.Get("Mods_MissingHint")));
        // A scene can name hundreds: a bounded list that scrolls, so the pane keeps its shape.
        panel.Children.Add(new ScrollViewer
        {
            MaxHeight = 180,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = string.Join('\n', guids), IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap },
        });
        var copy = new HyperlinkButton { Content = UiText.Get("Mods_Copy"), Padding = new Thickness(0) };
        copy.Click += (_, _) => DetailNavigationHelper.CopyText(string.Join(Environment.NewLine, guids));
        panel.Children.Add(copy);
        return panel;
    }

    private static TextBlock Note(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        TextWrapping = TextWrapping.Wrap,
    };
}
