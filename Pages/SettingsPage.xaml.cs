using System.Collections.ObjectModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using SceneGallery.PluginSdk;
using Windows.System;
using KoikatsuSceneGallery.Controls;

namespace KoikatsuSceneGallery.Pages;

/// <summary>Display row for the Settings → Plugins list. Plain get-only class:
/// the XAML type-info generator rejects record init-setters on x:DataType types.</summary>
public sealed class PluginListItem(
    string id,
    string name,
    string version,
    string statusText,
    string? error,
    string? description,
    string filePath,
    string? updateText = null,
    string? downloadUrl = null,
    string? changelog = null)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Version { get; } = version;
    public bool HasVersion => !string.IsNullOrWhiteSpace(Version);
    public string StatusText { get; } = statusText;
    public string? Error { get; } = error;
    public bool HasError => Error != null;
    public string? Description { get; } = description;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public string FilePath { get; } = filePath;
    public bool UpdateAvailable => UpdateText is not null;
    public string? UpdateText { get; } = updateText;
    public string? DownloadUrl { get; } = downloadUrl;
    public bool HasDownloadUrl => !string.IsNullOrWhiteSpace(DownloadUrl);
    public string? Changelog { get; } = changelog;
    public bool HasChangelog => !string.IsNullOrWhiteSpace(Changelog);
}

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }

    public SettingsTabLoadState TabLoad { get; } = new();

    public GalleryViewModel GalleryViewModel => App.Services.GetRequiredService<GalleryViewModel>();

    public ObservableCollection<PluginListItem> PluginItems { get; } = [];

    public bool HasNoPlugins => PluginItems.Count == 0;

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

    public SettingsPage()
    {
        NavigationCacheMode = NavigationCacheMode.Required;
        ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
        RefreshPluginItems();
        App.Services.GetRequiredService<PluginService>().PluginsChanged += OnPluginsChanged;
        Loaded += (_, _) =>
        {
            App.Services.GetRequiredService<PluginService>().PluginsChanged -= OnPluginsChanged;
            App.Services.GetRequiredService<PluginService>().PluginsChanged += OnPluginsChanged;
            RefreshPluginItems();
            if (_pendingTarget is { } pending)
            {
                _pendingTarget = null;
                ShowTarget(pending);
            }
        };
        Unloaded += (_, _) => App.Services.GetRequiredService<PluginService>().PluginsChanged -= OnPluginsChanged;
    }

    private void OnPluginsChanged()
    {
        if (DispatcherQueue.HasThreadAccess)
            RefreshPluginItems();
        else
            DispatcherQueue.TryEnqueue(RefreshPluginItems);
    }

    private void RefreshPluginItems()
    {
        PluginItems.Clear();
        foreach (var p in App.Services.GetRequiredService<PluginService>().Plugins)
        {
            PluginItems.Add(new PluginListItem(
                p.Id,
                p.Name,
                p.Version == "?" ? "" : $"v{p.Version}",
                UiText.Get(p.Status == PluginStatus.Loaded ? "Plugins_StatusLoaded" : "Plugins_StatusFailed"),
                p.Error,
                p.Description,
                p.FilePath,
                p.AvailableVersion is not null
                    ? UiText.Format("Plugins_UpdateAvailable", p.AvailableVersion)
                    : null,
                p.AvailableDownloadUrl,
                p.Changelog));
        }
        Bindings.Update();
    }

    private void OpenPluginsFolder_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.OpenPluginsFolder", async () =>
        {
        // The folder may not exist yet on a build that shipped without plugins;
        // create it so the button always lands the user somewhere useful.
        var pluginService = App.Services.GetRequiredService<PluginService>();
        Directory.CreateDirectory(pluginService.PluginsDirectory);
        await Launcher.LaunchFolderPathAsync(pluginService.PluginsDirectory);
        });

    private void PluginItem_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.OpenPlugin", async () =>
        {
        if (sender is Button { CommandParameter: PluginListItem item })
            await ShowPluginSettingsDialogAsync(item);
        });

    private async Task ShowPluginSettingsDialogAsync(PluginListItem item)
    {
        var panel = new StackPanel { Spacing = 16, MinWidth = 420, MaxWidth = 720 };
        var pluginService = App.Services.GetRequiredService<PluginService>();
        var settingsStore = pluginService.SettingsFor(item.Id);
        var actions = pluginService.ActionsFor(item.Id);
        var editors = new Dictionary<string, FrameworkElement>();
        InfoBar? validationBar = null;

        if (item.HasDescription)
        {
            panel.Children.Add(new TextBlock
            {
                Text = item.Description,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        var details = new StackPanel { Spacing = 8 };
        details.Children.Add(BuildDetailRow(UiText.Get("Plugins_DetailStatus"), item.StatusText));

        if (item.HasVersion)
            details.Children.Add(BuildDetailRow(UiText.Get("Plugins_DetailVersion"), item.Version));

        details.Children.Add(BuildDetailRow(UiText.Get("Plugins_DetailPath"), item.FilePath));

        if (item.UpdateAvailable)
            details.Children.Add(BuildDetailRow(UiText.Get("Plugins_DetailUpdate"), item.UpdateText!));

        if (item.HasDownloadUrl)
            details.Children.Add(BuildDetailRow(UiText.Get("Plugins_DetailDownload"), item.DownloadUrl!));

        if (item.HasChangelog)
            details.Children.Add(BuildDetailRow(UiText.Get("Plugins_DetailChangelog"), item.Changelog!));

        if (item.HasError)
            details.Children.Add(BuildDetailRow(UiText.Get("Plugins_DetailError"), item.Error!));

        // Host-owned browser profiles the plugin signs in with (ADR-005).
        var profileSlots = pluginService.BrowserProfilesFor(item.Id);
        // SDK 2.1: slots whose plugin reports their sign-in get a status line.
        var accountSlots = pluginService.AccountStatusSlotsFor(item.Id);
        var accountLines = new List<AccountStatusLine>();
        var dialogClosed = new CancellationTokenSource();
        foreach (var slot in profileSlots)
        {
            details.Children.Add(BuildDetailRow(ProfileLabel(slot, profileSlots.Count), ProfileSummary(slot)));
            if (accountSlots.Contains(slot.Slot, StringComparer.OrdinalIgnoreCase))
            {
                var line = new AccountStatusLine(slot.Slot);
                line.Recheck.Click += (_, _) => CheckAccountStatusAsync(pluginService, item.Id, line, dialogClosed.Token)
                    .Observe(App.Services.GetRequiredService<IAppLogger>(), "Settings.AccountStatus");
                details.Children.Add(line.Row);
                accountLines.Add(line);
            }
        }

        void RefreshAccountStatus()
        {
            foreach (var line in accountLines)
                CheckAccountStatusAsync(pluginService, item.Id, line, dialogClosed.Token)
                    .Observe(App.Services.GetRequiredService<IAppLogger>(), "Settings.AccountStatus");
        }

        panel.Children.Add(details);

        var separableSlots = profileSlots.Where(s => s.AllowSeparate).ToList();
        if (separableSlots.Count > 0)
        {
            var restartBar = new InfoBar
            {
                IsOpen = false,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Message = UiText.Get("Plugins_ProfileRestartNeeded"),
            };
            foreach (var slot in separableSlots)
                panel.Children.Add(BuildSeparateProfileRow(pluginService, item.Id, slot, profileSlots.Count, () => restartBar.IsOpen = true));
            panel.Children.Add(restartBar);
        }

        if (settingsStore is not null && settingsStore.Definitions.Count > 0)
        {
            validationBar = NewErrorBar(panel);

            foreach (var setting in settingsStore.Definitions)
            {
                var editor = BuildSettingEditor(setting, settingsStore.Get(setting.Key));
                editors[setting.Key] = editor;
                panel.Children.Add(BuildSettingRow(setting, editor));
            }
        }

        // Buttons the plugin added (sign in, clear cache, open a page). They act
        // immediately; only the declared settings above wait for Save.
        foreach (var action in actions)
            panel.Children.Add(BuildActionRow(action, validationBar ??= NewErrorBar(panel), RefreshAccountStatus));

        // Host-owned rather than a plugin setting: the plugin answers for one
        // artwork at a time, and the library, the sidecars and the hours-long
        // run are the app's. Offered only by plugins that opted in.
        Controls.ArtworkRefetchPanel? refetchPanel = null;
        if (pluginService.Capabilities.ForPlugin<IArtworkSource>(item.Id).FirstOrDefault(source => source.CanRefresh) is { } refresher
            && App.Services.GetService<ArtworkRefetchService>() is { } refetch
            && refetch.IsAvailableFor(refresher.ProviderId))
        {
            refetchPanel = new Controls.ArtworkRefetchPanel(
                refetch, refresher.ProviderId, PlatformDisplayName.For(refresher.ProviderId));
            panel.Children.Add(new MenuFlyoutSeparator());
            panel.Children.Add(refetchPanel);
        }
        else if (editors.Count == 0 && !actions.Any() && separableSlots.Count == 0)
        {
            panel.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Informational,
                Title = UiText.Get("Plugins_NoSettingsTitle"),
                Message = UiText.Get("Plugins_NoSettingsMessage"),
            });
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = UiText.Format("Plugins_SettingsTitle", item.Name),
            Content = new ScrollViewer
            {
                Content = panel,
                MaxHeight = 620,
            },
            CloseButtonText = UiText.Get("Plugins_Close"),
            PrimaryButtonText = editors.Count > 0 ? UiText.Get("Plugins_Save") : "",
            DefaultButton = ContentDialogButton.Close,
        };

        if (settingsStore is not null && validationBar is not null)
        {
            dialog.PrimaryButtonClick += (_, args) =>
            {
                try
                {
                    foreach (var (key, editor) in editors)
                        settingsStore.SetFromUser(key, ReadSettingEditorValue(editor));
                }
                catch (Exception ex)
                {
                    validationBar.Message = ex.Message;
                    validationBar.IsOpen = true;
                    args.Cancel = true;
                }
            };
        }

        // The run outlives the dialog; the panel following it must not.
        if (refetchPanel is not null)
            dialog.Closed += (_, _) => refetchPanel.Detach();

        // Sign-in checks start with the dialog and stop with it. The token is
        // not handed to plugins (PluginService gives them their own), so
        // cancelling it here cannot run plugin code on the UI thread.
        if (accountLines.Count > 0)
        {
            dialog.Opened += (_, _) => RefreshAccountStatus();
            dialog.Closed += (_, _) => dialogClosed.Cancel();
        }

        try
        {
            await App.Services.GetRequiredService<IDialogService>().ShowAsync(dialog, "Settings.PluginSettings");
        }
        finally
        {
            dialogClosed.Cancel();
        }
    }

    /// <summary>
    /// The sign-in status line under a profile row: "Checking…", then the
    /// result, with a small button to check again. Touched on the UI thread only.
    /// </summary>
    private sealed class AccountStatusLine
    {
        public AccountStatusLine(string slot)
        {
            Slot = slot;
            Text = new TextBlock
            {
                Text = UiText.Get("Plugins_ProfileAccountChecking"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                IsTextSelectionEnabled = true,
            };
            Recheck = new Button
            {
                Content = UiText.Get("Plugins_ProfileAccountRecheck"),
                VerticalAlignment = VerticalAlignment.Center,
            };

            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            content.Children.Add(Text);
            content.Children.Add(Recheck);

            // Same columns as BuildDetailRow, so the line sits under the profile value.
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(content, 1);
            grid.Children.Add(content);
            Row = grid;
        }

        public string Slot { get; }
        public TextBlock Text { get; }
        public Button Recheck { get; }
        public FrameworkElement Row { get; }

        /// <summary>Bumped per check, so only the latest one writes its result.</summary>
        public int Generation { get; set; }
    }

    /// <summary>
    /// Runs one sign-in check for <paramref name="line"/>. Called and resumed on
    /// the UI thread: the await captures the dialog's dispatcher context, and
    /// PluginService does the plugin call on the thread pool. Never throws;
    /// fire-and-forget is safe.
    /// </summary>
    private static async Task CheckAccountStatusAsync(
        PluginService pluginService, string pluginId, AccountStatusLine line, CancellationToken dialogClosed)
    {
        if (dialogClosed.IsCancellationRequested) return;
        var generation = ++line.Generation;
        line.Text.Text = UiText.Get("Plugins_ProfileAccountChecking");
        line.Recheck.IsEnabled = false;

        AccountStatus? status;
        try
        {
            status = await pluginService.GetAccountStatusAsync(pluginId, line.Slot, dialogClosed);
        }
        catch (OperationCanceledException) when (dialogClosed.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Services.GetService<IAppLogger>()?.LogError("Settings.AccountStatus", ex);
            status = null;
        }

        if (dialogClosed.IsCancellationRequested || generation != line.Generation) return;
        line.Text.Text = AccountStatusText(status);
        line.Recheck.IsEnabled = true;
    }

    private static string AccountStatusText(AccountStatus? status)
    {
        if (status is null) return UiText.Get("Plugins_ProfileAccountUnknown");
        return status.State switch
        {
            AccountSignInState.SignedIn when !string.IsNullOrWhiteSpace(status.DisplayName)
                => UiText.Format("Plugins_ProfileAccountSignedInAs", status.DisplayName),
            AccountSignInState.SignedIn => UiText.Get("Plugins_ProfileAccountSignedIn"),
            AccountSignInState.SignedOut => UiText.Get("Plugins_ProfileAccountSignedOut"),
            _ => UiText.Get("Plugins_ProfileAccountUnknown"),
        };
    }

    private static FrameworkElement BuildDetailRow(string label, string value)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        });

        var valueBlock = new TextBlock
        {
            Text = value,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        Grid.SetColumn(valueBlock, 1);
        grid.Children.Add(valueBlock);

        return grid;
    }

    private static InfoBar NewErrorBar(Panel parent)
    {
        var bar = new InfoBar { IsOpen = false, IsClosable = false, Severity = InfoBarSeverity.Error };
        parent.Children.Add(bar);
        return bar;
    }

    private static string ProfileLabel(BrowserProfileSlotState slot, int slotCount)
        => slotCount > 1
            ? UiText.Format("Plugins_ProfileLabelSlot", slot.Slot)
            : UiText.Get("Plugins_ProfileLabel");

    private static string ProfileSummary(BrowserProfileSlotState slot)
    {
        if (slot.SharedWith.Count > 0)
        {
            var names = string.Join(UiText.Get("Plugins_ProfileNameSeparator"), slot.SharedWith);
            return UiText.Format("Plugins_ProfileShared", slot.ProfileId, names);
        }
        return UiText.Format(
            slot.IsSeparate ? "Plugins_ProfileOwn" : "Plugins_ProfileNotShared",
            slot.ProfileId);
    }

    /// <summary>
    /// "Separate sign-in" for a slot whose manifest allows it. Saved at once
    /// like the plugin's buttons; applied on restart because the plugin may
    /// already hold a lease on the current profile.
    /// </summary>
    private static FrameworkElement BuildSeparateProfileRow(
        PluginService pluginService, string pluginId, BrowserProfileSlotState slot, int slotCount, Action showRestart)
    {
        var header = UiText.Get("Plugins_ProfileSeparateHeader");
        if (slotCount > 1)
            header = $"{header} ({slot.Slot})";

        var toggle = new ToggleSwitch { IsOn = slot.IsSeparate };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, header);
        var errorText = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        toggle.Toggled += (_, _) =>
        {
            try
            {
                pluginService.SetBrowserProfileSeparate(pluginId, slot.Slot, toggle.IsOn);
                errorText.Visibility = Visibility.Collapsed;
                showRestart();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                errorText.Text = ex.Message;
                errorText.Visibility = Visibility.Visible;
            }
        };

        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock
        {
            Text = header,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        });
        panel.Children.Add(new TextBlock
        {
            Text = UiText.Get("Plugins_ProfileSeparateDesc"),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(toggle);
        panel.Children.Add(errorText);
        return panel;
    }

    /// <param name="afterRun">
    /// Called on the UI thread once the action has finished, successfully or
    /// not, so the sign-in lines reflect a Sign in / Sign out at once.
    /// </param>
    private static FrameworkElement BuildActionRow(PluginAction action, InfoBar errorBar, Action? afterRun = null)
    {
        var button = new Button
        {
            Content = action.ButtonText,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try
            {
                await action.RunAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                errorBar.Message = ex.Message;
                errorBar.IsOpen = true;
            }
            finally
            {
                button.IsEnabled = true;
            }
            afterRun?.Invoke();
        };

        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock
        {
            Text = action.Label,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        });
        if (!string.IsNullOrWhiteSpace(action.Description))
        {
            panel.Children.Add(new TextBlock
            {
                Text = action.Description,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
        }
        panel.Children.Add(button);
        return panel;
    }

    private static FrameworkElement BuildSettingRow(SettingDefinition setting, FrameworkElement editor)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock
        {
            Text = setting.Label,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        });

        if (!string.IsNullOrWhiteSpace(setting.Description))
        {
            panel.Children.Add(new TextBlock
            {
                Text = setting.Description,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
        }

        panel.Children.Add(editor);
        return panel;
    }

    private static FrameworkElement BuildSettingEditor(SettingDefinition setting, string? value)
    {
        return setting.Kind switch
        {
            SettingKind.Boolean => new ToggleSwitch
            {
                IsOn = bool.TryParse(value, out var isOn) && isOn,
            },
            SettingKind.Secret => new PasswordBox
            {
                Password = value ?? "",
                MinWidth = 320,
                HorizontalAlignment = HorizontalAlignment.Left,
            },
            SettingKind.Integer => new NumberBox
            {
                Value = double.TryParse(value, out var number) ? number : double.NaN,
                MinWidth = 180,
                HorizontalAlignment = HorizontalAlignment.Left,
            },
            _ => new TextBox
            {
                Text = value ?? "",
                MinWidth = 320,
                HorizontalAlignment = HorizontalAlignment.Left,
            },
        };
    }

    private static string? ReadSettingEditorValue(FrameworkElement editor)
    {
        return editor switch
        {
            ToggleSwitch toggle => toggle.IsOn.ToString(),
            NumberBox number => double.IsNaN(number.Value) ? null : ((int)number.Value).ToString(),
            PasswordBox passwordBox => passwordBox.Password,
            TextBox textBox => textBox.Text,
            _ => null,
        };
    }

    private bool _isLoaded;
    private SettingsTarget? _pendingTarget;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        EnsureCategories();
        AttachLauncherSettings();
        AttachModUpdateSettings();
        if (e.Parameter is "filters") SelectTab(SettingsSearchIndex.Filters);
        else if (e.Parameter is "plugins") SelectTab(SettingsSearchIndex.Plugins);
        else if (e.Parameter is "launcher") SelectTab(SettingsSearchIndex.Launcher);
        else if (e.Parameter is "mod-updates") OpenModUpdateSettings(focusToken: false);
        else if (e.Parameter is "mod-updates-token") OpenModUpdateSettings(focusToken: true);
        else if (e.Parameter is SettingsTarget target) ShowTarget(target);
        else if (_shownTab < 0) SelectTab(SettingsSearchIndex.General);

        if (!_isLoaded)
        {
            _isLoaded = true;
            UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.Navigate", ViewModel.LoadAsync);
        }
        else
        {
            UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.RefreshCache", async () =>
            {
                if (ViewModel.RefreshCacheUsageCommand.CanExecute(null))
                {
                    await ViewModel.RefreshCacheUsageCommand.ExecuteAsync(null);
                }
            });
        }
    }

    private const double NarrowWidth = UiMetrics.NarrowLayoutWidth;
    private bool _syncingCategory;

    private IReadOnlyList<KoikatsuSceneGallery.Controls.SettingsTab> Tabs =>
        SettingsTabs.Children.OfType<KoikatsuSceneGallery.Controls.SettingsTab>().ToArray();

    /// <summary>Fills the category list and drop-down from the tabs, once.</summary>
    private void EnsureCategories()
    {
        if (SettingsCategories.Items.Count > 0) return;
        foreach (var tab in Tabs)
        {
            SettingsCategories.Items.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                Padding = new Thickness(0, 6, 0, 6),
                Children =
                {
                    new FontIcon { Glyph = tab.Glyph, FontSize = 16 },
                    new TextBlock { Text = tab.Header, VerticalAlignment = VerticalAlignment.Center },
                },
            });
            SettingsCategoryPicker.Items.Add(tab.Header);
        }
    }

    private int _shownTab = -1;

    private void SelectTab(int index)
    {
        var tabs = Tabs;
        if (index < 0 || index >= tabs.Count) return;
        TabLoad.MarkLoaded(index);
        _syncingCategory = true;
        SettingsCategories.SelectedIndex = index;
        SettingsCategoryPicker.SelectedIndex = index;
        _syncingCategory = false;
        if (index == _shownTab) return;
        // The categories are a column, so the next one comes up from below, an
        // earlier one down from above (CardMotion.SwitchTab).
        var step = _shownTab >= 0 ? index - _shownTab : 0;
        _shownTab = index;
        for (var i = 0; i < tabs.Count; i++)
            tabs[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        KoikatsuSceneGallery.Controls.CardMotion.SwitchTab(tabs[index], step, vertical: true);
        if (index == SettingsSearchIndex.Launcher)
            FillLauncherSettings();
    }

    private void SettingsCategories_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingCategory && SettingsCategories.SelectedIndex >= 0) SelectTab(SettingsCategories.SelectedIndex);
    }

    private void SettingsCategoryPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingCategory && SettingsCategoryPicker.SelectedIndex >= 0) SelectTab(SettingsCategoryPicker.SelectedIndex);
    }

    /// <summary>Wide: the list on the left. Narrow: a drop-down above the content.</summary>
    private void SettingsBody_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < NarrowWidth;
        CategoryColumn.Width = narrow ? new GridLength(0) : new GridLength(200);
        SettingsBody.ColumnSpacing = narrow ? 0 : 24;
        SettingsCategories.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        SettingsCategoryPicker.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SettingsSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        var candidates = SettingsSearchIndex.Entries.Select(entry =>
        {
            var label = UiText.Get(entry.LabelKey);
            var description = entry.DescriptionKey is { } key ? UiText.Get(key) : "";
            if (description == entry.DescriptionKey) description = "";
            var suggestion = new SettingsSuggestion(label, UiText.Get(SettingsSearchIndex.TabKeys[entry.Tab]), entry.Tab);
            return new PaletteCandidate<SettingsSuggestion>(label, [description], PaletteCategory.Setting, suggestion);
        });
        sender.ItemsSource = CommandPaletteRanker.Rank(sender.Text, candidates, perCategory: 10, total: 10)
            .Select(ranked => ranked.Payload).ToList();
    }

    private void SettingsSearch_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        // Enter without picking takes the best match, which is what was typed for.
        var chosen = args.ChosenSuggestion as SettingsSuggestion
            ?? (sender.ItemsSource as IReadOnlyList<SettingsSuggestion>)?.FirstOrDefault();
        if (chosen is null) return;
        ShowTarget(new SettingsTarget(chosen.Tab, chosen.Label));
    }

    /// <summary>
    /// Opens the tab <paramref name="target"/> is on and scrolls its card or
    /// heading into view, briefly outlined so the eye lands on it.
    /// </summary>
    /// <remarks>
    /// Found by its label, the text the user just picked in the palette: the
    /// cards carry no names, and x:Uid does not survive compilation.
    /// </remarks>
    internal void ShowTarget(SettingsTarget target)
    {
        SelectTab(target.Tab);
        if (string.IsNullOrEmpty(target.Label)) return;
        if (target.Tab < 0 || target.Tab >= Tabs.Count) return;
        var item = Tabs[target.Tab];

        void Reveal()
        {
            var card = VisualTreeSearch.FindDescendant<CommunityToolkit.WinUI.Controls.SettingsCard>(
                item, c => c.Header as string == target.Label);
            FrameworkElement? found = card;
            found ??= VisualTreeSearch.FindDescendant<TextBlock>(item, t => t.Text == target.Label);
            if (found is null) return;
            found.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.25, AnimationDesired = true });
            if (card is null) return;
            card.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
            card.BorderThickness = new Thickness(2);
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = AppTiming.SettingsHighlight;
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                card.ClearValue(Control.BorderBrushProperty);
                card.ClearValue(Control.BorderThicknessProperty);
            };
            timer.Start();
        }

        // The tab's content is created when it is first shown, so wait for it.
        if (item.Content is FrameworkElement { IsLoaded: true }) DispatcherQueue.TryEnqueue(Reveal);
        else if (item.Content is FrameworkElement content)
        {
            void OnLoaded(object s, RoutedEventArgs e)
            {
                content.Loaded -= OnLoaded;
                DispatcherQueue.TryEnqueue(Reveal);
            }

            content.Loaded += OnLoaded;
        }
        else
        {
            _pendingTarget = target;
        }
    }

    private void RemoveFolder_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.RemoveFolder", async () =>
        {
            if (sender is Button button && button.CommandParameter is string path)
                await ViewModel.RemoveFolderCommand.ExecuteAsync(path);
        });

    private void RemoveCharacterFolder_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.RemoveCharacterFolder", async () =>
        {
            if (sender is Button button && button.CommandParameter is string path)
                await ViewModel.RemoveCharacterFolderCommand.ExecuteAsync(path);
        });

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

    private void RemoveCoordinateFolder_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.RemoveCoordinateFolder", async () =>
        {
            if (sender is Button button && button.CommandParameter is string path)
                await ViewModel.RemoveCoordinateFolderCommand.ExecuteAsync(path);
        });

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

    private void ClearCache_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.ClearCache", async () =>
            await ViewModel.ClearCacheCommand.ExecuteAsync(null));

    private void LayoutMigration_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.LayoutMigration", async () =>
            await Controls.LayoutMigrationDialog.ShowAsync(XamlRoot));

    private void RestartApp_Click(object sender, RoutedEventArgs e)
    {
        Microsoft.Windows.AppLifecycle.AppInstance.Restart(string.Empty);
    }
}

/// <summary>Where on the settings page to open: a tab, and optionally the label of a card or heading on it.</summary>
public sealed record SettingsTarget(int Tab, string? Label = null);

/// <summary>A row in the settings page's search suggestions.</summary>
public sealed record SettingsSuggestion(string Label, string TabName, int Tab)
{
    public string Display => $"{Label}  ·  {TabName}";
}
