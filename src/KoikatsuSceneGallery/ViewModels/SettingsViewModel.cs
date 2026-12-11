using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.ViewModels;

public partial class SettingsViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DefaultSaveDebounce = TimeSpan.FromMilliseconds(250);

    private readonly SettingsService _settingsService;
    private readonly IAppLogger _logger;
    private readonly ThumbnailCacheService _thumbnailCacheService;
    private readonly Func<MainWindow?> _getMainWindow;
    private readonly Func<GalleryViewModel?> _getGalleryViewModel;
    private readonly Func<InstalledModService?>? _getInstalledModService;
    private readonly Lock _snapshotLock = new();
    private SettingsService.ConfigData? _pendingSnapshot;
    private readonly AsyncDebouncedSaver _saver;

    [ObservableProperty]
    public partial bool ShowFileNames { get; set; } = true;

    /// <summary>0 = platform ratings, 1 = the user's own; bound to the settings combo box by index.</summary>
    [ObservableProperty]
    public partial int RatingSourceIndex { get; set; }

    public bool UseUserRatings => RatingSourceIndex == 1;

    /// <summary>
    /// The rating filter for the whole app, chosen in the title bar. Like the
    /// browse origin it is persisted and pushed into every place that shows
    /// scene cards; read <see cref="EffectiveRatingFilter"/>, not this.
    /// </summary>
    [ObservableProperty]
    public partial RatingSet RatingFilter { get; set; } = RatingSet.All;

    /// <summary>Rating filtering at all (the settings switch). Off: nothing is filtered and the title bar control is hidden.</summary>
    [ObservableProperty]
    public partial bool RatingFilterEnabled { get; set; } = true;

    /// <summary>The filter to apply: <see cref="RatingFilter"/>, or All while filtering is switched off.</summary>
    public RatingSet EffectiveRatingFilter => RatingFilterRule.Effective(RatingFilterEnabled, RatingFilter);

    [ObservableProperty]
    public partial bool ScrollToTopOnSort { get; set; } = true;

    /// <summary>Spread look-alike cards apart in the random discovery grid instead of drawing them straight.</summary>
    [ObservableProperty]
    public partial bool DiscoverySpreadEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool PokerHandEnabled { get; set; }

    [ObservableProperty]
    public partial DiscoveryHandPreset DiscoveryHandPreset { get; set; } = DiscoveryHandPreset.PokerSuit;

    public int DiscoveryHandPresetIndex
    {
        get => (int)DiscoveryHandPreset;
        set { if (value >= 0) DiscoveryHandPreset = DiscoveryHandPresetExtensions.FromIndex(value); }
    }

    /// <summary>
    /// Timestamp when the user last cleared usage history and Recently Played,
    /// kept so clearing does not erase recommendation play stats in CardStateStore.
    /// </summary>
    public DateTimeOffset? UsageHistoryClearedAt { get; private set; }

    [ObservableProperty]
    public partial bool GroupCollapseAnimationEnabled { get; set; } = true;

    /// <summary>Square corners instead of WinUI's rounded ones; applied at the next start.</summary>
    [ObservableProperty]
    public partial bool SquareCorners { get; set; }

    /// <summary>Whether the details pane beside a grid of cards is shown (Ctrl+I).</summary>
    [ObservableProperty]
    public partial bool InspectorVisible { get; set; } = true;

    [ObservableProperty]
    public partial double CacheLength { get; set; } = AppLimits.DefaultCacheLength;

    [ObservableProperty]
    public partial ThumbnailSizePreference ThumbnailSize { get; set; } = ThumbnailSizePreference.Medium;

    /// <summary>The thumbnail size as the settings page's combo box index (small, medium, large).</summary>
    public int ThumbnailSizeIndex
    {
        get => (int)ThumbnailSize;
        set { if (value >= 0) ThumbnailSize = (ThumbnailSizePreference)value; }
    }

    [ObservableProperty]
    public partial bool PluginAnalysisEnabled { get; set; }

    /// <summary>Missing-mod check in the card details (see <see cref="SettingsService.ConfigData.ModAnalysisEnabled"/>).</summary>
    [ObservableProperty]
    public partial bool ModAnalysisEnabled { get; set; } = true;

    /// <summary>The Studio companion index and inbox (see <see cref="SettingsService.ConfigData.StudioCompanionEnabled"/>).</summary>
    [ObservableProperty]
    public partial bool StudioCompanionEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool IsRescanningMods { get; set; }

    [ObservableProperty]
    public partial string SauceNaoApiKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedLanguage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedTheme { get; set; } = string.Empty;

    public int SelectedThemeIndex
    {
        get => SelectedTheme switch
        {
            "light" => 1,
            "dark" => 2,
            _ => 0
        };
        set
        {
            if (value is < 0 or > 2)
                return;
            SelectedTheme = value switch
            {
                1 => "light",
                2 => "dark",
                _ => string.Empty
            };
        }
    }

    // Match the language picker order. An empty language code means system default;
    // binding an empty ComboBoxItem.Tag through SelectedValue can leave no selection.
    public int SelectedLanguageIndex
    {
        get => SelectedLanguage switch
        {
            "en-US" => 1,
            "zh-Hans" => 2,
            "zh-Hant" => 3,
            _ => 0
        };
        set
        {
            // Ignore the transient deselection while WinUI initializes the items.
            if (value is < 0 or > 3)
                return;
            SelectedLanguage = value switch
            {
                1 => "en-US",
                2 => "zh-Hans",
                3 => "zh-Hant",
                _ => string.Empty
            };
        }
    }

    [ObservableProperty]
    public partial bool ShowRestartHint { get; set; }

    [ObservableProperty]
    public partial string ImportSubfolder { get; set; } = AppFiles.DefaultImportSubfolder;

    [ObservableProperty]
    public partial string LocalFolderName { get; set; } = "Local";

    [ObservableProperty]
    public partial double ArtworkSubfolderThreshold { get; set; } = 1;

    [ObservableProperty]
    public partial bool AuthorLiveTilesEnabled { get; set; } = true;

    // ── Experimental ────────────────────────────────────────────
    [ObservableProperty]
    public partial bool UseVisualSimilarity { get; set; }

    [ObservableProperty]
    public partial bool AutoImportIdentifiedPosts { get; set; } = true;

    [ObservableProperty]
    public partial string AuthorFolderFormat { get; set; } = "{name} ({id})";

    [ObservableProperty]
    public partial string ArtworkFolderFormat { get; set; } = "{title} ({id})";

    [ObservableProperty]
    public partial string UnknownFolderName { get; set; } = "Unknown";

    [ObservableProperty]
    public partial string KoikatsuFolderName { get; set; } = "Koikatsu";

    [ObservableProperty]
    public partial string KoikatsuSunshineFolderName { get; set; } = "KoikatsuSunshine";

    [ObservableProperty]
    public partial string GFolderName { get; set; } = "G";

    [ObservableProperty]
    public partial string R18FolderName { get; set; } = "R-18";

    [ObservableProperty]
    public partial string R18GFolderName { get; set; } = "R-18G";

    // Suppresses the restart hint and save while LoadAsync seeds the initial value.
    private bool _isLoading;

    public event Action<bool>? ShowFileNamesChanged;
    public event Action<bool>? UseUserRatingsChanged;
    public event Action<bool>? PluginAnalysisEnabledChanged;
    public event Action<bool>? ModAnalysisEnabledChanged;
    public event Action<bool>? StudioCompanionEnabledChanged;
    public event Action<ThumbnailSizePreference>? ThumbnailSizeChanged;
    /// <summary>Raised when the user switches the app theme ("light", "dark", or empty for system default).</summary>
    public event Action<string>? ThemeChanged;
    /// <summary>Raised on the UI thread when <see cref="EffectiveRatingFilter"/> or the switch changed.</summary>
    public event Action? RatingFilterChanged;

    // Unlike the spread toggle this one changes how many cards a draw yields, so
    // the page has to restart rather than pick it up on the next append.
    public event Action? PokerHandEnabledChanged;
    public event Action? DiscoveryHandPresetChanged;

    public SettingsViewModel(
        SettingsService settingsService,
        ThumbnailCacheService thumbnailCacheService,
        Func<MainWindow?> getMainWindow,
        Func<GalleryViewModel?> getGalleryViewModel,
        IAppLogger logger)
        : this(settingsService, thumbnailCacheService, getMainWindow, getGalleryViewModel, logger, saveDebounce: null, getInstalledModService: null)
    {
    }

    internal SettingsViewModel(
        SettingsService settingsService,
        ThumbnailCacheService thumbnailCacheService,
        Func<MainWindow?> getMainWindow,
        Func<GalleryViewModel?> getGalleryViewModel,
        IAppLogger logger,
        Func<InstalledModService?>? getInstalledModService)
        : this(settingsService, thumbnailCacheService, getMainWindow, getGalleryViewModel, logger, saveDebounce: null, getInstalledModService)
    {
    }

    internal SettingsViewModel(
        SettingsService settingsService,
        ThumbnailCacheService thumbnailCacheService,
        Func<MainWindow?> getMainWindow,
        Func<GalleryViewModel?> getGalleryViewModel,
        IAppLogger logger,
        TimeSpan? saveDebounce,
        Func<InstalledModService?>? getInstalledModService = null)
    {
        _settingsService = settingsService;
        _thumbnailCacheService = thumbnailCacheService;
        _getMainWindow = getMainWindow;
        _getGalleryViewModel = getGalleryViewModel;
        _logger = logger;
        _getInstalledModService = getInstalledModService;
        _saver = new AsyncDebouncedSaver(
            PersistLatestSnapshotAsync,
            saveDebounce ?? DefaultSaveDebounce,
            ex => _logger.LogError("Settings.SaveConfig", ex, _settingsService.ConfigPath));
        FolderPaths.CollectionChanged += (_, e) =>
        {
            OnPropertyChanged(nameof(HasNoFolders));
            if (!_isLoading && e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                SceneFolderPathsChanged?.Invoke();
        };
        CharacterFolderPaths.CollectionChanged += (_, e) =>
        {
            OnPropertyChanged(nameof(HasNoCharacterFolders));
            if (!_isLoading && e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                CharacterFolderPathsChanged?.Invoke();
        };
        CoordinateFolderPaths.CollectionChanged += (_, e) =>
        {
            OnPropertyChanged(nameof(HasNoCoordinateFolders));
            if (!_isLoading && e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                CoordinateFolderPathsChanged?.Invoke();
        };
    }

    partial void OnRatingFilterChanged(RatingSet value) => OnRatingFilterSettingChanged();
    partial void OnRatingFilterEnabledChanged(bool value) => OnRatingFilterSettingChanged();

    private void OnRatingFilterSettingChanged()
    {
        if (_isLoading) return;
        ScheduleSave();
        OnPropertyChanged(nameof(EffectiveRatingFilter));
        RatingFilterChanged?.Invoke();
    }

    partial void OnRatingSourceIndexChanged(int value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
        UseUserRatingsChanged?.Invoke(UseUserRatings);
    }

    partial void OnShowFileNamesChanged(bool value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
        ShowFileNamesChanged?.Invoke(value);
    }

    partial void OnScrollToTopOnSortChanged(bool value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
    }

    // No event: the discovery page reads this when it appends the next batch, so a change
    // takes effect on the next draw without disturbing cards that are already laid out.
    partial void OnDiscoverySpreadEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
    }

    partial void OnPokerHandEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
        PokerHandEnabledChanged?.Invoke();
    }

    partial void OnDiscoveryHandPresetChanged(DiscoveryHandPreset value)
    {
        OnPropertyChanged(nameof(DiscoveryHandPresetIndex));
        if (_isLoading)
            return;

        ScheduleSave();
        DiscoveryHandPresetChanged?.Invoke();
    }

    public void SetUsageHistoryClearedAt(DateTimeOffset? value)
    {
        if (UsageHistoryClearedAt == value)
            return;

        UsageHistoryClearedAt = value;
        if (!_isLoading)
            ScheduleSave();
    }

    // No event: each browser reads this at the moment a group closes, so a
    // change takes effect on the next collapse without disturbing anything.
    partial void OnSquareCornersChanged(bool value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
    }

    // Every browser listens through PropertyChanged, so the pane follows in all of them.
    partial void OnInspectorVisibleChanged(bool value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
    }

    partial void OnGroupCollapseAnimationEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
    }

    partial void OnCacheLengthChanged(double value)
    {
        if (_isLoading)
            return;
        ScheduleSave();
    }

    partial void OnThumbnailSizeChanged(ThumbnailSizePreference value)
    {
        OnPropertyChanged(nameof(ThumbnailSizeIndex));
        if (_isLoading)
            return;

        ScheduleSave();
        ThumbnailSizeChanged?.Invoke(value);
    }

    partial void OnPluginAnalysisEnabledChanged(bool value)
    {
        // Suppress while LoadAsync seeds the saved value — only react to the
        // user actually flipping the switch, not to opening the settings page.
        if (_isLoading)
            return;

        ScheduleSave();
        PluginAnalysisEnabledChanged?.Invoke(value);
    }

    partial void OnModAnalysisEnabledChanged(bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
        ModAnalysisEnabledChanged?.Invoke(value);
    }

    partial void OnStudioCompanionEnabledChanged(bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
        StudioCompanionEnabledChanged?.Invoke(value);
    }

    partial void OnSelectedLanguageChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedLanguageIndex));
        if (_isLoading)
            return;

        ScheduleSave();
        ShowRestartHint = true;
    }

    partial void OnSelectedThemeChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedThemeIndex));
        if (_isLoading)
            return;

        ScheduleSave();
        ThemeChanged?.Invoke(value);
    }

    partial void OnUseVisualSimilarityChanged(bool value)
    {
        if (!_isLoading)
            ScheduleSave();
    }

    partial void OnAutoImportIdentifiedPostsChanged(bool value)
    {
        if (!_isLoading)
            ScheduleSave();
    }

    partial void OnImportSubfolderChanged(string value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
    }

    partial void OnLocalFolderNameChanged(string value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
    }

    partial void OnArtworkSubfolderThresholdChanged(double value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
    }

    partial void OnAuthorFolderFormatChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    partial void OnArtworkFolderFormatChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    partial void OnUnknownFolderNameChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    partial void OnKoikatsuFolderNameChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    partial void OnKoikatsuSunshineFolderNameChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    partial void OnGFolderNameChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    partial void OnR18FolderNameChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    partial void OnR18GFolderNameChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    partial void OnAuthorLiveTilesEnabledChanged(bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
    }

    partial void OnSauceNaoApiKeyChanged(string value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
    }

    [RelayCommand]
    private void ScanMissingMetadata() => _getGalleryViewModel()?.ScanMissingMetadata();

    [RelayCommand]
    private void RescanMetadata() => _getGalleryViewModel()?.RescanAllMetadata();

    /// <summary>Reads the mods folders again, for mods added or removed outside the app.</summary>
    [RelayCommand]
    private async Task RescanMods()
    {
        var installed = _getInstalledModService?.Invoke();
        if (installed is null || IsRescanningMods) return;
        IsRescanningMods = true;
        try { await installed.RescanAsync(); }
        catch (Exception ex) { _logger.LogError("Mods.Rescan", ex); }
        finally { IsRescanningMods = false; }
    }

    public void Dispose() => _saver.Dispose();
}
