using System.Text.Json;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Services;

public class SettingsService
{
    private const string ConfigFileName = AppFiles.Settings;
    private readonly string _configPath;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // One config, one file: a load must not be reading while a save replaces it, and
    // two saves must not take turns sharing the same .tmp file.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SettingsService()
        : this(Path.Combine(AppPaths.LocalFolder, ConfigFileName))
    {
    }

    /// <summary>For tests: reads and writes <paramref name="configPath"/> instead of the user's config.</summary>
    internal SettingsService(string configPath)
    {
        _configPath = configPath;
    }

    /// <summary>The file saves go to, for reporting a failed save.</summary>
    public string ConfigPath => _configPath;

    public async Task<ConfigData> LoadConfigAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (!File.Exists(_configPath))
                return new ConfigData();

            try
            {
                // Share delete so a save can replace the file while this read is open.
                await using var stream = new FileStream(
                    _configPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return await JsonSerializer.DeserializeAsync<ConfigData>(stream) ?? new ConfigData();
            }
            catch (Exception)
            {
                // A corrupt or unreadable config must never take the app down — fall
                // back to defaults rather than throwing into callers (several of
                // which run on the UI thread during startup/navigation).
                return new ConfigData();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The config, read once, synchronously, before the UI loads its resources: the app's
    /// constructor takes the language from it, and start-up takes the whole of it back with
    /// <see cref="TakeStartupConfig"/> instead of reading the file a second time (startup
    /// performance phase 2). Missing, unreadable or corrupt falls back to defaults, as
    /// <see cref="LoadConfigAsync"/> does; the language stays "" then.
    /// </summary>
    public ConfigData LoadStartupConfigSync()
    {
        ConfigData config;
        _gate.Wait();
        try
        {
            config = StartupConfigFile.Read(_configPath, () => new ConfigData(), (data, language) => data.Language = language);
        }
        finally
        {
            _gate.Release();
        }
        _startupConfig.Set(config);
        return config;
    }

    /// <summary>
    /// The config <see cref="LoadStartupConfigSync"/> read, once; null after that (or when it
    /// never ran), so every later read goes to <see cref="LoadConfigAsync"/> and sees the
    /// latest file. Only for start-up, before anything could have saved.
    /// </summary>
    public ConfigData? TakeStartupConfig() => _startupConfig.Take();

    /// <summary>The language a config holds, trimmed; "" when none.</summary>
    public static string LanguageOf(ConfigData config) => config.Language?.Trim() ?? "";

    private readonly TakeOnce<ConfigData> _startupConfig = new();

    /// <summary>
    /// Synchronously reads the saved <c>Language</c> preference before the UI
    /// loads resources, returning an empty string if the config is missing,
    /// corrupt, or omits the field.
    /// </summary>
    public string LoadLanguageSync()
    {
        if (!File.Exists(_configPath))
            return "";

        try
        {
            using var stream = new FileStream(
                _configPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("Language", out var lang)
                && lang.ValueKind == JsonValueKind.String
                    ? lang.GetString()?.Trim() ?? ""
                    : "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    public virtual async Task SaveConfigAsync(ConfigData config)
    {
        await _gate.WaitAsync();
        try
        {
            Exception? tempFailure = null;
            try
            {
                await AtomicJsonFile.WriteAsync(_configPath, config, JsonOptions, CancellationToken.None)
                    .ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                tempFailure = ex;
            }

            // The change must not be lost, so write straight over the config. Atomicity
            // goes, the content stays. Sharing reads lets the write coexist with a reader
            // that is still open.
            try
            {
                await using var target = new FileStream(_configPath, FileMode.Create, FileAccess.Write, FileShare.Read);
                await JsonSerializer.SerializeAsync(target, config, JsonOptions);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                throw SettingsSaveException.Create(_configPath, tempFailure, ex);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<List<string>> LoadFolderPathsAsync()
    {
        var config = await LoadConfigAsync();
        return config.FolderPaths;
    }

    public async Task SaveFolderPathsAsync(IEnumerable<string> folderPaths)
    {
        var config = await LoadConfigAsync();
        config.FolderPaths = folderPaths.ToList();
        await SaveConfigAsync(config);
    }

    public class ConfigData
    {
        public List<string> FolderPaths { get; set; } = [];

        /// <summary>Folders scanned for Koikatsu character cards (.png), tracked
        /// separately from scene folders.</summary>
        public List<string> CharacterFolderPaths { get; set; } = [];
        public bool ResolutionFilterEnabled { get; set; } = true;
        public List<string> AllowedResolutions { get; set; } = ["320x180", "1600x900"];
        public bool ShowFileNames { get; set; } = true;
        /// <summary>Rate scene cards by the user's own ratings instead of the platform's.</summary>
        public bool UseUserRatings { get; set; }
        public bool ScrollToTopOnSort { get; set; } = true;
        public bool DiscoverySpreadEnabled { get; set; } = true;

        /// <summary>
        /// Deals the discovery page as a fixed hand of cards instead of an
        /// endless scrolling round. Off by default: the endless round is the
        /// behaviour the page was built around.
        /// </summary>
        public bool PokerHandEnabled { get; set; }

        /// <summary>Preferred hand size preset when Random Discovery runs in rack/hand mode.</summary>
        public DiscoveryHandPreset DiscoveryHandPreset { get; set; } = DiscoveryHandPreset.PokerSuit;

        /// <summary>
        /// Timestamp of the last time the user cleared usage history and the
        /// "Recently played" list. Entries in <c>CardStateStore</c> at or
        /// before this time are omitted from both lists without erasing play
        /// counts used for recommendations.
        /// </summary>
        public DateTimeOffset? UsageHistoryClearedAt { get; set; }

        /// <summary>
        /// Animates a group's cards back onto their stacked tile when it
        /// closes. On by default; purely visual, and the system's own
        /// animation setting is honoured on top of it.
        /// </summary>
        public bool GroupCollapseAnimationEnabled { get; set; } = true;

        /// <summary>The details pane beside a grid of cards (wave 12). On by default.</summary>
        public bool InspectorVisible { get; set; } = true;

        /// <summary>Square corners instead of WinUI's rounded ones. Off by default.</summary>
        public bool SquareCorners { get; set; }

        /// <summary>
        /// Off-screen render buffer for the gallery, as a multiple of the
        /// viewport (ItemsWrapGrid.CacheLength). Higher = more thumbnails kept
        /// realized above/below the view (smoother fast-scroll) but more eager
        /// thumbnail generation and memory/CPU. Advanced setting; 1.5 balances
        /// fast-jump speed, HDD I/O, and memory usage.
        /// </summary>
        public double CacheLength { get; set; } = AppLimits.DefaultCacheLength;

        /// <summary>Preferred base width for all gallery thumbnail grids.</summary>
        public ThumbnailSizePreference ThumbnailSize { get; set; } = ThumbnailSizePreference.Medium;

        /// <summary>
        /// Whether to parse embedded plugin GUIDs to classify scenes (environment
        /// / Timeline) and expose the metadata filters. Off = no scanning, no
        /// filter UI — for users who don't want the feature. Off by default;
        /// users opt in from Settings.
        /// </summary>
        public bool PluginAnalysisEnabled { get; set; } = false;

        /// <summary>
        /// Whether to read the games' mods folders and list the zipmods a selected card
        /// needs but are not installed. On by default (it needs a game folder anyway);
        /// off = no mods-folder scan and no missing-mods block in the details pane.
        /// </summary>
        public bool ModAnalysisEnabled { get; set; } = true;

        /// <summary>
        /// Whether to keep each game install's Studio companion index
        /// (<c>UserData\SceneGallery\index.json</c>) up to date and apply what the
        /// Studio plugin sends back. On by default; it writes nothing outside the
        /// game folders the launcher already knows.
        /// </summary>
        public bool StudioCompanionEnabled { get; set; } = true;

        public string CacheFolderPath { get; set; } = "";

        /// <summary>API key used for SauceNao reverse image search during import.</summary>
        public string SauceNaoApiKey { get; set; } = "";

        /// <summary>
        /// UI language override. Empty = follow the system language.
        /// Otherwise a BCP-47 tag: "en-US", "zh-Hans", "zh-Hant".
        /// </summary>
        public string Language { get; set; } = "";

        public bool CharacterResolutionFilterEnabled { get; set; } = false;
        public List<string> CharacterAllowedResolutions { get; set; } = ["252x352"];

        public List<string> CoordinateFolderPaths { get; set; } = [];
        public bool CoordinateResolutionFilterEnabled { get; set; } = false;
        public List<string> CoordinateAllowedResolutions { get; set; } = ["252x352"];


        /// <summary>
        /// Relative subfolder path inserted between the library root and the author
        /// folder when resolving import destinations. Can be multi-level (e.g. "整理\pixiv").
        /// Empty = place directly under the root (legacy behaviour).
        /// </summary>
        public string ImportSubfolder { get; set; } = AppFiles.DefaultImportSubfolder;

        /// <summary>
        /// Folder name the built-in local source provider claims below
        /// <see cref="ImportSubfolder"/>. Locally collected cards land under it,
        /// which is also what marks them as local when the library is scanned.
        /// </summary>
        public string LocalFolderName { get; set; } = "Local";

        /// <summary>
        /// When the number of files from the same pixiv artwork in one import batch
        /// is strictly greater than this value, a subfolder named after the artwork
        /// title is created inside the author folder. 0 = always create; -1 = never.
        /// </summary>
        public int ArtworkSubfolderThreshold { get; set; } = 1;

        public bool UseVisualSimilarity { get; set; }

        /// <summary>
        /// Imports a card without review when its file name names a post and
        /// that post was found: nothing about it is left for the user to decide.
        /// </summary>
        public bool AutoImportIdentifiedPosts { get; set; } = true;

        public bool AuthorLiveTilesEnabled { get; set; } = true;

        public List<string> HiddenNavItems { get; set; } = [];

        /// <summary>
        /// Browsing without the selected sections: hides the pages checked in
        /// <see cref="SimpleModeHiddenItems"/> and adjusts the home page accordingly.
        /// </summary>
        public bool SimpleModeEnabled { get; set; }

        /// <summary>
        /// Section tags hidden when <see cref="SimpleModeEnabled"/> is true;
        /// <c>null</c> means not yet persisted and falls back to the legacy six-item default.
        /// </summary>
        public List<string>? SimpleModeHiddenItems { get; set; }

        /// <summary>
        /// The platform the galleries are filtered to: a provider id, or empty
        /// for all of them. Values written by the previous online/local switch
        /// ("All", "ExcludeLocal", "LocalOnly") are still read; see
        /// <see cref="CardOriginSelection.Parse"/>.
        /// </summary>
        public string BrowseOrigin { get; set; } = "";

        /// <summary>The app-wide theme override ("light", "dark", or empty for system default).</summary>
        public string Theme { get; set; } = string.Empty;

        /// <summary>The app-wide rating filter choice (<see cref="Helpers.RatingFilterRule.Parse"/>); empty is All.</summary>
        public string RatingFilter { get; set; } = "";

        /// <summary>Rating filtering at all. Off shows every card as with All, and keeps the choice for later.</summary>
        public bool RatingFilterEnabled { get; set; } = true;

        // ── Folder naming (OCD) ─────────────────────────────────────
        public string AuthorFolderFormat { get; set; } = "{name} ({id})";
        public string ArtworkFolderFormat { get; set; } = "{title} ({id})";
        public string UnknownFolderName { get; set; } = "Unknown";
        public string KoikatsuFolderName { get; set; } = "Koikatsu";
        public string KoikatsuSunshineFolderName { get; set; } = "KoikatsuSunshine";
        public string GFolderName { get; set; } = "G";
        public string R18FolderName { get; set; } = "R-18";
        public string R18GFolderName { get; set; } = "R-18G";

        // ── Mods ────────────────────────────────────────────────────
        /// <summary>Koikatsu install folder (the one holding <c>mods</c> and <c>BepInEx</c>). Empty = not set.</summary>
        public string KoikatsuGameFolder { get; set; } = "";
        /// <summary>Koikatsu Sunshine install folder. Empty = not set.</summary>
        public string KoikatsuSunshineGameFolder { get; set; } = "";
        /// <summary>The gallery's own folder inside each game's <c>mods</c> folder; mods it installs go only there.</summary>
        public string ModInstallFolderName { get; set; } = "SceneGallery";

        // ── Plugin and zipmod updates ───────────────────────────────
        /// <summary>Check the update sources on their own once a day; off by default so the app stays offline until opted in or checked manually.</summary>
        public bool ModUpdateAutoCheck { get; set; } = false;
        /// <summary>Whether the built-in IllusionMods source is checked; it cannot be removed, only switched off.</summary>
        public bool ModUpdateBuiltInEnabled { get; set; } = true;
        /// <summary>The sources the user added (GitHub owners or repositories, web directory listings).</summary>
        public List<ModUpdates.ModUpdateSource> ModUpdateSources { get; set; } = [];
        /// <summary>Ordered source IDs (including the built-in IllusionMods ID); higher entries take strict priority.</summary>
        public List<string> ModUpdateSourceOrder { get; set; } = [];
        /// <summary>Plugins and zipmods the user chose not to update.</summary>
        public List<ModUpdates.ModUpdateIgnoreEntry> ModUpdateIgnoredItems { get; set; } = [];
        /// <summary>How the updates page groups its list: None, Owner, Repository, Kind or Date.</summary>
        public string ModUpdateGrouping { get; set; } = "None";
        /// <summary>
        /// Optional GitHub token that raises the API quota. Stored encrypted with DPAPI
        /// (<c>dpapi:v1:</c> prefix, current Windows user); the view model holds the plain value.
        /// </summary>
        public string ModUpdateGitHubToken { get; set; } = "";
    }
}

/// <summary>
/// A settings save that could not reach the disk by any route. Its message names each
/// step that failed and, when this process is the kind Windows will not let write the
/// user's files (started from a sandbox or a low-integrity launcher), says so — the one
/// cause no retry in here can fix.
/// </summary>
public sealed class SettingsSaveException : IOException
{
    private SettingsSaveException(string message, Exception inner, bool processIsLimited)
        : base(message, inner)
    {
        ProcessIsLimited = processIsLimited;
    }

    /// <summary>The process token, not the file, is what refuses the write.</summary>
    public bool ProcessIsLimited { get; }

    internal static SettingsSaveException Create(string configPath, Exception? tempFailure, Exception writeFailure)
    {
        var token = ProcessWriteAccess.ReadToken();
        var folder = Path.GetDirectoryName(configPath) ?? configPath;
        var steps = tempFailure is null
            ? "replace refused; "
            : $"temp file: {tempFailure.GetType().Name}: {tempFailure.Message}; ";
        var message = steps
            + $"write in place: {writeFailure.GetType().Name}: {writeFailure.Message}; "
            + $"folder {ProcessWriteAccess.ProbeFolder(folder)}; "
            + $"process {ProcessWriteAccess.Describe(token)}";
        return new SettingsSaveException(message, writeFailure, token.IsLimited);
    }
}
