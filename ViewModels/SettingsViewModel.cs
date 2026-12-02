using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace KoikatsuSceneGallery.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly IAppLogger _logger;
    private readonly ThumbnailCacheService _thumbnailCacheService;
    private readonly Func<MainWindow?> _getMainWindow;
    private readonly Func<GalleryViewModel?> _getGalleryViewModel;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly Lock _pendingSavesLock = new();
    private readonly HashSet<Task> _pendingSaves = [];

    [ObservableProperty]
    public partial bool HasSaveError { get; set; }

    /// <summary>The last save failure, in one line: what threw, why, and the file it could not write.</summary>
    [ObservableProperty]
    public partial string SaveErrorDetail { get; set; } = string.Empty;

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

    public ObservableCollection<string> FolderPaths { get; } = [];
    public ObservableCollection<string> CharacterFolderPaths { get; } = [];
    public ObservableCollection<string> CoordinateFolderPaths { get; } = [];
    public ObservableCollection<string> AllowedResolutions { get; } = [];
    public ObservableCollection<string> CharacterAllowedResolutions { get; } = [];
    public ObservableCollection<string> CoordinateAllowedResolutions { get; } = [];

    public bool HasNoFolders => FolderPaths.Count == 0;
    public bool HasNoCharacterFolders => CharacterFolderPaths.Count == 0;
    public bool HasNoCoordinateFolders => CoordinateFolderPaths.Count == 0;

    [ObservableProperty]
    public partial bool ResolutionFilterEnabled { get; set; }

    [ObservableProperty]
    public partial bool CharacterResolutionFilterEnabled { get; set; }

    [ObservableProperty]
    public partial bool CoordinateResolutionFilterEnabled { get; set; }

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

    [ObservableProperty]
    public partial bool IsRescanningMods { get; set; }

    [ObservableProperty]
    public partial string CacheFolderPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SauceNaoApiKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedLanguage { get; set; } = string.Empty;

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

    // ── Mods ───────────────────────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KoikatsuGameFolderDisplay), nameof(KoikatsuGameFolderStatus))]
    public partial string KoikatsuGameFolder { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KoikatsuSunshineGameFolderDisplay), nameof(KoikatsuSunshineGameFolderStatus))]
    public partial string KoikatsuSunshineGameFolder { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ModInstallFolderName { get; set; } = "SceneGallery";

    public string KoikatsuGameFolderDisplay => GameFolderDisplay(KoikatsuGameFolder);
    public string KoikatsuSunshineGameFolderDisplay => GameFolderDisplay(KoikatsuSunshineGameFolder);
    public string KoikatsuGameFolderStatus => GameFolderStatus(KoikatsuGameFolder);
    public string KoikatsuSunshineGameFolderStatus => GameFolderStatus(KoikatsuSunshineGameFolder);

    private static string GameFolderDisplay(string folder)
        => string.IsNullOrWhiteSpace(folder) ? UiText.Get("Settings_Mods_NotSet") : folder;

    // A folder without mods or BepInEx is most likely one level off; said, not refused.
    private static string GameFolderStatus(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return string.Empty;
        if (!Directory.Exists(folder)) return UiText.Get("Settings_Mods_FolderMissing");
        if (!Directory.Exists(Path.Combine(folder, "mods")) && !Directory.Exists(Path.Combine(folder, "BepInEx")))
            return UiText.Get("Settings_Mods_NotAGameFolder");
        return string.Empty;
    }

    partial void OnKoikatsuGameFolderChanged(string value)
    {
        if (!_isLoading) SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnKoikatsuSunshineGameFolderChanged(string value)
    {
        if (!_isLoading) SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnModInstallFolderNameChanged(string value)
    {
        if (!_isLoading) SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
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

    [ObservableProperty]
    public partial double ArtworkSubfolderThreshold { get; set; } = 1;

    // ── Navigation visibility ──────────────────────────────────
    [ObservableProperty]
    public partial bool ShowGalleryNav { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowCharactersNav { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowCoordinatesNav { get; set; } = true;

    /// <summary>
    /// Browsing without the classification and online features: the explore,
    /// rating, usage, tags, local-source and import nav entries hide and the
    /// home page's theme shelves keep only the usage-based ones. MainWindow
    /// follows <see cref="SimpleModeChanged"/>; <see cref="NavItemVisibilityChanged"/>
    /// does not fire for it, because the entries are hidden by policy, not by
    /// the user's per-page choice.
    /// </summary>
    [ObservableProperty]
    public partial bool SimpleModeEnabled { get; set; }

    /// <summary>
    /// The global online/local browse mode. Unlike the per-browser filters this
    /// one is persisted and fanned out to every gallery, so the title bar and
    /// the navigation pane agree with what the grids are showing.
    /// </summary>
    [ObservableProperty]
    public partial CardOriginSelection BrowseOrigin { get; set; } = CardOriginSelection.All;

    /// <summary>
    /// False when no platform plugin is installed. Set once at startup.
    /// </summary>
    public bool PlatformFilteringAvailable { get; set; } = true;

    /// <summary>
    /// The browse origin actually worth applying. Without a platform installed
    /// every card counts as not-local, so the stored choice would silently
    /// empty or not change the galleries. The stored value is deliberately left
    /// alone rather than reset, so reinstalling a plugin brings the user's own
    /// choice back.
    /// </summary>
    public CardOriginSelection EffectiveBrowseOrigin =>
        PlatformFilteringAvailable ? BrowseOrigin : CardOriginSelection.All;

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

    public string CacheFolderDisplay => string.IsNullOrWhiteSpace(CacheFolderPath)
        ? Services.ThumbnailCacheService.DefaultCacheFolder
        : CacheFolderPath;

    public event Action<bool, HashSet<string>>? ResolutionFilterChanged;
    public event Action<bool, HashSet<string>>? CharacterResolutionFilterChanged;
    public event Action<bool, HashSet<string>>? CoordinateResolutionFilterChanged;
    public event Action<bool>? ShowFileNamesChanged;
    public event Action<bool>? UseUserRatingsChanged;
    public event Action<bool>? PluginAnalysisEnabledChanged;
    public event Action<bool>? ModAnalysisEnabledChanged;
    public event Action<ThumbnailSizePreference>? ThumbnailSizeChanged;
    public event Action? SceneFolderPathsChanged;
    public event Action? CharacterFolderPathsChanged;
    public event Action? CoordinateFolderPathsChanged;
    public event Action<string, bool>? NavItemVisibilityChanged;
    public event Action<CardOriginSelection>? BrowseOriginChanged;
    /// <summary>Raised on the setter's thread when simple mode toggles; MainWindow enqueues to the UI thread.</summary>
    public event Action<bool>? SimpleModeChanged;
    /// <summary>Raised on the UI thread when <see cref="EffectiveRatingFilter"/> or the switch changed.</summary>
    public event Action? RatingFilterChanged;

    public SettingsViewModel(
        SettingsService settingsService,
        ThumbnailCacheService thumbnailCacheService,
        Func<MainWindow?> getMainWindow,
        Func<GalleryViewModel?> getGalleryViewModel,
        IAppLogger logger)
    {
        _settingsService = settingsService;
        _thumbnailCacheService = thumbnailCacheService;
        _getMainWindow = getMainWindow;
        _getGalleryViewModel = getGalleryViewModel;
        _logger = logger;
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

    partial void OnResolutionFilterEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        ResolutionFilterChanged?.Invoke(ResolutionFilterEnabled, [.. AllowedResolutions]);
    }

    partial void OnCharacterResolutionFilterEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        CharacterResolutionFilterChanged?.Invoke(CharacterResolutionFilterEnabled, [.. CharacterAllowedResolutions]);
    }

    partial void OnCoordinateResolutionFilterEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        CoordinateResolutionFilterChanged?.Invoke(CoordinateResolutionFilterEnabled, [.. CoordinateAllowedResolutions]);
    }

    partial void OnRatingFilterChanged(RatingSet value) => OnRatingFilterSettingChanged();
    partial void OnRatingFilterEnabledChanged(bool value) => OnRatingFilterSettingChanged();

    private void OnRatingFilterSettingChanged()
    {
        if (_isLoading) return;
        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        OnPropertyChanged(nameof(EffectiveRatingFilter));
        RatingFilterChanged?.Invoke();
    }

    partial void OnRatingSourceIndexChanged(int value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        UseUserRatingsChanged?.Invoke(UseUserRatings);
    }

    partial void OnShowFileNamesChanged(bool value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        ShowFileNamesChanged?.Invoke(value);
    }

    partial void OnScrollToTopOnSortChanged(bool value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    // No event: the discovery page reads this when it appends the next batch, so a change
    // takes effect on the next draw without disturbing cards that are already laid out.
    partial void OnDiscoverySpreadEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    // Unlike the spread toggle this one changes how many cards a draw yields, so
    // the page has to restart rather than pick it up on the next append.
    public event Action? PokerHandEnabledChanged;
    public event Action? DiscoveryHandPresetChanged;

    partial void OnPokerHandEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        PokerHandEnabledChanged?.Invoke();
    }

    partial void OnDiscoveryHandPresetChanged(DiscoveryHandPreset value)
    {
        OnPropertyChanged(nameof(DiscoveryHandPresetIndex));
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        DiscoveryHandPresetChanged?.Invoke();
    }

    public void SetUsageHistoryClearedAt(DateTimeOffset? value)
    {
        if (UsageHistoryClearedAt == value)
            return;

        UsageHistoryClearedAt = value;
        if (!_isLoading)
            SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    // No event: each browser reads this at the moment a group closes, so a
    // change takes effect on the next collapse without disturbing anything.
    partial void OnSquareCornersChanged(bool value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    // Every browser listens through PropertyChanged, so the pane follows in all of them.
    partial void OnInspectorVisibleChanged(bool value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnGroupCollapseAnimationEnabledChanged(bool value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnCacheLengthChanged(double value)
    {
        if (_isLoading)
            return;
        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnThumbnailSizeChanged(ThumbnailSizePreference value)
    {
        OnPropertyChanged(nameof(ThumbnailSizeIndex));
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        ThumbnailSizeChanged?.Invoke(value);
    }

    partial void OnPluginAnalysisEnabledChanged(bool value)
    {
        // Suppress while LoadAsync seeds the saved value — only react to the
        // user actually flipping the switch, not to opening the settings page.
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        PluginAnalysisEnabledChanged?.Invoke(value);
    }

    partial void OnModAnalysisEnabledChanged(bool value)
    {
        if (_isLoading) return;
        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        ModAnalysisEnabledChanged?.Invoke(value);
    }

    partial void OnSelectedLanguageChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedLanguageIndex));
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        ShowRestartHint = true;
    }

    partial void OnUseVisualSimilarityChanged(bool value)
    {
        if (!_isLoading)
            SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnAutoImportIdentifiedPostsChanged(bool value)
    {
        if (!_isLoading)
            SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnImportSubfolderChanged(string value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnLocalFolderNameChanged(string value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnArtworkSubfolderThresholdChanged(double value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnAuthorFolderFormatChanged(string value)
    {
        if (!_isLoading) SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnArtworkFolderFormatChanged(string value)
    {
        if (!_isLoading) SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnUnknownFolderNameChanged(string value)
    {
        if (!_isLoading) SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnKoikatsuFolderNameChanged(string value)
    {
        if (!_isLoading) SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnKoikatsuSunshineFolderNameChanged(string value)
    {
        if (!_isLoading) SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnGFolderNameChanged(string value)
    {
        if (!_isLoading) SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnR18FolderNameChanged(string value)
    {
        if (!_isLoading) SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnR18GFolderNameChanged(string value)
    {
        if (!_isLoading) SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }
    partial void OnBrowseOriginChanged(CardOriginSelection value)
    {
        if (_isLoading) return;
        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        BrowseOriginChanged?.Invoke(value);
    }

    partial void OnShowGalleryNavChanged(bool value) => OnNavVisibilityChanged("gallery", value);
    partial void OnShowCharactersNavChanged(bool value) => OnNavVisibilityChanged("characters", value);
    partial void OnShowCoordinatesNavChanged(bool value) => OnNavVisibilityChanged("coordinates", value);

    private void OnNavVisibilityChanged(string tag, bool value)
    {
        if (_isLoading) return;
        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        NavItemVisibilityChanged?.Invoke(tag, value);
    }

    partial void OnAuthorLiveTilesEnabledChanged(bool value)
    {
        if (_isLoading) return;
        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    partial void OnSimpleModeEnabledChanged(bool value)
    {
        if (_isLoading) return;
        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
        SimpleModeChanged?.Invoke(value);
    }

    partial void OnSauceNaoApiKeyChanged(string value)
    {
        if (_isLoading)
            return;

        SaveConfigAsync().Observe(_logger, "Settings.SaveConfig");
    }

    public async Task LoadAsync()
    {
        // Keep unsaved edits available for retry when revisiting this page.
        if (!HasSaveError)
        {
            var config = await _settingsService.LoadConfigAsync();
            Load(config);
        }
        await RefreshCacheUsageAsync();
    }

    public void Load(SettingsService.ConfigData config)
    {
        _isLoading = true;
        try
        {
            FolderPaths.Clear();
            foreach (var path in config.FolderPaths)
                FolderPaths.Add(path);

            CharacterFolderPaths.Clear();
            foreach (var path in config.CharacterFolderPaths)
                CharacterFolderPaths.Add(path);

            AllowedResolutions.Clear();
            foreach (var res in config.AllowedResolutions)
                AllowedResolutions.Add(res);

            CharacterAllowedResolutions.Clear();
            foreach (var res in config.CharacterAllowedResolutions)
                CharacterAllowedResolutions.Add(res);

            CoordinateFolderPaths.Clear();
            foreach (var path in config.CoordinateFolderPaths)
                CoordinateFolderPaths.Add(path);

            CoordinateAllowedResolutions.Clear();
            foreach (var res in config.CoordinateAllowedResolutions)
                CoordinateAllowedResolutions.Add(res);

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
            SelectedLanguage = config.Language;
            CacheLength = config.CacheLength;
            ThumbnailSize = config.ThumbnailSize;
            SauceNaoApiKey = config.SauceNaoApiKey;

            var hidden = config.HiddenNavItems;
            ShowGalleryNav = !hidden.Contains("gallery");
            ShowCharactersNav = !hidden.Contains("characters");
            ShowCoordinatesNav = !hidden.Contains("coordinates");
            SimpleModeEnabled = config.SimpleModeEnabled;

            BrowseOrigin = CardOriginSelection.Parse(config.BrowseOrigin);
        }
        finally
        {
            _isLoading = false;
        }

        OnPropertyChanged(nameof(CacheFolderDisplay));
    }

    private nint GetWindowHandle()
        => WindowNative.GetWindowHandle(
            _getMainWindow() ?? throw new InvalidOperationException("The main window is not available."));

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = GetWindowHandle();
        InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null && !FolderPaths.Contains(folder.Path))
        {
            FolderPaths.Add(folder.Path);
            await SaveConfigAsync();
        }
    }

    [RelayCommand]
    private async Task RemoveFolder(string path)
    {
        FolderPaths.Remove(path);
        await SaveConfigAsync();
    }

    [RelayCommand]
    private async Task AddCharacterFolderAsync()
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = GetWindowHandle();
        InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null && !CharacterFolderPaths.Contains(folder.Path))
        {
            CharacterFolderPaths.Add(folder.Path);
            await SaveConfigAsync();
        }
    }

    [RelayCommand]
    private async Task RemoveCharacterFolder(string path)
    {
        CharacterFolderPaths.Remove(path);
        await SaveConfigAsync();
    }

    [RelayCommand]
    private async Task AddCoordinateFolderAsync()
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = GetWindowHandle();
        InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null && !CoordinateFolderPaths.Contains(folder.Path))
        {
            CoordinateFolderPaths.Add(folder.Path);
            await SaveConfigAsync();
        }
    }

    [RelayCommand]
    private async Task RemoveCoordinateFolder(string path)
    {
        CoordinateFolderPaths.Remove(path);
        await SaveConfigAsync();
    }

    [RelayCommand]
    private async Task ChangeCacheFolderAsync()
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = GetWindowHandle();
        InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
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
    private void ScanMissingMetadata() => _getGalleryViewModel()?.ScanMissingMetadata();

    [RelayCommand]
    private void RescanMetadata() => _getGalleryViewModel()?.RescanAllMetadata();

    /// <summary>Reads the mods folders again, for mods added or removed outside the app.</summary>
    [RelayCommand]
    private async Task RescanMods()
    {
        var installed = App.Services.GetService<InstalledModService>();
        if (installed is null || IsRescanningMods) return;
        IsRescanningMods = true;
        try { await installed.RescanAsync(); }
        catch (Exception ex) { _logger.LogError("Mods.Rescan", ex); }
        finally { IsRescanningMods = false; }
    }

    [RelayCommand]
    private async Task AddResolution(string input)
    {
        var parsed = ResolutionOption.TryParse(input);
        if (parsed != null && !AllowedResolutions.Contains(parsed.ToString()))
        {
            AllowedResolutions.Add(parsed.ToString());
            await SaveConfigAsync();
            ResolutionFilterChanged?.Invoke(ResolutionFilterEnabled, [.. AllowedResolutions]);
        }
    }

    [RelayCommand]
    private async Task RemoveResolution(string resolution)
    {
        AllowedResolutions.Remove(resolution);
        await SaveConfigAsync();
        ResolutionFilterChanged?.Invoke(ResolutionFilterEnabled, [.. AllowedResolutions]);
    }

    [RelayCommand]
    private async Task AddCharacterResolution(string input)
    {
        var parsed = ResolutionOption.TryParse(input);
        if (parsed != null && !CharacterAllowedResolutions.Contains(parsed.ToString()))
        {
            CharacterAllowedResolutions.Add(parsed.ToString());
            await SaveConfigAsync();
            CharacterResolutionFilterChanged?.Invoke(CharacterResolutionFilterEnabled, [.. CharacterAllowedResolutions]);
        }
    }

    [RelayCommand]
    private async Task RemoveCharacterResolution(string resolution)
    {
        CharacterAllowedResolutions.Remove(resolution);
        await SaveConfigAsync();
        CharacterResolutionFilterChanged?.Invoke(CharacterResolutionFilterEnabled, [.. CharacterAllowedResolutions]);
    }

    [RelayCommand]
    private async Task AddCoordinateResolution(string input)
    {
        var parsed = ResolutionOption.TryParse(input);
        if (parsed != null && !CoordinateAllowedResolutions.Contains(parsed.ToString()))
        {
            CoordinateAllowedResolutions.Add(parsed.ToString());
            await SaveConfigAsync();
            CoordinateResolutionFilterChanged?.Invoke(CoordinateResolutionFilterEnabled, [.. CoordinateAllowedResolutions]);
        }
    }

    [RelayCommand]
    private async Task RemoveCoordinateResolution(string resolution)
    {
        CoordinateAllowedResolutions.Remove(resolution);
        await SaveConfigAsync();
        CoordinateResolutionFilterChanged?.Invoke(CoordinateResolutionFilterEnabled, [.. CoordinateAllowedResolutions]);
    }

    [RelayCommand]
    private Task SaveConfigAsync()
    {
        var task = SaveConfigCoreAsync();
        if (task.IsCompleted) return task;
        lock (_pendingSavesLock) _pendingSaves.Add(task);
        _ = task.ContinueWith(
            completed => { lock (_pendingSavesLock) _pendingSaves.Remove(completed); },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return task;
    }

    /// <summary>
    /// Waits for every in-flight configuration save (including saves queued behind
    /// the save lock) to finish reaching disk. Safe to call repeatedly.
    /// </summary>
    public async Task FlushAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_pendingSavesLock)
            {
                if (_pendingSaves.Count == 0) return;
                pending = [.. _pendingSaves];
            }
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    private async Task SaveConfigCoreAsync()
    {
        await _saveLock.WaitAsync();
        try
        {
            var config = new SettingsService.ConfigData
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
                CacheFolderPath = CacheFolderPath,
                SauceNaoApiKey = SauceNaoApiKey,
                Language = SelectedLanguage,
                ImportSubfolder = ImportSubfolder,
                LocalFolderName = LocalFolderName,
                KoikatsuGameFolder = KoikatsuGameFolder,
                KoikatsuSunshineGameFolder = KoikatsuSunshineGameFolder,
                ModInstallFolderName = ModInstallFolderName,
                ArtworkSubfolderThreshold = (int)ArtworkSubfolderThreshold,
                UseVisualSimilarity = UseVisualSimilarity,
                AutoImportIdentifiedPosts = AutoImportIdentifiedPosts,
                AuthorLiveTilesEnabled = AuthorLiveTilesEnabled,
                SimpleModeEnabled = SimpleModeEnabled,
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
            await _settingsService.SaveConfigAsync(config);
            SaveErrorDetail = string.Empty;
            HasSaveError = false;
        }
        catch (Exception ex)
        {
            _logger.LogError("Settings.SaveConfig", ex, _settingsService.ConfigPath);
            var detail = $"{ex.GetType().Name}: {ex.Message} — {_settingsService.ConfigPath}";
            // A process the user started from a sandbox cannot be fixed by retrying;
            // say what to do in their language, keep the technical line below it.
            SaveErrorDetail = ex is SettingsSaveException { ProcessIsLimited: true }
                ? UiText.Get("Settings_SaveError_LimitedProcess") + Environment.NewLine + detail
                : detail;
            HasSaveError = true;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private List<string> GetHiddenNavItems()
    {
        var list = new List<string>();
        if (!ShowGalleryNav) list.Add("gallery");
        if (!ShowCharactersNav) list.Add("characters");
        if (!ShowCoordinatesNav) list.Add("coordinates");
        return list;
    }
}
