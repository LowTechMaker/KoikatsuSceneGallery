using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;
using SceneGallery.PluginCore;

namespace KoikatsuSceneGallery.ViewModels;

public partial class SettingsViewModel
{
    [ObservableProperty]
    public partial bool HasSaveError { get; set; }

    /// <summary>The last save failure, in one line: what threw, why, and the file it could not write.</summary>
    [ObservableProperty]
    public partial string SaveErrorDetail { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        // Keep unsaved edits available for retry when revisiting this page.
        if (!HasSaveError)
        {
            var config = await _settingsService.LoadConfigAsync();
            Load(config);
        }
        await RefreshGameFolderStatusesAsync();
        await RefreshCacheUsageAsync();
    }

    public void Load(SettingsService.ConfigData config)
    {
        _isLoading = true;
        try
        {
            ReplaceCollection(FolderPaths, config.FolderPaths);
            ReplaceCollection(CharacterFolderPaths, config.CharacterFolderPaths);
            _sceneResolutions.ReplaceAll(config.AllowedResolutions);
            _characterResolutions.ReplaceAll(config.CharacterAllowedResolutions);
            ReplaceCollection(CoordinateFolderPaths, config.CoordinateFolderPaths);
            _coordinateResolutions.ReplaceAll(config.CoordinateAllowedResolutions);

            ResolutionFilterEnabled = config.ResolutionFilterEnabled;
            CharacterResolutionFilterEnabled = config.CharacterResolutionFilterEnabled;
            CoordinateResolutionFilterEnabled = config.CoordinateResolutionFilterEnabled;
            ShowFileNames = config.ShowFileNames;
            RatingSourceIndex = config.UseUserRatings ? 1 : 0;
            RatingFilter = RatingFilterRule.Parse(config.RatingFilter);
            RatingFilterEnabled = config.RatingFilterEnabled;
            ScrollToTopOnSort = config.ScrollToTopOnSort;
            DiscoverySpreadEnabled = config.DiscoverySpreadEnabled;
            PokerHandEnabled = config.PokerHandEnabled;
            DiscoveryHandPreset = config.DiscoveryHandPreset;
            UsageHistoryClearedAt = config.UsageHistoryClearedAt;
            GroupCollapseAnimationEnabled = config.GroupCollapseAnimationEnabled;
            InspectorVisible = config.InspectorVisible;
            SquareCorners = config.SquareCorners;
            CacheFolderPath = config.CacheFolderPath;

            ImportSubfolder = config.ImportSubfolder;
            LocalFolderName = config.LocalFolderName;
            KoikatsuGameFolder = config.KoikatsuGameFolder ?? string.Empty;
            KoikatsuSunshineGameFolder = config.KoikatsuSunshineGameFolder ?? string.Empty;
            ModInstallFolderName = config.ModInstallFolderName ?? "SceneGallery";
            ModUpdateAutoCheck = config.ModUpdateAutoCheck;
            ModUpdateBuiltInEnabled = config.ModUpdateBuiltInEnabled;
            ModUpdateUserSources = [.. (config.ModUpdateSources ?? []).Where(source => source is { Id.Length: > 0, Location.Length: > 0 } && !source.IsBuiltIn)];
            lock (_modUpdateSourceOrderSync)
            {
                _modUpdateSourceOrder = [.. (config.ModUpdateSourceOrder ?? [])
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.OrdinalIgnoreCase)];
            }
            lock (_modUpdateIgnoreSync)
            {
                _modUpdateIgnoredItems = [.. (config.ModUpdateIgnoredItems ?? [])
                    .Where(entry => entry is { Key.Length: > 0, DisplayName.Length: > 0 })
                    .DistinctBy(entry => entry.Key, ModUpdateIgnoreKey.Comparer)];
            }
            OnPropertyChanged(nameof(ModUpdateUserSources));
            ModUpdateGrouping = config.ModUpdateGrouping is { Length: > 0 } grouping ? grouping : "None";
            // Only the field name is logged when the token cannot be decrypted (another user or computer).
            ModUpdateGitHubToken = DpapiSecretProtector.Unprotect(config.ModUpdateGitHubToken, nameof(config.ModUpdateGitHubToken),
                message => _logger.LogError("Settings.Secret", new InvalidOperationException(message)), out _) ?? string.Empty;
            ArtworkSubfolderThreshold = config.ArtworkSubfolderThreshold;
            UseVisualSimilarity = config.UseVisualSimilarity;
            AutoImportIdentifiedPosts = config.AutoImportIdentifiedPosts;
            AuthorLiveTilesEnabled = config.AuthorLiveTilesEnabled;

            AuthorFolderFormat = config.AuthorFolderFormat;
            ArtworkFolderFormat = config.ArtworkFolderFormat;
            UnknownFolderName = config.UnknownFolderName;
            KoikatsuFolderName = config.KoikatsuFolderName;
            KoikatsuSunshineFolderName = config.KoikatsuSunshineFolderName;
            GFolderName = config.GFolderName;
            R18FolderName = config.R18FolderName;
            R18GFolderName = config.R18GFolderName;

            PluginAnalysisEnabled = config.PluginAnalysisEnabled;
            ModAnalysisEnabled = config.ModAnalysisEnabled;
            StudioCompanionEnabled = config.StudioCompanionEnabled;
            SelectedLanguage = config.Language;
            SelectedTheme = config.Theme;
            CacheLength = config.CacheLength;
            ThumbnailSize = config.ThumbnailSize;
            SauceNaoApiKey = config.SauceNaoApiKey;

            var hidden = config.HiddenNavItems;
            ShowGalleryNav = !hidden.Contains("gallery");
            ShowCharactersNav = !hidden.Contains("characters");
            ShowCoordinatesNav = !hidden.Contains("coordinates");
            var simpleHidden = SimpleModePolicy.Normalize(config.SimpleModeHiddenItems);
            SimpleModeHideLauncher = simpleHidden.Contains("home");
            SimpleModeHideRecommended = simpleHidden.Contains("recommended");
            SimpleModeHideAuthors = simpleHidden.Contains("authors");
            SimpleModeHideDiscovery = simpleHidden.Contains("discovery");
            SimpleModeHideTags = simpleHidden.Contains("tags");
            SimpleModeHideRating = simpleHidden.Contains("rating");
            SimpleModeHideUsage = simpleHidden.Contains("usage");
            SimpleModeHideAnalytics = simpleHidden.Contains("analytics");
            SimpleModeHideImport = simpleHidden.Contains("import");
            SimpleModeHideModUpdates = simpleHidden.Contains("modupdates");
            _simpleModeHiddenSnapshot = simpleHidden;
            SimpleModeEnabled = config.SimpleModeEnabled;

            BrowseOrigin = CardOriginSelection.Parse(config.BrowseOrigin);
        }
        finally
        {
            _isLoading = false;
        }

