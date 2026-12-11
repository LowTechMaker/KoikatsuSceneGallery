using CommunityToolkit.WinUI.Controls;
using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KoikatsuSceneGallery;

public sealed partial class MainWindow
{
    private bool _suppressOriginSelectionChanged;
    private bool _originSelectorAvailable;

    // The title and window buttons also need room beside the platform choices.
    private const double CompactOriginSelectorWidth = UiMetrics.WideLayoutWidth;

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
}
