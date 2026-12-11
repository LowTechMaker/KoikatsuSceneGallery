using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.System;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Shared UI helpers for staging, picking, creating, and importing cards into
/// local collections across <see cref="Pages.AuthorsPage"/> and <see cref="Pages.AuthorDetailPage"/>.
/// </summary>
internal static class LocalSourceImportUi
{
    /// <summary>
    /// Marks our own drag so drop handlers can tell it from files dragged in
    /// from Explorer. The batch itself stays in the view model; the package
    /// carries only a token identifying it.
    /// </summary>
    public const string StagedBatchFormat = "KoikatsuSceneGallery/StagedLocalBatch";

    private const int MaxListedDuplicates = 12;
    private const int MaxRevealedFolders = 3;

    public static LocalSourceEntry? ResolveEntry(string? id)
        => string.IsNullOrEmpty(id)
            ? null
            : App.Services.GetRequiredService<LocalSourceRegistry>().Find(id);

    public static async Task<string[]> PickPngPathsAsync(XamlRoot xamlRoot)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add(".png");
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker,
            Win32Interop.GetWindowFromWindowId(xamlRoot.ContentIslandEnvironment.AppWindowId));

        var files = await picker.PickMultipleFilesAsync();
        return files.Select(file => file.Path).Where(path => !string.IsNullOrEmpty(path)).ToArray();
    }

    /// <summary>Flattens a drop into PNG paths, walking dropped folders.</summary>
    public static async Task<IReadOnlyList<string>> CollectDroppedPngPathsAsync(
        IReadOnlyList<IStorageItem> items)
    {
        var paths = new List<string>();
        foreach (var item in items)
        {
            switch (item)
            {
                case StorageFile file when !string.IsNullOrEmpty(file.Path):
                    paths.Add(file.Path);
                    break;

                case StorageFolder folder when !string.IsNullOrEmpty(folder.Path):
                    var folderPath = folder.Path;
                    paths.AddRange(await Task.Run(() =>
                    {
                        try
                        {
                            return Directory.EnumerateFiles(folderPath, "*.png", new EnumerationOptions
                            {
                                RecurseSubdirectories = true,
                                IgnoreInaccessible = true,
                            }).ToArray();
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            App.Services.GetRequiredService<IAppLogger>()
                                .LogError("LocalSources.EnumerateDroppedFolder", ex, folderPath);
                            return [];
                        }
                    }));
                    break;
            }
        }
        return paths;
    }

    public static async Task<LocalSourceEntry?> CreateSourceDialogAsync(
        XamlRoot xamlRoot,
        LocalImportViewModel viewModel)
    {
        var input = new TextBox
        {
            PlaceholderText = UiText.Get("LocalSources_NewSourceNamePlaceholder"),
            AcceptsReturn = false,
        };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = UiText.Get("LocalSources_NewSourceTitle"),
            Content = input,
            PrimaryButtonText = UiText.Get("LocalSources_NewSourceConfirm"),
            CloseButtonText = UiText.Get("LocalSources_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        if (await App.Services.GetRequiredService<IDialogService>().ShowAsync(dialog, "LocalSource.Create") != ContentDialogResult.Primary)
            return null;

        var name = input.Text.Trim();
        return name.Length == 0 ? null : viewModel.CreatePendingSource(name);
    }

    public static async Task ImportFilesDirectlyToAsync(
        LocalImportViewModel viewModel,
        IReadOnlyList<string> paths,
        LocalSourceEntry target)
    {
        if (paths.Count == 0 || viewModel.IsImporting)
            return;

        await viewModel.StageAsync(paths);
        if (viewModel.CanAssign)
            await viewModel.ImportStagedToAsync(target);
    }

    public static async Task ShowDuplicatesDialogAsync(XamlRoot? xamlRoot, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || xamlRoot is null)
            return;

        var names = paths.Select(Path.GetFileName).OfType<string>().ToArray();
        var listed = string.Join(Environment.NewLine, names.Take(MaxListedDuplicates));
        if (names.Length > MaxListedDuplicates)
        {
            listed += Environment.NewLine + UiText.Format(
                "LocalSources_Duplicates_More",
                names.Length - MaxListedDuplicates);
        }

        var body = new StackPanel { Spacing = 8, Width = 420 };
        body.Children.Add(new TextBlock
        {
            Text = UiText.Get("LocalSources_Duplicates_Body"),
            TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 260,
            Content = new TextBlock
            {
                Text = listed,
                IsTextSelectionEnabled = true,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                FontSize = 12,
            },
        });

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = UiText.Format("LocalSources_Duplicates_Title", paths.Count),
            Content = body,
            PrimaryButtonText = UiText.Get("LocalSources_Duplicates_OpenFolder"),
            CloseButtonText = UiText.Get("LocalSources_Edit_Close"),
            DefaultButton = ContentDialogButton.Close,
        };

        if (await App.Services.GetRequiredService<IDialogService>().ShowAsync(dialog, "LocalSource.Duplicates") == ContentDialogResult.Primary)
            await RevealAsync(paths);
    }

    private static async Task RevealAsync(IReadOnlyList<string> paths)
    {
        var folders = paths
            .GroupBy(Path.GetDirectoryName, StringComparer.OrdinalIgnoreCase)
            .Where(group => !string.IsNullOrEmpty(group.Key))
            .Take(MaxRevealedFolders);

        foreach (var folder in folders)
        {
            var options = new FolderLauncherOptions();
            foreach (var path in folder)
            {
                try
                {
                    options.ItemsToSelect.Add(await StorageFile.GetFileFromPathAsync(path));
                }
                catch (Exception)
                {
                    // Missing files shouldn't stop revealing the rest of the folder.
                }
            }
            await Launcher.LaunchFolderPathAsync(folder.Key!, options);
        }
    }
}
