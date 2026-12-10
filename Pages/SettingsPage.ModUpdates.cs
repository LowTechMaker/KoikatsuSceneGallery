using System.Collections.ObjectModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace KoikatsuSceneGallery.Pages;

/// <summary>
/// Plugin &amp; zipmod update sources, daily auto-check, and GitHub token inside Settings → Folders.
/// </summary>
public sealed partial class SettingsPage
{
    private ModUpdateService? _modUpdateService;
    private bool _modUpdatesAttached;
    private bool _loadingModUpdateToken;
    private bool _pendingModUpdateReveal;
    private bool _pendingModUpdateFocusToken;

    public ObservableCollection<ModUpdateSourceRow> ModUpdateSources { get; } = [];
    public ObservableCollection<ModUpdateIgnoreEntry> IgnoredModUpdates { get; } = [];

    private void AttachModUpdateSettings()
    {
        _modUpdateService ??= App.Services.GetRequiredService<ModUpdateService>();
        if (!_modUpdatesAttached)
        {
            _modUpdateService.Changed += OnModUpdateSettingsChanged;
            ViewModel.ModUpdateSettingsChanged += OnModUpdateSettingsChanged;
            _modUpdatesAttached = true;
        }
        RefreshModUpdateSettings();
    }

    private void DetachModUpdateSettings()
    {
        if (!_modUpdatesAttached) return;
        if (_modUpdateService is not null) _modUpdateService.Changed -= OnModUpdateSettingsChanged;
        ViewModel.ModUpdateSettingsChanged -= OnModUpdateSettingsChanged;
        _modUpdatesAttached = false;
    }

    private void OpenModUpdateSettings(bool focusToken)
    {
        _pendingModUpdateReveal = true;
        _pendingModUpdateFocusToken = focusToken;
        SelectTab(SettingsSearchIndex.Folders);
        if (FoldersTabContent is { IsLoaded: true })
            DispatcherQueue.TryEnqueue(RevealModUpdateSettings);
    }

    private void FoldersTabContent_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshModUpdateSettings();
        if (_pendingModUpdateReveal)
            DispatcherQueue.TryEnqueue(RevealModUpdateSettings);
    }

    private void RevealModUpdateSettings()
    {
        if (!_pendingModUpdateReveal || FoldersTabContent is not { IsLoaded: true }) return;
        var focusToken = _pendingModUpdateFocusToken;
        _pendingModUpdateReveal = false;
        _pendingModUpdateFocusToken = false;

        FrameworkElement? target = focusToken ? ModUpdateTokenCard : SettingsModUpdatesHeader;
        target?.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.25, AnimationDesired = true });
        if (focusToken && ModUpdateTokenBox is not null)
            ModUpdateTokenBox.Focus(FocusState.Programmatic);
    }

    private void OnModUpdateSettingsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (_modUpdatesAttached) RefreshModUpdateSettings();
    });

    private void RefreshModUpdateSettings()
    {
        if (FoldersTabContent is not { IsLoaded: true }) return;

        if (ModUpdateTokenBox is not null)
        {
            var token = ViewModel.ModUpdateGitHubToken;
            if (ModUpdateTokenBox.Password != token)
            {
                _loadingModUpdateToken = true;
                ModUpdateTokenBox.Password = token;
                _loadingModUpdateToken = false;
            }
        }

        var failures = (_modUpdateService?.LastResult?.Sources ?? [])
            .ToDictionary(scan => scan.SourceId, scan => scan.Failure);
        var sources = ViewModel.GetModUpdateSources();
        ModUpdateSources.Clear();
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            ModUpdateSources.Add(new ModUpdateSourceRow(
                source,
                failures.GetValueOrDefault(source.Id),
                canMoveUp: i > 0,
                canMoveDown: i < sources.Count - 1));
        }

        IgnoredModUpdates.Clear();
        foreach (var entry in ViewModel.GetIgnoredModUpdates())
            IgnoredModUpdates.Add(entry);
        if (ModUpdateIgnoredEmptyText is not null)
            ModUpdateIgnoredEmptyText.Visibility = IgnoredModUpdates.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ModUpdateAddSource_Click(object sender, RoutedEventArgs e) => AddModUpdateSource();

    private void ModUpdateNewSourceBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        AddModUpdateSource();
    }

    private void AddModUpdateSource()
    {
        if (ModUpdateNewSourceBox is null) return;
        var text = ModUpdateNewSourceBox.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        if (ModUpdatesViewModel.ParseSource(text) is not { } parsed)
        {
            AppToast.Show(UiText.Get("ModUpdates_SourceInvalid"), InfoBarSeverity.Warning, key: "mod-updates-source");
            return;
        }
        if (!ViewModel.AddModUpdateSource(parsed.Kind, parsed.Location))
        {
            AppToast.Show(UiText.Get("ModUpdates_SourceExists"), InfoBarSeverity.Informational, key: "mod-updates-source");
            return;
        }
        ModUpdateNewSourceBox.Text = string.Empty;
    }

    private void ModUpdateRemoveSource_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string id) ViewModel.RemoveModUpdateSource(id);
    }

    private void ModUpdateSourceEnabled_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch { Tag: string id } toggle) ViewModel.SetModUpdateSourceEnabled(id, toggle.IsOn);
    }

    private void ModUpdateTokenBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingModUpdateToken || ModUpdateTokenBox is null) return;
        ViewModel.ModUpdateGitHubToken = ModUpdateTokenBox.Password;
    }

    private void ModUpdateUnignore_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string key)
            ViewModel.UnignoreModUpdate(key);
    }

    private void ModUpdateMoveSourceUp_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string id)
            ViewModel.MoveModUpdateSource(id, -1);
    }

    private void ModUpdateMoveSourceDown_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string id)
            ViewModel.MoveModUpdateSource(id, 1);
    }

    private void ModUpdateSources_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        ViewModel.ReorderModUpdateSources([.. ModUpdateSources.Select(row => row.Id)]);
    }
}
