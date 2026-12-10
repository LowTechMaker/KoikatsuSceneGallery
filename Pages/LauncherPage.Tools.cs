using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KoikatsuSceneGallery.Pages;

/// <summary>
/// The launcher's modern parts (user request, 2026-12-02, "IllusionLaunchers is
/// rather dated"): play time, the run that just ended (what it saved, whether it
/// crashed and why), and the health check before a start.
/// </summary>
public sealed partial class LauncherPage
{
    // ------------------------------------------------------------ play time

    private void ShowStats()
    {
        var stats = _viewModel.Active?.Stats;
        if (stats is null || (stats.Sessions == 0 && stats.LastPlayed is null))
        {
            StatsText.Visibility = Visibility.Collapsed;
            return;
        }
        var parts = new List<string>();
        if (stats.TotalSeconds > 0) parts.Add(UiText.Format("Launcher_PlayedTotal", FormatDuration(TimeSpan.FromSeconds(stats.TotalSeconds))));
        if (stats.LastPlayed is { } last) parts.Add(UiText.Format("Launcher_LastPlayed", FormatWhen(last)));
        StatsText.Text = string.Join("  ·  ", parts);
        StatsText.Visibility = Visibility.Visible;
    }

    internal static string FormatDuration(TimeSpan length) => length.TotalHours >= 1
        ? UiText.Format("Launcher_DurationHours", (int)length.TotalHours, length.Minutes)
        : UiText.Format("Launcher_DurationMinutes", Math.Max(1, (int)Math.Round(length.TotalMinutes)));

    private static string FormatWhen(DateTimeOffset when)
    {
        var days = (DateTime.Today - when.LocalDateTime.Date).Days;
        return days switch
        {
            <= 0 => UiText.Get("Launcher_Today"),
            1 => UiText.Get("Launcher_Yesterday"),
            < 30 => UiText.Format("Launcher_DaysAgo", days),
            _ => when.LocalDateTime.ToString("d"),
        };
    }

    // ------------------------------------------------------------ the run that ended

