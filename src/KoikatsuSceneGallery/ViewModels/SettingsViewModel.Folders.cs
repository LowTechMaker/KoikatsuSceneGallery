using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.Helpers;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace KoikatsuSceneGallery.ViewModels;

public partial class SettingsViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanManageCache))]
    public partial bool IsCacheBusy { get; set; }

    public bool CanManageCache => !IsCacheBusy;

    [ObservableProperty]
    public partial string CacheUsageText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CacheResultMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasCacheResult { get; set; }

    [ObservableProperty]
    public partial Microsoft.UI.Xaml.Controls.InfoBarSeverity CacheResultSeverity { get; set; }

    [ObservableProperty]
    public partial string CacheFolderPath { get; set; } = string.Empty;

    public string CacheFolderDisplay => string.IsNullOrWhiteSpace(CacheFolderPath)
        ? Services.ThumbnailCacheService.DefaultCacheFolder
        : CacheFolderPath;

    private readonly ObservableOptionList<string> _sceneResolutions = ResolutionOptionList.Create();
    private readonly ObservableOptionList<string> _characterResolutions = ResolutionOptionList.Create();
    private readonly ObservableOptionList<string> _coordinateResolutions = ResolutionOptionList.Create();

    public ObservableCollection<string> FolderPaths { get; } = [];
    public ObservableCollection<string> CharacterFolderPaths { get; } = [];
    public ObservableCollection<string> CoordinateFolderPaths { get; } = [];
    public ObservableCollection<string> AllowedResolutions => _sceneResolutions.Items;
    public ObservableCollection<string> CharacterAllowedResolutions => _characterResolutions.Items;
    public ObservableCollection<string> CoordinateAllowedResolutions => _coordinateResolutions.Items;

    public bool HasNoFolders => FolderPaths.Count == 0;
    public bool HasNoCharacterFolders => CharacterFolderPaths.Count == 0;
    public bool HasNoCoordinateFolders => CoordinateFolderPaths.Count == 0;

    [ObservableProperty]
    public partial bool ResolutionFilterEnabled { get; set; }

    [ObservableProperty]
    public partial bool CharacterResolutionFilterEnabled { get; set; }

    [ObservableProperty]
    public partial bool CoordinateResolutionFilterEnabled { get; set; }

    // ── Mods ───────────────────────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KoikatsuGameFolderDisplay))]
    public partial string KoikatsuGameFolder { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KoikatsuSunshineGameFolderDisplay))]
    public partial string KoikatsuSunshineGameFolder { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string KoikatsuGameFolderStatus { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string KoikatsuSunshineGameFolderStatus { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ModInstallFolderName { get; set; } = "SceneGallery";

    public string KoikatsuGameFolderDisplay => GameFolderDisplay(KoikatsuGameFolder);
    public string KoikatsuSunshineGameFolderDisplay => GameFolderDisplay(KoikatsuSunshineGameFolder);

    public event Action<bool, HashSet<string>>? ResolutionFilterChanged;
    public event Action<bool, HashSet<string>>? CharacterResolutionFilterChanged;
    public event Action<bool, HashSet<string>>? CoordinateResolutionFilterChanged;
    public event Action? SceneFolderPathsChanged;
    public event Action? CharacterFolderPathsChanged;
    public event Action? CoordinateFolderPathsChanged;

    private static string GameFolderDisplay(string folder)
        => string.IsNullOrWhiteSpace(folder) ? UiText.Get("Settings_Mods_NotSet") : folder;

    // A folder without mods or BepInEx is most likely one level off; said, not refused.
    private static string FormatGameFolderStatus(Services.Mods.GameFolderStatus status) => status switch
    {
        Services.Mods.GameFolderStatus.Missing => UiText.Get("Settings_Mods_FolderMissing"),
        Services.Mods.GameFolderStatus.NotAGameFolder => UiText.Get("Settings_Mods_NotAGameFolder"),
        _ => string.Empty,
    };

    private Task RefreshGameFolderStatusesAsync() => Task.WhenAll(
        RefreshGameFolderStatusAsync(isSunshine: false, KoikatsuGameFolder),
        RefreshGameFolderStatusAsync(isSunshine: true, KoikatsuSunshineGameFolder));

    private async Task RefreshGameFolderStatusAsync(bool isSunshine, string folder)
    {
        var status = string.IsNullOrWhiteSpace(folder)
            ? Services.Mods.GameFolderStatus.None
            : await Task.Run(() => Services.Mods.GameFolderValidation.Check(folder));
        var current = isSunshine ? KoikatsuSunshineGameFolder : KoikatsuGameFolder;
        if (!string.Equals(current, folder, StringComparison.Ordinal))
            return;
        var text = FormatGameFolderStatus(status);
        if (isSunshine)
            KoikatsuSunshineGameFolderStatus = text;
        else
            KoikatsuGameFolderStatus = text;
    }

    partial void OnKoikatsuGameFolderChanged(string value)
    {
        RefreshGameFolderStatusAsync(isSunshine: false, value).Observe(_logger, "Settings.CheckKoikatsuGameFolder");
        if (!_isLoading) ScheduleSave();
    }

    partial void OnKoikatsuSunshineGameFolderChanged(string value)
    {
        RefreshGameFolderStatusAsync(isSunshine: true, value).Observe(_logger, "Settings.CheckKoikatsuSunshineGameFolder");
        if (!_isLoading) ScheduleSave();
    }

    partial void OnModInstallFolderNameChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    [RelayCommand]
    private async Task PickKoikatsuGameFolderAsync()
    {
        if (await PickFolderPathAsync() is { } path) KoikatsuGameFolder = path;
    }

    [RelayCommand]
    private async Task PickKoikatsuSunshineGameFolderAsync()
    {
        if (await PickFolderPathAsync() is { } path) KoikatsuSunshineGameFolder = path;
    }

    [RelayCommand]
    private void ClearKoikatsuGameFolder() => KoikatsuGameFolder = string.Empty;

    [RelayCommand]
    private void ClearKoikatsuSunshineGameFolder() => KoikatsuSunshineGameFolder = string.Empty;

    private async Task<string?> PickFolderPathAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, GetWindowHandle());
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    partial void OnResolutionFilterEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
        NotifySceneResolutionsChanged();
    }

    partial void OnCharacterResolutionFilterEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
        NotifyCharacterResolutionsChanged();
    }

    partial void OnCoordinateResolutionFilterEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
        NotifyCoordinateResolutionsChanged();
    }

    private void NotifySceneResolutionsChanged()
        => ResolutionFilterChanged?.Invoke(ResolutionFilterEnabled, [.. AllowedResolutions]);

    private void NotifyCharacterResolutionsChanged()
        => CharacterResolutionFilterChanged?.Invoke(CharacterResolutionFilterEnabled, [.. CharacterAllowedResolutions]);

    private void NotifyCoordinateResolutionsChanged()
        => CoordinateResolutionFilterChanged?.Invoke(CoordinateResolutionFilterEnabled, [.. CoordinateAllowedResolutions]);

    private nint GetWindowHandle()
        => WindowNative.GetWindowHandle(
            _getMainWindow() ?? throw new InvalidOperationException("The main window is not available."));

    private async Task<Windows.Storage.StorageFolder?> PickFolderAsync()
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, GetWindowHandle());
        return await picker.PickSingleFolderAsync();
    }

    private async Task PickAndAddFolderAsync(ObservableCollection<string> target)
    {
        var folder = await PickFolderAsync();
        if (folder != null && !target.Contains(folder.Path))
        {
            target.Add(folder.Path);
            await SaveConfigAsync();
        }
    }

    private async Task RemoveFolderFromAsync(ObservableCollection<string> target, string path)
    {
        target.Remove(path);
        await SaveConfigAsync();
    }

    [RelayCommand]
    private Task AddFolderAsync() => PickAndAddFolderAsync(FolderPaths);

    [RelayCommand]
    private Task RemoveFolder(string path) => RemoveFolderFromAsync(FolderPaths, path);

    [RelayCommand]
    private Task AddCharacterFolderAsync() => PickAndAddFolderAsync(CharacterFolderPaths);

    [RelayCommand]
    private Task RemoveCharacterFolder(string path) => RemoveFolderFromAsync(CharacterFolderPaths, path);

    [RelayCommand]
    private Task AddCoordinateFolderAsync() => PickAndAddFolderAsync(CoordinateFolderPaths);

    [RelayCommand]
    private Task RemoveCoordinateFolder(string path) => RemoveFolderFromAsync(CoordinateFolderPaths, path);

    [RelayCommand]
    private async Task ChangeCacheFolderAsync()
    {
        var folder = await PickFolderAsync();
        if (folder != null)
        {
            CacheFolderPath = folder.Path;
            _thumbnailCacheService.SetCacheFolder(folder.Path);
            OnPropertyChanged(nameof(CacheFolderDisplay));
            await SaveConfigAsync();
            HasCacheResult = false;
            await RefreshCacheUsageAsync();
        }
    }

    [RelayCommand]
    private async Task ResetCacheFolderAsync()
    {
        CacheFolderPath = string.Empty;
        _thumbnailCacheService.SetCacheFolder(string.Empty);
        OnPropertyChanged(nameof(CacheFolderDisplay));
        await SaveConfigAsync();
        HasCacheResult = false;
        await RefreshCacheUsageAsync();
    }

    [RelayCommand]
    private async Task ClearCacheAsync()
    {
        if (IsCacheBusy) return;
        IsCacheBusy = true;
        HasCacheResult = false;
        try
        {
            var result = await _thumbnailCacheService.ClearCacheAsync();
            CacheResultSeverity = result.FailedCount == 0
                ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success
                : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning;
            CacheResultMessage = result.FailedCount == 0
                ? UiText.Format("Settings_CacheCleared", result.DeletedCount)
                : UiText.Format("Settings_CachePartiallyCleared", result.DeletedCount, result.FailedCount);
        }
        catch (Exception ex)
        {
            _logger.LogError("Settings.ClearCache", ex);
            CacheResultSeverity = Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error;
            CacheResultMessage = UiText.Get("Settings_CacheClearFailed");
        }
        finally
        {
            HasCacheResult = true;
            await UpdateCacheUsageAsync();
            IsCacheBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshCacheUsageAsync()
    {
        if (IsCacheBusy) return;
        IsCacheBusy = true;
        try { await UpdateCacheUsageAsync(); }
        finally { IsCacheBusy = false; }
    }

    private async Task UpdateCacheUsageAsync()
    {
        CacheUsageText = UiText.Get("Settings_CacheCalculating");
        try
        {
            var usage = await _thumbnailCacheService.GetCacheUsageAsync();
            string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
            double size = usage.Bytes;
            int unit = 0;
            while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
            CacheUsageText = UiText.Format("Settings_CacheUsage",
                $"{size:0.##} {units[unit]}", usage.FileCount);
        }
        catch (Exception ex)
        {
            _logger.LogError("Settings.MeasureCache", ex);
            CacheUsageText = UiText.Get("Settings_CacheUsageFailed");
        }
    }

    [RelayCommand]
    private Task AddResolution(string input)
        => _sceneResolutions.AddAsync(input, SaveConfigAsync, NotifySceneResolutionsChanged);

    [RelayCommand]
    private Task RemoveResolution(string resolution)
        => _sceneResolutions.RemoveAsync(resolution, SaveConfigAsync, NotifySceneResolutionsChanged);

    [RelayCommand]
    private Task AddCharacterResolution(string input)
        => _characterResolutions.AddAsync(input, SaveConfigAsync, NotifyCharacterResolutionsChanged);

    [RelayCommand]
    private Task RemoveCharacterResolution(string resolution)
        => _characterResolutions.RemoveAsync(resolution, SaveConfigAsync, NotifyCharacterResolutionsChanged);

    [RelayCommand]
    private Task AddCoordinateResolution(string input)
        => _coordinateResolutions.AddAsync(input, SaveConfigAsync, NotifyCoordinateResolutionsChanged);

    [RelayCommand]
    private Task RemoveCoordinateResolution(string resolution)
        => _coordinateResolutions.RemoveAsync(resolution, SaveConfigAsync, NotifyCoordinateResolutionsChanged);
}
