using System.Collections.ObjectModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SceneGallery.PluginSdk;
using Windows.System;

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

public sealed partial class SettingsPage
{
    public ObservableCollection<PluginListItem> PluginItems { get; } = [];

    public bool HasNoPlugins => PluginItems.Count == 0;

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
}
