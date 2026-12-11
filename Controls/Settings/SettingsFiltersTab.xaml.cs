using System.Collections.ObjectModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace KoikatsuSceneGallery.Controls.Settings;

public sealed partial class SettingsFiltersTab : UserControl
{
    public SettingsViewModel ViewModel { get; }
    public GalleryViewModel GalleryViewModel => App.Services.GetRequiredService<GalleryViewModel>();

    public SettingsFiltersTab()
    {
        ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
    }

    public string GetResolutionFilterSummary(bool enabled, int count)
        => !enabled ? UiText.Get("Settings_FilterDisabled")
            : count == 0 ? UiText.Get("Settings_FilterEmpty")
            : UiText.Format("Settings_FilterActive", count);

    public static string GetRemoveResolutionLabel(string resolution)
        => UiText.Format("Settings_RemoveSizeLabel", resolution);

    public string GetPluginAnalysisSummary(bool enabled)
        => UiText.Get(enabled ? "Settings_AnalysisEnabled" : "Settings_AnalysisDisabled");

    public bool CanScanMetadata(bool enabled, bool idle) => enabled && idle;

    public string GetModAnalysisSummary(bool enabled)
        => UiText.Get(enabled ? "Settings_ModAnalysisEnabled" : "Settings_ModAnalysisDisabled");

    public bool CanRescanMods(bool enabled, bool scanning) => enabled && !scanning;

    public string GetStudioCompanionSummary(bool enabled)
        => UiText.Get(enabled ? "Settings_StudioCompanionEnabled" : "Settings_StudioCompanionDisabled");

    private void AddResolution_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.AddResolution", TryAddResolution);

    private void ResolutionInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
            UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.AddResolution", TryAddResolution);
    }

    private async Task TryAddResolution()
    {
        await TryAddResolutionAsync(ResolutionInput, ResolutionError, ViewModel.AllowedResolutions,
            input => ViewModel.AddResolutionCommand.ExecuteAsync(input));
    }

    private void ResolutionInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox editor)
            return;
        var error = editor == ResolutionInput ? ResolutionError
            : editor == CharacterResolutionInput ? CharacterResolutionError
            : editor == CoordinateResolutionInput ? CoordinateResolutionError : null;
        if (error is not null)
            error.Visibility = Visibility.Collapsed;
    }

    private static async Task TryAddResolutionAsync(TextBox editor, TextBlock error,
        ObservableCollection<string> resolutions, Func<string, Task> add)
    {
        var (valid, normalized) = ResolutionOptionList.ParsePositive(editor.Text);
        if (!valid)
        {
            error.Text = UiText.Get("Settings_ResolutionInvalid");
            error.Visibility = Visibility.Visible;
            return;
        }
        if (resolutions.Contains(normalized))
        {
            error.Text = UiText.Get("Settings_ResolutionDuplicate");
            error.Visibility = Visibility.Visible;
            return;
        }

        await add(normalized);
        error.Visibility = Visibility.Collapsed;
        editor.Text = string.Empty;
        editor.Focus(FocusState.Programmatic);
    }

    private void RemoveResolution_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.RemoveResolution", async () =>
        {
            if (sender is Button button && button.CommandParameter is string resolution)
                await ViewModel.RemoveResolutionCommand.ExecuteAsync(resolution);
        });

    private void AddCharacterResolution_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.AddCharacterResolution", TryAddCharacterResolution);

    private void CharacterResolutionInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
            UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.AddCharacterResolution", TryAddCharacterResolution);
    }

    private async Task TryAddCharacterResolution()
    {
        await TryAddResolutionAsync(CharacterResolutionInput, CharacterResolutionError, ViewModel.CharacterAllowedResolutions,
            input => ViewModel.AddCharacterResolutionCommand.ExecuteAsync(input));
    }

    private void AddCoordinateResolution_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.AddCoordinateResolution", TryAddCoordinateResolution);

    private void CoordinateResolutionInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
            UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.AddCoordinateResolution", TryAddCoordinateResolution);
    }

    private async Task TryAddCoordinateResolution()
    {
        await TryAddResolutionAsync(CoordinateResolutionInput, CoordinateResolutionError, ViewModel.CoordinateAllowedResolutions,
            input => ViewModel.AddCoordinateResolutionCommand.ExecuteAsync(input));
    }

    private void RemoveCoordinateResolution_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.RemoveCoordinateResolution", async () =>
        {
            if (sender is Button button && button.CommandParameter is string resolution)
                await ViewModel.RemoveCoordinateResolutionCommand.ExecuteAsync(resolution);
        });

    private void RemoveCharacterResolution_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.RemoveCharacterResolution", async () =>
        {
            if (sender is Button button && button.CommandParameter is string resolution)
                await ViewModel.RemoveCharacterResolutionCommand.ExecuteAsync(resolution);
        });
}
