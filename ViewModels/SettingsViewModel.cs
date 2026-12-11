using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;
using SceneGallery.PluginCore;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace KoikatsuSceneGallery.ViewModels;

public partial class SettingsViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DefaultSaveDebounce = TimeSpan.FromMilliseconds(250);

    private readonly SettingsService _settingsService;
    private readonly IAppLogger _logger;
    private readonly ThumbnailCacheService _thumbnailCacheService;
    private readonly Func<MainWindow?> _getMainWindow;
    private readonly Func<GalleryViewModel?> _getGalleryViewModel;
    private readonly Lock _snapshotLock = new();
    private SettingsService.ConfigData? _pendingSnapshot;
    private readonly AsyncDebouncedSaver _saver;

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
    public partial string CacheFolderPath { get; set; } = string.Empty;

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
        if (!_isLoading) ScheduleSave();
    }

    partial void OnKoikatsuSunshineGameFolderChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    partial void OnModInstallFolderNameChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    // ── Plugin and zipmod updates ───────────────────────────────
    /// <summary>See <see cref="SettingsService.ConfigData.ModUpdateAutoCheck"/>.</summary>
    [ObservableProperty]
    public partial bool ModUpdateAutoCheck { get; set; } = false;

    /// <summary>See <see cref="SettingsService.ConfigData.ModUpdateBuiltInEnabled"/>.</summary>
    [ObservableProperty]
    public partial bool ModUpdateBuiltInEnabled { get; set; } = true;

    /// <summary>The plain GitHub token; encrypted only when written to the config (see <see cref="SettingsService.ConfigData.ModUpdateGitHubToken"/>).</summary>
    [ObservableProperty]
    public partial string ModUpdateGitHubToken { get; set; } = string.Empty;

    /// <summary>The sources the user added; the built-in one is not in this list (<see cref="GetModUpdateSources"/> adds it).</summary>
    public IReadOnlyList<ModUpdateSource> ModUpdateUserSources { get; private set; } = [];

    private readonly Lock _modUpdateIgnoreSync = new();
    private readonly Lock _modUpdateSourceOrderSync = new();
    private List<ModUpdateIgnoreEntry> _modUpdateIgnoredItems = [];
    private List<string> _modUpdateSourceOrder = [];

    /// <summary>Raised when a setting that changes which sources are checked, or how, changed.</summary>
    public event Action? ModUpdateSettingsChanged;

    public IReadOnlyList<ModUpdateIgnoreEntry> GetIgnoredModUpdates()
    {
        lock (_modUpdateIgnoreSync) return [.. _modUpdateIgnoredItems];
    }

    public bool IsModUpdateIgnored(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        lock (_modUpdateIgnoreSync) return _modUpdateIgnoredItems.Any(entry => ModUpdateIgnoreKey.Comparer.Equals(entry.Key, key));
    }

    public bool IgnoreModUpdate(ModUpdateIgnoreEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Key)) return false;
        lock (_modUpdateIgnoreSync)
        {
            if (_modUpdateIgnoredItems.Any(existing => ModUpdateIgnoreKey.Comparer.Equals(existing.Key, entry.Key)))
                return false;
            _modUpdateIgnoredItems.Add(entry);
        }
        if (!_isLoading)
        {
            ScheduleSave();
            ModUpdateSettingsChanged?.Invoke();
        }
        return true;
    }

    public bool UnignoreModUpdate(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        bool removed;
        lock (_modUpdateIgnoreSync)
        {
            removed = _modUpdateIgnoredItems.RemoveAll(entry => ModUpdateIgnoreKey.Comparer.Equals(entry.Key, key)) > 0;
        }
        if (!removed) return false;
        if (!_isLoading)
        {
            ScheduleSave();
            ModUpdateSettingsChanged?.Invoke();
        }
        return true;
    }

    /// <summary>Every source in check priority order (highest first).</summary>
    public IReadOnlyList<ModUpdateSource> GetModUpdateSources()
    {
        ModUpdateSource[] all = [ModUpdateSource.BuiltIn with { Enabled = ModUpdateBuiltInEnabled }, .. ModUpdateUserSources];
        List<string> order;
        lock (_modUpdateSourceOrderSync)
        {
            if (_modUpdateSourceOrder.Count == 0) return all;
            order = [.. _modUpdateSourceOrder];
        }

        var byId = all.ToDictionary(source => source.Id, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<ModUpdateSource>(all.Length);
        foreach (var id in order)
        {
            if (byId.Remove(id, out var source)) ordered.Add(source);
        }
        foreach (var remaining in all)
        {
            if (byId.ContainsKey(remaining.Id)) ordered.Add(remaining);
        }
        return ordered;
    }

    /// <summary>Adds a source unless one with the same kind and location is already there.</summary>
    public bool AddModUpdateSource(ModUpdateSourceKind kind, string location)
    {
        location = location.Trim();
        if (location.Length == 0) return false;
        if (GetModUpdateSources().Any(source => source.Kind == kind
                && string.Equals(source.Location, location, StringComparison.OrdinalIgnoreCase)))
            return false;
        var added = new ModUpdateSource(Guid.NewGuid().ToString("N"), kind, location);
        ModUpdateUserSources = [.. ModUpdateUserSources, added];
        lock (_modUpdateSourceOrderSync)
        {
            if (_modUpdateSourceOrder.Count > 0) _modUpdateSourceOrder.Add(added.Id);
        }
        OnModUpdateSourcesChanged();
        return true;
    }

    public void RemoveModUpdateSource(string id)
    {
        if (ModUpdateUserSources.All(source => source.Id != id)) return;
        ModUpdateUserSources = [.. ModUpdateUserSources.Where(source => source.Id != id)];
        lock (_modUpdateSourceOrderSync)
        {
            _modUpdateSourceOrder.RemoveAll(existing => string.Equals(existing, id, StringComparison.OrdinalIgnoreCase));
        }
        OnModUpdateSourcesChanged();
    }

    public bool MoveModUpdateSource(string id, int delta)
    {
        if (delta == 0 || string.IsNullOrWhiteSpace(id)) return false;
        var current = GetModUpdateSources().Select(source => source.Id).ToList();
        var index = current.FindIndex(existing => string.Equals(existing, id, StringComparison.OrdinalIgnoreCase));
        var targetIndex = index + delta;
        if (index < 0 || targetIndex < 0 || targetIndex >= current.Count) return false;
        var item = current[index];
        current.RemoveAt(index);
        current.Insert(targetIndex, item);
        return ReorderModUpdateSources(current);
    }

    public bool ReorderModUpdateSources(IReadOnlyList<string> orderedIds)
    {
        List<string> validIds = [ModUpdateSource.BuiltInId, .. ModUpdateUserSources.Select(source => source.Id)];
        var validSet = new HashSet<string>(validIds, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<string>(validIds.Count);

        foreach (var id in orderedIds)
        {
            if (validSet.Contains(id) && seen.Add(id)) normalized.Add(id);
        }
        foreach (var id in validIds)
        {
            if (seen.Add(id)) normalized.Add(id);
        }

        var currentOrder = GetModUpdateSources().Select(source => source.Id).ToList();
        if (currentOrder.SequenceEqual(normalized, StringComparer.OrdinalIgnoreCase)) return false;

        lock (_modUpdateSourceOrderSync)
        {
            _modUpdateSourceOrder = normalized;
        }
        OnModUpdateSourcesChanged();
        return true;
    }

    private List<string> GetModUpdateSourceOrder()
    {
        lock (_modUpdateSourceOrderSync) return [.. _modUpdateSourceOrder];
    }

    public void SetModUpdateSourceEnabled(string id, bool enabled)
    {
        if (id == ModUpdateSource.BuiltInId) { ModUpdateBuiltInEnabled = enabled; return; }
        if (ModUpdateUserSources.FirstOrDefault(source => source.Id == id) is not { } found || found.Enabled == enabled) return;
        ModUpdateUserSources = [.. ModUpdateUserSources.Select(source => source.Id == id ? source with { Enabled = enabled } : source)];
        OnModUpdateSourcesChanged();
    }

    private void OnModUpdateSourcesChanged()
    {
        OnPropertyChanged(nameof(ModUpdateUserSources));
        if (_isLoading) return;
        ScheduleSave();
        ModUpdateSettingsChanged?.Invoke();
    }

    partial void OnModUpdateAutoCheckChanged(bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
        ModUpdateSettingsChanged?.Invoke();
    }

    partial void OnModUpdateBuiltInEnabledChanged(bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
        ModUpdateSettingsChanged?.Invoke();
    }

    partial void OnModUpdateGitHubTokenChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    /// <summary>See <see cref="SettingsService.ConfigData.ModUpdateGrouping"/>.</summary>
    [ObservableProperty]
    public partial string ModUpdateGrouping { get; set; } = "None";

    partial void OnModUpdateGroupingChanged(string value)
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
    /// Browsing without the selected sections: hides the pages checked in the
    /// simple-mode list and adjusts the home page and mod-update checks
    /// accordingly. MainWindow, HomePage and HomeStats follow
    /// <see cref="SimpleModeChanged"/>; <see cref="NavItemVisibilityChanged"/>
    /// does not fire for it, because the entries are hidden by simple-mode
    /// policy rather than the navigation-tab toggles.
    /// </summary>
    [ObservableProperty]
    public partial bool SimpleModeEnabled { get; set; }

    [ObservableProperty]
    public partial bool SimpleModeHideLauncher { get; set; }

    [ObservableProperty]
    public partial bool SimpleModeHideRecommended { get; set; }

    [ObservableProperty]
    public partial bool SimpleModeHideAuthors { get; set; }

    [ObservableProperty]
    public partial bool SimpleModeHideDiscovery { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideTags { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideRating { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideUsage { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideAnalytics { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideImport { get; set; } = true;

    [ObservableProperty]
    public partial bool SimpleModeHideModUpdates { get; set; }

    private volatile HashSet<string> _simpleModeHiddenSnapshot = SimpleModePolicy.Normalize(null);

    /// <summary>
    /// Thread-safe check of whether <paramref name="tag"/> is currently hidden by simple mode.
    /// </summary>
    public bool IsSimpleModeHidden(string tag)
        => SimpleModePolicy.IsHidden(SimpleModeEnabled, _simpleModeHiddenSnapshot, tag);

    /// <summary>
    /// Which section to open at startup (or when leaving a newly hidden launcher).
    /// </summary>
    public string SimpleModeStartPage
        => SimpleModePolicy.StartPage(SimpleModeEnabled, _simpleModeHiddenSnapshot);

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
    public event Action<bool>? StudioCompanionEnabledChanged;
    public event Action<ThumbnailSizePreference>? ThumbnailSizeChanged;
    public event Action? SceneFolderPathsChanged;
    public event Action? CharacterFolderPathsChanged;
    public event Action? CoordinateFolderPathsChanged;
    public event Action<string, bool>? NavItemVisibilityChanged;
    public event Action<CardOriginSelection>? BrowseOriginChanged;
    /// <summary>Raised on the setter's thread when simple mode toggles; MainWindow enqueues to the UI thread.</summary>
    public event Action<bool>? SimpleModeChanged;
    /// <summary>Raised when the user switches the app theme ("light", "dark", or empty for system default).</summary>
    public event Action<string>? ThemeChanged;
    /// <summary>Raised on the UI thread when <see cref="EffectiveRatingFilter"/> or the switch changed.</summary>
    public event Action? RatingFilterChanged;

    public SettingsViewModel(
        SettingsService settingsService,
        ThumbnailCacheService thumbnailCacheService,
        Func<MainWindow?> getMainWindow,
        Func<GalleryViewModel?> getGalleryViewModel,
        IAppLogger logger)
        : this(settingsService, thumbnailCacheService, getMainWindow, getGalleryViewModel, logger, saveDebounce: null)
    {
    }

    internal SettingsViewModel(
        SettingsService settingsService,
        ThumbnailCacheService thumbnailCacheService,
        Func<MainWindow?> getMainWindow,
        Func<GalleryViewModel?> getGalleryViewModel,
        IAppLogger logger,
        TimeSpan? saveDebounce)
    {
        _settingsService = settingsService;
        _thumbnailCacheService = thumbnailCacheService;
        _getMainWindow = getMainWindow;
        _getGalleryViewModel = getGalleryViewModel;
        _logger = logger;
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

    // Unlike the spread toggle this one changes how many cards a draw yields, so
    // the page has to restart rather than pick it up on the next append.
    public event Action? PokerHandEnabledChanged;
    public event Action? DiscoveryHandPresetChanged;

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
    partial void OnBrowseOriginChanged(CardOriginSelection value)
    {
        if (_isLoading) return;
        ScheduleSave();
        BrowseOriginChanged?.Invoke(value);
    }

    partial void OnShowGalleryNavChanged(bool value) => OnNavVisibilityChanged("gallery", value);
    partial void OnShowCharactersNavChanged(bool value) => OnNavVisibilityChanged("characters", value);
    partial void OnShowCoordinatesNavChanged(bool value) => OnNavVisibilityChanged("coordinates", value);

    private void OnNavVisibilityChanged(string tag, bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
        NavItemVisibilityChanged?.Invoke(tag, value);
    }

    partial void OnAuthorLiveTilesEnabledChanged(bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
    }

    partial void OnSimpleModeEnabledChanged(bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
        SimpleModeChanged?.Invoke(value);
    }

    partial void OnSimpleModeHideLauncherChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideRecommendedChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideAuthorsChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideDiscoveryChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideTagsChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideRatingChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideUsageChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideAnalyticsChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideImportChanged(bool value) => OnSimpleModeItemChanged();
    partial void OnSimpleModeHideModUpdatesChanged(bool value) => OnSimpleModeItemChanged();

    private void OnSimpleModeItemChanged()
    {
        RebuildSimpleModeHiddenSnapshot();
        if (_isLoading) return;
        ScheduleSave();
        SimpleModeChanged?.Invoke(SimpleModeEnabled);
    }

    private void RebuildSimpleModeHiddenSnapshot()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (SimpleModeHideLauncher) set.Add("home");
        if (SimpleModeHideRecommended) set.Add("recommended");
        if (SimpleModeHideAuthors) set.Add("authors");
        if (SimpleModeHideDiscovery) set.Add("discovery");
        if (SimpleModeHideTags) set.Add("tags");
        if (SimpleModeHideRating) set.Add("rating");
        if (SimpleModeHideUsage) set.Add("usage");
        if (SimpleModeHideAnalytics) set.Add("analytics");
        if (SimpleModeHideImport) set.Add("import");
        if (SimpleModeHideModUpdates) set.Add("modupdates");
        _simpleModeHiddenSnapshot = set;
    }

    partial void OnSauceNaoApiKeyChanged(string value)
    {
        if (_isLoading)
            return;

        ScheduleSave();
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

    public void Dispose() => _saver.Dispose();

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

    private List<string> GetHiddenNavItems()
    {
        var list = new List<string>();
        if (!ShowGalleryNav) list.Add("gallery");
        if (!ShowCharactersNav) list.Add("characters");
        if (!ShowCoordinatesNav) list.Add("coordinates");
        return list;
    }
}
