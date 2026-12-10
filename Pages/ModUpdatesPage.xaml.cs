using System.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace KoikatsuSceneGallery.Pages;

/// <summary>Newer BepInEx plugins and zipmods for the game folders; sources &amp; token live in Settings.</summary>
public sealed partial class ModUpdatesPage : Page
{
    private readonly IAppLogger _logger = App.Services.GetRequiredService<IAppLogger>();
    private readonly IDialogService _dialogs = App.Services.GetRequiredService<IDialogService>();
    private readonly SettingsViewModel _settings = App.Services.GetRequiredService<SettingsViewModel>();
    private bool _syncingGrouping;
    private bool _installFlowActive;

    public ModUpdatesPage()
    {
        ViewModel = new ModUpdatesViewModel(
            App.Services.GetRequiredService<ModUpdateService>(),
            _settings,
            DispatcherQueue);
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
    }

    public ModUpdatesViewModel ViewModel { get; }

    public bool CanCheck(bool busy) => !busy;

    public bool CanInstall(bool hasUpdates, bool busy) => hasUpdates && !busy;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.Attach();
        _syncingGrouping = true;
        GroupingBox.SelectedItem = GroupingBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag as string == ViewModel.Grouping.ToString());
        _syncingGrouping = false;
        ApplyGrouping();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.Detach();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ModUpdatesViewModel.IsGrouped)) ApplyGrouping();
    }

    /// <summary>The list shows the plain filtered rows, or the grouped view with a heading per group.</summary>
    private void ApplyGrouping()
    {
        object source = ViewModel.IsGrouped ? GroupedUpdates.View : ViewModel.VisibleUpdates;
        if (!ReferenceEquals(UpdatesList.ItemsSource, source)) UpdatesList.ItemsSource = source;
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ViewModel.FilterQuery = FilterBox.Text;
    }

    private void GroupingBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingGrouping) return;
        if (GroupingBox.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<ModUpdateGrouping>(tag, out var grouping))
            ViewModel.Grouping = grouping;
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
        => Frame?.Navigate(typeof(SettingsPage), "mod-updates");

    /// <summary>The warning's button: jumps straight into Settings → Mod Updates (focusing token on rate limit).</summary>
    private void ProblemsAction_Click(object sender, RoutedEventArgs e)
        => Frame?.Navigate(typeof(SettingsPage), ViewModel.IsRateLimited ? "mod-updates-token" : "mod-updates");

    private void Check_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(_logger, "ModUpdates.Check", ViewModel.CheckAsync);

    private void InstallAll_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(_logger, "ModUpdates.InstallAll", () => InstallAsync(null));

    private void InstallOne_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ModUpdateRow row) return;
        UiEventGuard.Run(_logger, "ModUpdates.Install", () => InstallAsync([row]));
    }

    private void IgnoreOne_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ModUpdateRow row) return;
        ViewModel.IgnoreRow(row);
        AppToast.Show(UiText.Format("ModUpdates_IgnoredToast", row.Name), InfoBarSeverity.Informational, key: "mod-updates-ignore");
    }

    private async Task InstallAsync(IReadOnlyList<ModUpdateRow>? rows)
    {
        if (_installFlowActive) return;
        var count = rows?.Count ?? ViewModel.InstallableRows.Count;
        if (count == 0) return;

        _installFlowActive = true;
        try
        {
            var running = await ViewModel.DetectRunningGamesAsync();
            if (running.Count > 0)
            {
                await ShowGameRunningWarningAsync(running);
                return;
            }

            var confirm = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = UiText.Get("ModUpdates_ConfirmTitle"),
                Content = new TextBlock { Text = UiText.Format("ModUpdates_ConfirmBody", count), TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = UiText.Get("ModUpdates_ConfirmInstall"),
                CloseButtonText = UiText.Get("ModUpdates_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await _dialogs.ShowAsync(confirm, "ModUpdates.Confirm") != ContentDialogResult.Primary) return;

            var result = await ViewModel.InstallAsync(rows);
            if (result.Refusal is { } refusal)
            {
                if (refusal == ModUpdateRefusal.GameRunning)
                    await ShowGameRunningWarningAsync(result.RunningProcesses ?? []);
                else
                    AppToast.Show(UiText.Get($"ModUpdates_Refused_{refusal}"), InfoBarSeverity.Warning, key: "mod-updates");
                return;
            }
            var failed = result.Outcomes.Where(outcome => !outcome.Succeeded).ToList();
            var installed = result.Outcomes.Count - failed.Count;
            // Cancelled from the activity list before anything finished: nothing to report.
            if (installed == 0 && failed.Count == 0) return;
            if (failed.Count == 0)
            {
                AppToast.Show(UiText.Format("ModUpdates_Installed", installed), InfoBarSeverity.Success, key: "mod-updates");
                return;
            }
            var report = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = UiText.Format("ModUpdates_FailedTitle", failed.Count),
                Content = new ScrollViewer
                {
                    MaxHeight = 360,
                    Content = new TextBlock
                    {
                        Text = string.Join(Environment.NewLine, failed.Select(outcome =>
                            $"{outcome.Candidate.Installed.FileName}: {outcome.Error}")),
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                    },
                },
                CloseButtonText = UiText.Get("ModUpdates_Close"),
                DefaultButton = ContentDialogButton.Close,
            };
            await _dialogs.ShowAsync(report, "ModUpdates.Failures");
        }
        finally
        {
            _installFlowActive = false;
        }
    }

    private Task ShowGameRunningWarningAsync(IReadOnlyList<string> running)
    {
        var body = running.Count > 0
            ? UiText.Format("ModUpdates_GameRunningBody", string.Join(", ", running))
            : UiText.Get("ModUpdates_Refused_GameRunning");
        var warning = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = UiText.Get("ModUpdates_GameRunningTitle"),
            Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = UiText.Get("ModUpdates_Close"),
            DefaultButton = ContentDialogButton.Close,
        };
        return _dialogs.ShowAsync(warning, "ModUpdates.GameRunning");
    }
}
