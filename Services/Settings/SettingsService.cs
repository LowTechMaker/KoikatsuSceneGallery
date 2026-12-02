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
            // A fresh name every time: a fixed "config.json.tmp" can be stuck "delete
            // pending" behind a scanner that still holds the previous one, and Windows
            // answers "access denied" to anyone creating it again until that handle goes.
            var tempPath = $"{_configPath}.{Guid.NewGuid():N}.tmp";
            Exception? tempFailure = null;
            try
            {
                await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await JsonSerializer.SerializeAsync(stream, config, JsonOptions);

                if (await TryReplaceAsync(tempPath)) return;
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
                await using (var target = new FileStream(_configPath, FileMode.Create, FileAccess.Write, FileShare.Read))
                    await JsonSerializer.SerializeAsync(target, config, JsonOptions);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                throw SettingsSaveException.Create(_configPath, tempFailure, ex);
            }
            finally
            {
                TryDelete(tempPath);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Puts the new file in place. Windows answers "access denied" when the config is
    /// open elsewhere (a reader, a syncing or scanning process) — transiently — so it is
    /// retried briefly before giving up.
    /// </summary>
    private async Task<bool> TryReplaceAsync(string tempPath)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(tempPath, _configPath, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                if (attempt >= 4) return false;
                await Task.Delay(40 * (attempt + 1));
            }
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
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
        /// thumbnail generation and memory/CPU. Advanced setting; 4 is the WinUI
        /// default.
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
        /// Browsing without the classification and online features: hides the
        /// explore, rating, usage, tags, local-source and import entries and
        /// narrows the home page's theme shelves to usage-based ones.
        /// </summary>
        public bool SimpleModeEnabled { get; set; }

        /// <summary>
        /// The platform the galleries are filtered to: a provider id, or empty
        /// for all of them. Values written by the previous online/local switch
        /// ("All", "ExcludeLocal", "LocalOnly") are still read; see
        /// <see cref="CardOriginSelection.Parse"/>.
        /// </summary>
        public string BrowseOrigin { get; set; } = "";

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