    private void ShowSession()
    {
        var report = _viewModel.ActiveLastSession;
        if (report is null)
        {
            SessionBar.IsOpen = false;
            return;
        }

        var output = report.Output;
        var made = new List<string>();
        void Add(int count, string key)
        {
            if (count > 0) made.Add(UiText.Format(key, count));
        }
        Add(output.Scenes, "Launcher_MadeScenes");
        Add(output.Characters, "Launcher_MadeCharacters");
        Add(output.Outfits, "Launcher_MadeOutfits");
        Add(output.Screenshots, "Launcher_MadeScreenshots");
        var madeText = made.Count > 0 ? UiText.Format("Launcher_MadeList", string.Join(UiText.Get("Launcher_ListSeparator"), made)) : UiText.Get("Launcher_MadeNothing");

        if (report.Crashed)
        {
            SessionBar.Severity = InfoBarSeverity.Error;
            SessionBar.Title = report.ExitCode is { } code and not 0
                ? UiText.Format("Launcher_CrashedWithCode", code)
                : UiText.Get("Launcher_Crashed");
        }
        else
        {
            SessionBar.Severity = InfoBarSeverity.Success;
            SessionBar.Title = UiText.Format("Launcher_SessionEnded", FormatDuration(report.Length));
        }

        var message = madeText;
        if (report.Log is { HasProblems: true } log)
        {
            var sources = string.Join(UiText.Get("Launcher_ListSeparator"), log.TopSources.Take(3).Select(source => source.Source));
            message += "\n" + UiText.Format("Launcher_LogErrors", log.Fatals + log.Errors, sources);
            var details = new Button { Content = UiText.Get("Launcher_LogDetails") };
            details.Click += (_, _) => UiEventGuard.Run(_logger, "Launcher.LogSummary", () => ShowLogSummaryAsync(report));
            SessionBar.ActionButton = details;
        }
        else
        {
            SessionBar.ActionButton = null;
        }
        SessionBar.Message = message;

        SessionThumbs.Children.Clear();
        foreach (var path in output.Newest)
        {
            var image = new Image { Height = 64, Stretch = Stretch.Uniform };
            image.Source = new BitmapImage(new Uri(path)) { DecodePixelHeight = 128 };
            var button = new Button { Content = image, Padding = new Thickness(2), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            ToolTipService.SetToolTip(button, Path.GetFileName(path));
            AutomationProperties.SetName(button, Path.GetFileName(path));
            var folder = Path.GetDirectoryName(path)!;
            button.Click += (_, _) => LauncherPlatform.OpenFolder(folder);
            SessionThumbs.Children.Add(button);
        }
        SessionThumbs.Visibility = SessionThumbs.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Slides in once, when it first appears; later refreshes leave it still.
        if (!SessionBar.IsOpen) CardMotion.Entrance(SessionBar, -16, TimeSpan.Zero);
        SessionBar.IsOpen = true;
    }

    private void SessionBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton) _viewModel.DismissLastSession();
    }

    private async Task ShowLogSummaryAsync(SessionReport report)
    {
        if (report.Log is not { } log || _viewModel.State.Installs.FirstOrDefault(install => install.Id == report.InstallId) is not { } install) return;
        var mono = new FontFamily("Cascadia Mono, Consolas");
        var secondary = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var content = new StackPanel { Spacing = 12, MinWidth = 520 };
        content.Children.Add(new TextBlock
        {
            Text = UiText.Format("Launcher_LogCounts", log.Fatals, log.Errors, log.Warnings),
            TextWrapping = TextWrapping.Wrap,
        });

        if (log.TopSources.Count > 0)
        {
            content.Children.Add(Heading("Launcher_LogSources"));
            content.Children.Add(new TextBlock
            {
                Text = string.Join("\n", log.TopSources.Select(source => $"{source.Source}  ×{source.Count}")),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (log.Issues.Count > 0)
        {
            content.Children.Add(Heading("Launcher_LogFirstErrors"));
            foreach (var issue in log.Issues)
            {
                content.Children.Add(new TextBlock
                {
                    Text = $"[{issue.Level}] {issue.Source}: {issue.Message}" + (issue.Detail is { } detail ? "\n    " + detail : string.Empty),
                    FontFamily = mono,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                });
            }
        }

        content.Children.Add(new Expander
        {
            Header = UiText.Get("Launcher_LogTail"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new TextBlock
            {
                Text = string.Join("\n", log.Tail),
                FontFamily = mono,
                FontSize = 12,
                Foreground = secondary,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            },
        });

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = UiText.Get("Launcher_LogTitle"),
            Content = new ScrollViewer { Content = content, MaxHeight = 560 },
            PrimaryButtonText = UiText.Get("Launcher_OpenLog"),
            CloseButtonText = UiText.Get("Launcher_Close"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await _dialogs.ShowAsync(dialog, "Launcher.LogSummary") == ContentDialogResult.Primary)
            LauncherPlatform.OpenFolder(LogSummary.LogPath(install.Folder));

        static TextBlock Heading(string key) => new()
        {
            Text = UiText.Get(key),
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        };
    }

    // ------------------------------------------------------------ health

    private static string Describe(HealthFinding finding) => UiText.Format($"Health_{finding.Issue}", finding.Detail ?? string.Empty);

    /// <summary>
    /// A short card, not the whole list (user report: six conflicts filled the
    /// page): the worst finding, how many more, and a button to the full list.
    /// Closed, it stays closed until the findings change.
    /// </summary>
    private void ShowFindings()
    {
        if (!_viewModel.HasVisibleHealthFindings || _viewModel.WorstHealthFinding is not { } worst)
        {
            InstallProblemBar.IsOpen = false;
            return;
        }
        var findings = _viewModel.HealthFindings;
        InstallProblemBar.Severity = worst.Severity == HealthSeverity.Error ? InfoBarSeverity.Error : InfoBarSeverity.Warning;
        InstallProblemBar.Title = UiText.Format("Health_BarTitle", findings.Count);
        InstallProblemBar.Message = findings.Count == 1
            ? Describe(worst)
            : UiText.Format("Health_BarFirstAndMore", Describe(worst), findings.Count - 1);
        var all = new Button { Content = UiText.Get("Health_ShowAll") };
        all.Click += (_, _) => UiEventGuard.Run(_logger, "Launcher.FindingsDialog", () => ShowFindingsDialogAsync(_viewModel.HealthFindings));
        InstallProblemBar.ActionButton = all;
        InstallProblemBar.Tag = LauncherViewModel.FindingsSignature(findings);
        if (!InstallProblemBar.IsOpen) CardMotion.Entrance(InstallProblemBar, -16, TimeSpan.Zero);
        InstallProblemBar.IsOpen = true;
    }

    private void InstallProblemBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton) _viewModel.DismissCurrentHealthFindings();
    }

    private async Task ShowFindingsDialogAsync(IReadOnlyList<HealthFinding> findings)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = UiText.Get("Health_DialogTitle"),
            Content = findings.Count == 0
                ? new TextBlock { Text = UiText.Get("Health_AllGood"), TextWrapping = TextWrapping.Wrap }
                : FindingsList(findings),
            CloseButtonText = UiText.Get("Launcher_Close"),
            DefaultButton = ContentDialogButton.Close,
        };
        await _dialogs.ShowAsync(dialog, "Launcher.HealthFindings");
    }

    /// <summary>True to go ahead: nothing serious, or the user said start anyway.</summary>
    private async Task<bool> ConfirmLaunchAsync(LaunchSlot slot)
    {
        var evaluation = await _viewModel.EvaluatePreLaunchAsync(slot);
        ShowFindings();
        if (evaluation is null) return true;
        if (evaluation.Cancelled) return false;
        if (evaluation.AllFindings.Any(finding => finding.Issue == HealthIssue.AlreadyRunning))
        {
            ShowAlreadyRunningToast(slot);
            return false;
        }
        if (!evaluation.NeedsConfirmation) return true;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = UiText.Get("Health_ConfirmTitle"),
            Content = FindingsList(evaluation.OrderedForDialog),
            PrimaryButtonText = UiText.Get("Health_StartAnyway"),
            CloseButtonText = UiText.Get("LauncherInstalls_Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        return await _dialogs.ShowAsync(dialog, "Launcher.ConfirmLaunch") == ContentDialogResult.Primary;
    }

    private async Task ShowHealthDialogAsync()
    {
        var findings = await _viewModel.RunManualHealthCheckAsync();
        if (findings is null) return;
        await ShowFindingsDialogAsync(findings);
    }

    private static FrameworkElement FindingsList(IReadOnlyList<HealthFinding> findings)
    {
        var list = new StackPanel { Spacing = 10, MinWidth = 420 };
        foreach (var finding in findings)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new FontIcon
            {
                Glyph = finding.Severity == HealthSeverity.Error ? "" : "",
                FontSize = 16,
                Foreground = (Brush)Application.Current.Resources[finding.Severity == HealthSeverity.Error ? "SystemFillColorCriticalBrush" : "SystemFillColorCautionBrush"],
                VerticalAlignment = VerticalAlignment.Top,
            });
            var text = new TextBlock { Text = Describe(finding), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            list.Children.Add(row);
        }
        return new ScrollViewer { Content = list, MaxHeight = 420 };
    }

    // ------------------------------------------------------------ while it runs

    private FrameworkElement MinimizeSwitch()
    {
        var toggle = new ToggleSwitch
        {
            Header = UiText.Get("Launcher_MinimizeWhileRunning"),
            IsOn = _viewModel.State.MinimizeWhileRunning,
            Margin = new Thickness(10, 4, 0, 4),
        };
        toggle.Toggled += (_, _) =>
        {
            if (toggle.IsOn != _viewModel.State.MinimizeWhileRunning)
                _viewModel.SetMinimizeWhileRunningAsync(toggle.IsOn).Observe(_logger, "Launcher.MinimizeWhileRunning");
        };
        return toggle;
    }
}
