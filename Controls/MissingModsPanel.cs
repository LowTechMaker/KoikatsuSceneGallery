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
        Spacing = 6;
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

        var own = _installed.Check(required.OwnDetails);
        var embedded = _installed.Check(required.EmbeddedDetails);
        if (own.State == ModAvailabilityState.Scanning) { Display([]); return; }
        if (own.State == ModAvailabilityState.NotConfigured) { Display([Note(UiText.Get("Mods_NotConfigured"))]); return; }

        var parts = new List<UIElement>();
        if (own.Missing.Count > 0 || embedded.Missing.Count > 0)
            parts.Add(CompactMissingCard(own.Missing, embedded.Missing));
        if (own.Outdated.Count > 0 || embedded.Outdated.Count > 0)
            parts.Add(CompactOutdatedCard(own.Outdated, embedded.Outdated));
        if (parts.Count == 0)
            parts.Add(Note(UiText.Format("Mods_AllInstalled", all.Length)));
        Display(parts);
    }

    private void Display(IReadOnlyList<UIElement> parts)
    {
        Children.Clear();
        foreach (var part in parts) Children.Add(part);
        Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static UIElement CompactMissingCard(IReadOnlyList<string> own, IReadOnlyList<string> embedded)
    {
        string[] allMissing = [.. own.Concat(embedded).Distinct(StringComparer.OrdinalIgnoreCase)];
        var headerText = (own.Count > 0, embedded.Count > 0) switch
        {
            (true, true) => UiText.Format("Mods_Missing", allMissing.Length),
            (true, false) => UiText.Format("Mods_Missing", own.Count),
            _ => UiText.Format("Mods_MissingEmbedded", embedded.Count),
        };
        return CompactAlertCard(headerText, "Mods_MissingHint", own, embedded, allMissing, "Mods_Missing", "Mods_MissingEmbedded");
    }

    private static UIElement CompactOutdatedCard(IReadOnlyList<OutdatedMod> own, IReadOnlyList<OutdatedMod> embedded)
    {
        string[] ownLines = [.. own.Select(FormatOutdated)];
        string[] embeddedLines = [.. embedded.Select(FormatOutdated)];
        string[] allOutdated = [.. own.Concat(embedded).DistinctBy(m => m.Guid, StringComparer.OrdinalIgnoreCase).Select(FormatOutdated)];
        var headerText = (own.Count > 0, embedded.Count > 0) switch
        {
            (true, true) => UiText.Format("Mods_Outdated", allOutdated.Length),
            (true, false) => UiText.Format("Mods_Outdated", own.Count),
            _ => UiText.Format("Mods_OutdatedEmbedded", embedded.Count),
        };
        return CompactAlertCard(headerText, "Mods_OutdatedHint", ownLines, embeddedLines, allOutdated, "Mods_Outdated", "Mods_OutdatedEmbedded");
    }

    private static string FormatOutdated(OutdatedMod mod)
        => string.IsNullOrWhiteSpace(mod.InstalledVersion) ? mod.Guid : $"{mod.Guid} (v{mod.InstalledVersion})";

    private static UIElement CompactAlertCard(
        string headerText,
        string hintKey,
        IReadOnlyList<string> own,
        IReadOnlyList<string> embedded,
        IReadOnlyList<string> allCopyLines,
        string ownGroupKey,
        string embeddedGroupKey)
    {
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = headerText,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"],
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        header.Children.Add(title);

        var copy = new HyperlinkButton
        {
            Content = UiText.Get("Mods_Copy"),
            Padding = new Thickness(0),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        copy.Click += (_, _) => DetailNavigationHelper.CopyText(string.Join(Environment.NewLine, allCopyLines));
        Grid.SetColumn(copy, 1);
        header.Children.Add(copy);

        UIElement listContent;
        if (own.Count > 0 && embedded.Count > 0)
        {
            var groups = new StackPanel { Spacing = 4 };
            groups.Children.Add(LabeledGuids(ownGroupKey, own));
            groups.Children.Add(LabeledGuids(embeddedGroupKey, embedded));
            listContent = groups;
        }
        else
        {
            var single = own.Count > 0 ? own : embedded;
            listContent = GuidBlock(single);
        }

        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(header);
        // A scene can name hundreds: keep the alert card compact and let the list scroll inside.
        content.Children.Add(new ScrollViewer
        {
            MaxHeight = 96,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listContent,
        });

        var card = new Border
        {
            Background = (Brush)Application.Current.Resources["SystemFillColorCautionBackgroundBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = (CornerRadius)Application.Current.Resources["SurfaceCornerRadius"],
            Padding = new Thickness(10, 8, 10, 8),
            Child = content,
        };
        ToolTipService.SetToolTip(card, UiText.Get(hintKey));
        return card;
    }

    private static StackPanel LabeledGuids(string labelKey, IReadOnlyList<string> guids)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock
        {
            Text = UiText.Format(labelKey, guids.Count),
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(GuidBlock(guids));
        return panel;
    }

    private static TextBlock GuidBlock(IReadOnlyList<string> guids) => new()
    {
        Text = string.Join('\n', guids),
        FontSize = 12,
        IsTextSelectionEnabled = true,
        TextWrapping = TextWrapping.Wrap,
    };

    private static TextBlock Note(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        TextWrapping = TextWrapping.Wrap,
    };
}