        OnPropertyChanged(nameof(CacheFolderDisplay));
    }

    private static void ReplaceCollection(ObservableCollection<string> target, IEnumerable<string> source)
    {
        target.Clear();
        foreach (var item in source)
            target.Add(item);
    }

    private void ScheduleSave()
    {
        StoreLatestSnapshot();
        _saver.Schedule();
    }

    private void StoreLatestSnapshot()
    {
        var snapshot = CaptureConfigSnapshot();
        lock (_snapshotLock)
            _pendingSnapshot = snapshot;
    }

    [RelayCommand]
    private Task SaveConfigAsync()
    {
        StoreLatestSnapshot();
        return _saver.FlushNowAsync();
    }

    /// <summary>
    /// Waits for every pending or in-flight configuration save to finish
    /// reaching disk. Safe to call repeatedly.
    /// </summary>
    public Task FlushAsync() => _saver.FlushAsync();

    private async Task PersistLatestSnapshotAsync(CancellationToken _)
    {
        SettingsService.ConfigData? config;
        lock (_snapshotLock)
        {
            config = _pendingSnapshot;
            _pendingSnapshot = null;
        }
        if (config is null) return;

        try
        {
            await _settingsService.SaveConfigAsync(config).ConfigureAwait(false);
            PublishSaveStatus(false, string.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError("Settings.SaveConfig", ex, _settingsService.ConfigPath);
            var detail = $"{ex.GetType().Name}: {ex.Message} — {_settingsService.ConfigPath}";
            // A process the user started from a sandbox cannot be fixed by retrying;
            // say what to do in their language, keep the technical line below it.
            var message = ex is SettingsSaveException { ProcessIsLimited: true }
                ? UiText.Get("Settings_SaveError_LimitedProcess") + Environment.NewLine + detail
                : detail;
            PublishSaveStatus(true, message);
        }
    }

    private void PublishSaveStatus(bool hasError, string detail)
    {
        if (HasSaveError == hasError && SaveErrorDetail == detail) return;
        var dispatcher = _getMainWindow()?.DispatcherQueue;
        if (dispatcher is not null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() =>
            {
                SaveErrorDetail = detail;
                HasSaveError = hasError;
            });
            return;
        }

        SaveErrorDetail = detail;
        HasSaveError = hasError;
    }

    private SettingsService.ConfigData CaptureConfigSnapshot() => new()
    {
        FolderPaths = [.. FolderPaths],
        CharacterFolderPaths = [.. CharacterFolderPaths],
        CoordinateFolderPaths = [.. CoordinateFolderPaths],
        ResolutionFilterEnabled = ResolutionFilterEnabled,
        AllowedResolutions = [.. AllowedResolutions],
        CharacterResolutionFilterEnabled = CharacterResolutionFilterEnabled,
        CharacterAllowedResolutions = [.. CharacterAllowedResolutions],
        CoordinateResolutionFilterEnabled = CoordinateResolutionFilterEnabled,
        CoordinateAllowedResolutions = [.. CoordinateAllowedResolutions],
        ShowFileNames = ShowFileNames,
        UseUserRatings = UseUserRatings,
        RatingFilter = RatingFilterRule.ToConfigValue(RatingFilter),
        RatingFilterEnabled = RatingFilterEnabled,
        ScrollToTopOnSort = ScrollToTopOnSort,
        DiscoverySpreadEnabled = DiscoverySpreadEnabled,
        PokerHandEnabled = PokerHandEnabled,
        DiscoveryHandPreset = DiscoveryHandPreset,
        UsageHistoryClearedAt = UsageHistoryClearedAt,
        GroupCollapseAnimationEnabled = GroupCollapseAnimationEnabled,
        InspectorVisible = InspectorVisible,
        SquareCorners = SquareCorners,
        CacheLength = CacheLength,
        ThumbnailSize = ThumbnailSize,
        PluginAnalysisEnabled = PluginAnalysisEnabled,
        ModAnalysisEnabled = ModAnalysisEnabled,
        StudioCompanionEnabled = StudioCompanionEnabled,
        CacheFolderPath = CacheFolderPath,
        SauceNaoApiKey = SauceNaoApiKey,
        Language = SelectedLanguage,
        Theme = SelectedTheme,
        ImportSubfolder = ImportSubfolder,
        LocalFolderName = LocalFolderName,
        KoikatsuGameFolder = KoikatsuGameFolder,
        KoikatsuSunshineGameFolder = KoikatsuSunshineGameFolder,
        ModInstallFolderName = ModInstallFolderName,
        ModUpdateAutoCheck = ModUpdateAutoCheck,
        ModUpdateBuiltInEnabled = ModUpdateBuiltInEnabled,
        ModUpdateSources = [.. ModUpdateUserSources],
        ModUpdateSourceOrder = GetModUpdateSourceOrder(),
        ModUpdateIgnoredItems = [.. GetIgnoredModUpdates()],
        ModUpdateGrouping = ModUpdateGrouping,
        ModUpdateGitHubToken = DpapiSecretProtector.Protect(ModUpdateGitHubToken.Trim()) ?? string.Empty,
        ArtworkSubfolderThreshold = (int)ArtworkSubfolderThreshold,
        UseVisualSimilarity = UseVisualSimilarity,
        AutoImportIdentifiedPosts = AutoImportIdentifiedPosts,
        AuthorLiveTilesEnabled = AuthorLiveTilesEnabled,
        SimpleModeEnabled = SimpleModeEnabled,
        SimpleModeHiddenItems = SimpleModePolicy.ToOrderedList(_simpleModeHiddenSnapshot),
        HiddenNavItems = GetHiddenNavItems(),
        BrowseOrigin = BrowseOrigin.ToConfigValue(),
        AuthorFolderFormat = AuthorFolderFormat,
        ArtworkFolderFormat = ArtworkFolderFormat,
        UnknownFolderName = UnknownFolderName,
        KoikatsuFolderName = KoikatsuFolderName,
        KoikatsuSunshineFolderName = KoikatsuSunshineFolderName,
        GFolderName = GFolderName,
        R18FolderName = R18FolderName,
        R18GFolderName = R18GFolderName
    };
}
