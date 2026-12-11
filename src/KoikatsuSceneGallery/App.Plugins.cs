using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery;

public partial class App
{
    private PluginService _pluginService = null!;

    private void InitializePluginHost()
    {
        _pluginService = new PluginService(
            _logger,
            Path.Combine(AppPaths.LocalFolder, AppFiles.PluginsFolder));
    }

    /// <summary>
    /// Once the plugins have loaded: the services built on them (online import, author
    /// posts, re-fetching), registered now that the capability lists are complete, then
    /// the readiness signal for the window and pages that looked for them earlier, then
    /// the update check, which asks the loaded plugins. Nothing here when the app closed
    /// in the meantime.
    /// </summary>
    private async Task CompletePluginStartupAsync(
        Task pluginLoad,
        SettingsViewModel settingsViewModel,
        CardStateService cardStates,
        ImportService importService,
        LocalImportViewModel localImportViewModel,
        ImportExecutionCoordinator executionCoordinator,
        DispatcherQueue dispatcherQueue,
        CancellationToken shutdownToken)
    {
        try
        {
            await pluginLoad;
        }
        catch (Exception ex)
        {
            _logger.LogError("Plugins", ex);
        }
        if (shutdownToken.IsCancellationRequested) return;

        try
        {
            AddPluginServices(settingsViewModel, cardStates, importService, localImportViewModel, executionCoordinator,
                dispatcherQueue);
        }
        catch (Exception ex)
        {
            _logger.LogError("Plugins.Services", ex);
        }
        finally
        {
            // Whatever happened: what waits on it shows what there is, never waits on.
            Services.GetRequiredService<PluginServicesReadiness>().MarkReady();
        }

        // The plugins' update check runs with the plugin and zipmod update check from here on: once now,
        // then with the daily check and the updates page's button, under the same activity and page.
        Services.GetRequiredService<ModUpdateService>().AttachAppPluginCheck(CheckAppPluginUpdatesAsync);
    }

    /// <summary>Checks SceneGallery's own plugins for newer versions; the plugin list (Settings) shows them too.</summary>
    private async Task<IReadOnlyList<AppPluginUpdate>> CheckAppPluginUpdatesAsync(CancellationToken ct)
    {
        var plugins = _pluginService.Plugins;
        var updates = await Task.Run(() => new PluginUpdateChecker(_logger).CheckUpdatesAsync(
            plugins,
            _pluginService.Capabilities.All<IUpdateSource>(),
            ct), ct).ConfigureAwait(false);
        if (updates.Count > 0) _pluginService.ApplyUpdateInfo(updates);
        var found = new List<AppPluginUpdate>();
        foreach (var plugin in plugins)
        {
            if (updates.TryGetValue(plugin.Id, out var info) && info.Version is { } version)
                found.Add(new AppPluginUpdate(plugin.Id, plugin.Name, plugin.Version, version, info.DownloadUrl, info.Changelog));
        }
        return found;
    }

    private Task<string?> ShowInputDialogAsync(
        DispatcherQueue dispatcherQueue,
        string title,
        string message,
        string? placeholder,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string?>();
        var reg = ct.Register(() => tcs.TrySetResult(null));

        if (!dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                var xamlRoot = _mainWindow?.Content?.XamlRoot;
                if (xamlRoot is null)
                {
                    tcs.TrySetResult(null);
                    return;
                }

                var textBox = new TextBox
                {
                    PlaceholderText = placeholder ?? "",
                    MinWidth = 360,
                };

                var dialog = new ContentDialog
                {
                    XamlRoot = xamlRoot,
                    Title = title,
                    Content = new StackPanel
                    {
                        Spacing = 12,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = message,
                                TextWrapping = TextWrapping.Wrap,
                            },
                            textBox,
                        },
                    },
                    PrimaryButtonText = UiText.Get("Common_OK"),
                    CloseButtonText = UiText.Get("Common_Cancel"),
                    DefaultButton = ContentDialogButton.Primary,
                };

                var result = await _dialogService.ShowAsync(dialog, "Plugin.TextInput", ct);
                var value = result == ContentDialogResult.Primary
                    ? textBox.Text?.Trim()
                    : null;
                tcs.TrySetResult(string.IsNullOrWhiteSpace(value) ? null : value);
            }
            catch (Exception ex)
            {
                _logger.LogError("Plugin.TextInput", ex);
                tcs.TrySetResult(null);
            }
            finally
            {
                await reg.DisposeAsync();
            }
        }))
        {
            reg.Dispose();
            tcs.TrySetResult(null);
        }

        return tcs.Task;
    }
}
