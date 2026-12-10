using CommunityToolkit.Mvvm.ComponentModel;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.ViewModels;

public sealed record PreLaunchEvaluation(
    IReadOnlyList<HealthFinding> AllFindings,
    IReadOnlyList<HealthFinding> BlockingFindings,
    bool Cancelled = false)
{
    public bool NeedsConfirmation => !Cancelled && BlockingFindings.Count > 0;

    public IReadOnlyList<HealthFinding> OrderedForDialog =>
        [.. AllFindings.OrderByDescending(finding => BlockingFindings.Contains(finding))];
}

/// <summary>
/// Presentation state and async orchestration for the launcher page: visual path
/// resolution, random scene backdrop selection, quick/full health checks, and
/// pre-launch blocking policy. Pure .NET so unit tests run without WinUI.
/// </summary>
public sealed partial class LauncherViewModel : ObservableObject, IDisposable
{
    private readonly LauncherService _launcher;
    private readonly IAppLogger _logger;
    private readonly Func<int, int> _nextRandom;
    private readonly IBackgroundActivityCenter _activities;
    private readonly Func<string> _healthCheckTitle;

    private string? _shownBackgroundKey;
    private LauncherVisualPaths? _visuals;
    /// <summary>What the last finished refresh read the disk for; a refresh for the same is skipped.</summary>
    private (GameInstallation Install, GameInstallInfo? Info)? _refreshedFor;
    private string? _healthKey;
    private string? _dismissedFindingsSignature;
    private CancellationTokenSource? _activeRefreshCts;
    private CancellationTokenSource? _healthCts;
    private IBackgroundActivityScope? _healthActivity;
    private int _activeHealthChecks;
    private bool _disposed;

    public LauncherViewModel(
        LauncherService launcher,
        IAppLogger logger,
        Func<int, int>? nextRandom = null,
        IBackgroundActivityCenter? activities = null,
        Func<string>? healthCheckTitle = null)
    {
        _launcher = launcher;
        _logger = logger;
        _nextRandom = nextRandom ?? (max => Random.Shared.Next(max));
        _activities = activities ?? NullBackgroundActivityCenter.Instance;
        _healthCheckTitle = healthCheckTitle ?? (() => "Checking game installation");
        _launcher.Changed += OnLauncherChanged;
    }

    public event Action? StateChanged;

    [ObservableProperty]
    public partial IReadOnlyList<GameFolder> ActiveFolders { get; set; } = [];

    [ObservableProperty]
    public partial string? CharaImagePath { get; set; }

    [ObservableProperty]
    public partial string? BackgroundImagePath { get; set; }

    /// <summary>
    /// <see cref="CharaImagePath"/>'s size from its header (null when unknown), set
    /// before the path changes so the page decodes it no larger than the screen.
    /// </summary>
    public ImagePixelSize? CharaImagePixelSize { get; private set; }

    /// <summary><see cref="BackgroundImagePath"/>'s size, set before the path changes.</summary>
    public ImagePixelSize? BackgroundImagePixelSize { get; private set; }

    [ObservableProperty]
    public partial bool UseBackgroundVeil { get; set; }

    /// <summary>
    /// The plain theme background instead of the launcher's gradient: in wall mode,
    /// so the wall's cards come in over a plain colour and never over <c>LauncherBG.png</c>
    /// (user request), including when the library has no scene cards at all.
    /// </summary>
    [ObservableProperty]
    public partial bool UsePlainBackground { get; set; }

    /// <summary>The active install's wall look (depth layers, drift, dim); changing it never re-deals the cards.</summary>
    [ObservableProperty]
    public partial SceneWallTuning WallTuning { get; set; } = new();

    /// <summary>The scene cards on the wall, in the order they are laid out; empty when the wall is off.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> SceneWallPaths { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVisibleHealthFindings))]
    [NotifyPropertyChangedFor(nameof(WorstHealthFinding))]
    public partial IReadOnlyList<HealthFinding> HealthFindings { get; set; } = [];

    [ObservableProperty]
    public partial bool IsCheckingHealth { get; set; }

    public LauncherService Service => _launcher;
    public LauncherState State => _launcher.State;
    public GameInstallation? Active => _launcher.Active;
    public GameInstallInfo? ActiveInfo => _launcher.ActiveInfo;
    public IReadOnlyList<LaunchOption> Options => _launcher.Options;
    public LaunchOption? PrimaryLaunchOption => ActiveInfo?.Option(LaunchTarget.Game);
    public LaunchOption? StudioLaunchOption => Options.FirstOrDefault(option => option.Target == LaunchTarget.Studio);
    public IReadOnlyList<LaunchOption> SecondaryLaunchOptions =>
        [.. Options.Where(option => option.Target is not (LaunchTarget.Game or LaunchTarget.Studio))];

    /// <summary>False until the installs are read; the page shows no install state before that.</summary>
    public bool IsLoaded => _launcher.IsLoaded;

    public bool IsGameRunning => _launcher.IsGameRunning;
    public bool IsStudioRunning => _launcher.IsStudioRunning;
    public bool IsGameBusy => _launcher.IsGameBusy;
    public bool IsStudioBusy => _launcher.IsStudioBusy;
    public bool IsSlotBusy(LaunchSlot slot) => _launcher.IsSlotBusy(slot);
    public bool IsActiveGameRunning => Active is { } install && _launcher.RunningGameInstallId == install.Id;
    public bool IsActiveStudioRunning => Active is { } install && _launcher.RunningStudioInstallId == install.Id;
    public bool RunsAtLowIntegrity => _launcher.RunsAtLowIntegrity;

    public SessionReport? ActiveLastSession =>
        _launcher.LastSession is { } report && report.InstallId == Active?.Id ? report : null;

    public bool HasVisibleHealthFindings =>
        HealthFindings.Count > 0 && FindingsSignature(HealthFindings) != _dismissedFindingsSignature;

    public HealthFinding? WorstHealthFinding =>
        HealthFindings.Count > 0 ? HealthFindings.OrderByDescending(finding => finding.Severity).First() : null;

    public static IReadOnlyList<HealthFinding> FilterBannerFindings(IReadOnlyList<HealthFinding> findings)
        => [.. findings.Where(finding => finding.Issue is not (HealthIssue.AlreadyRunning or HealthIssue.LowIntegrity))];

    public static bool IsBlockingFinding(HealthFinding finding)
        => finding.Severity == HealthSeverity.Error || finding.Issue == HealthIssue.AlreadyRunning;

    public static string FindingsSignature(IReadOnlyList<HealthFinding> findings)
        => string.Join("|", findings.Select(finding => $"{finding.Issue}:{finding.Detail}"));

    /// <summary>A new visit: random pictures are dealt again and the disk is read again.</summary>
    public void ResetVisitCache()
    {
        _shownBackgroundKey = null;
        _refreshedFor = null;
    }

    /// <summary>
    /// Reads what the active install's page needs, in layers that do not wait on each
    /// other: the folders (the "…" panel), the character, and the background, which in
    /// screenshot mode waits on listing <c>UserData/cap</c> and on nothing else. Each
    /// property is set as soon as its own read is done, so the page (which follows
    /// <see cref="ObservableObject.PropertyChanged"/>) shows the character and the
    /// menus while a big screenshot folder is still being listed. A refresh for the
    /// same install, probe and visit as the last finished one reads nothing again
    /// (the load's change and the page's arrival used to read everything twice).
    /// </summary>
    public async Task RefreshActiveAsync(IReadOnlyList<string> sceneCardPaths, CancellationToken ct = default)
    {
        if (_disposed) return;
        var install = _launcher.Active;
        var info = _launcher.ActiveInfo;
        if (install is null)
        {
            CancelActiveRefresh();
            ActiveFolders = [];
            CharaImagePixelSize = null;
            CharaImagePath = null;
            BackgroundImagePixelSize = null;
            BackgroundImagePath = null;
            SceneWallPaths = [];
            UseBackgroundVeil = false;
            UsePlainBackground = false;
            _shownBackgroundKey = null;
            _visuals = null;
            _refreshedFor = null;
            return;
        }
        if (_refreshedFor is { } done && done.Install == install && ReferenceEquals(done.Info, info)) return;
        // Before the wall is dealt, so it comes up with its own look.
        WallTuning = install.WallTuning;

        using var linked = ReplaceCts(ref _activeRefreshCts, ct);
        var token = linked.Token;
        var wantsScreenshot = !LauncherCustomization.UsesSceneWall(install)
            && install.BackgroundMode == LauncherBackgroundMode.RandomScreenshot
            && _shownBackgroundKey != BackgroundKey(install);

        // The wall needs nothing from the disk: shown (or its plain background) at once,
        // so the gradient or the last install's picture does not show first.
        if (LauncherCustomization.UsesSceneWall(install)) ChooseBackground(install, sceneCardPaths, screenshot: null);

        var foldersTask = _launcher.ListActiveFoldersAsync(token);
        var visualsTask = _launcher.ResolveVisualPathsAsync(install, token);
        try
        {
            await Task.WhenAll(ApplyFoldersAsync(), ApplyVisualsAsync(), wantsScreenshot ? ApplyScreenshotAsync() : Task.CompletedTask);
            if (Current()) _refreshedFor = (install, info);
        }
        catch (OperationCanceledException)
        {
        }

        bool Current() => !token.IsCancellationRequested && !_disposed;

        async Task ApplyFoldersAsync()
        {
            var folders = await foldersTask;
            if (Current()) ActiveFolders = folders;
        }

        async Task ApplyVisualsAsync()
        {
            var visuals = await visualsTask;
            if (!Current()) return;
            _visuals = visuals;
            CharaImagePixelSize = visuals.CharaSize;
            CharaImagePath = visuals.CharaImagePath;
            // In screenshot mode the background waits for its own layer.
            if (!wantsScreenshot) ChooseBackground(install, sceneCardPaths, screenshot: null);
        }

        async Task ApplyScreenshotAsync()
        {
            var screenshots = await _launcher.ListScreenshotsAsync(install, token);
            (string Path, ImagePixelSize? Size)? pick = null;
            if (screenshots.Count > 0)
            {
                var path = screenshots[_nextRandom(screenshots.Count)];
                pick = (path, await _launcher.ReadImageSizeAsync(path, token));
            }
            // No screenshots: the picture, which needs the visuals. Taken from the task
            // itself: the visuals layer's own continuation may not have run yet.
            if (pick is null) _visuals = await visualsTask;
            if (Current()) ChooseBackground(install, sceneCardPaths, pick);
        }
    }

    private void CancelActiveRefresh()
    {
        var previous = Interlocked.Exchange(ref _activeRefreshCts, null);
        if (previous is null) return;
        try { previous.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Fills the scene wall once the cards arrive, when the page is still showing
    /// the fallback picture for want of them.
    /// </summary>
    public bool TryResolveRandomBackground(IReadOnlyList<string> sceneCardPaths)
    {
        if (_launcher.Active is not { } install || sceneCardPaths.Count == 0) return false;
        if (!LauncherCustomization.UsesSceneWall(install) || SceneWallPaths.Count > 0) return false;
        ChooseBackground(install, sceneCardPaths, screenshot: null);
        return true;
    }

    private static string BackgroundKey(GameInstallation install)
        => $"{install.Id}|{install.BackgroundMode}|{install.SceneWall}|{install.BackgroundImage}|{install.ScreenshotFolder}";

    /// <summary>
    /// Picks what is behind the launcher. In order: the scene wall in wall mode
    /// (scene cards only ever show as the wall: user decision, no single random
    /// card), over a plain background until the cards arrive; the dealt screenshot
    /// in that mode; else the user's picture or the game's <c>LauncherBG.png</c>.
    /// A random pick is kept for the rest of the visit (<see cref="ResetVisitCache"/>
    /// deals again) unless the install's background settings change.
    /// </summary>
    private void ChooseBackground(
        GameInstallation install,
        IReadOnlyList<string> sceneCardPaths,
        (string Path, ImagePixelSize? Size)? screenshot)
    {
        var key = BackgroundKey(install);
        if (_shownBackgroundKey == key) return;

        var wall = LauncherCustomization.UsesSceneWall(install);
        if (wall && sceneCardPaths.Count > 0)
        {
            // No frosted veil: the wall has its own dim, and blurred cards would be mush.
            Show(null, null, Deal(sceneCardPaths, SceneWallSize));
            return;
        }

        if (!wall && screenshot is { } pick)
        {
            Show(pick.Path, pick.Size, []);
            return;
        }

        // The fallback; not remembered as dealt, so cards arriving later still deal.
        // The wall waits on a plain background, never on the picture (user request).
        BackgroundImagePixelSize = wall ? null : _visuals?.CustomBackgroundSize;
        BackgroundImagePath = wall ? null : _visuals?.CustomBackgroundPath;
        SceneWallPaths = [];
        UseBackgroundVeil = false;
        UsePlainBackground = wall;
        _shownBackgroundKey = null;

        void Show(string? path, ImagePixelSize? size, IReadOnlyList<string> wallPaths)
        {
            BackgroundImagePixelSize = size;
            BackgroundImagePath = path;
            SceneWallPaths = wallPaths;
            UseBackgroundVeil = false;
            UsePlainBackground = wall;
            _shownBackgroundKey = key;
        }
    }

    /// <summary>How many cards the scene wall holds at most (enough for a 4K window).</summary>
    public const int SceneWallSize = 80;

    /// <summary>Up to <paramref name="count"/> different paths in random order (a partial shuffle).</summary>
    private IReadOnlyList<string> Deal(IReadOnlyList<string> paths, int count)
    {
        var deck = paths.ToArray();
        var take = Math.Min(count, deck.Length);
        for (var i = 0; i < take; i++)
        {
            var j = i + _nextRandom(deck.Length - i);
            (deck[i], deck[j]) = (deck[j], deck[i]);
        }
        return deck[..take];
    }

    public async Task RefreshQuickHealthAsync(CancellationToken ct = default)
    {
        if (_disposed) return;
        var install = _launcher.Active;
        var info = _launcher.ActiveInfo;
        var key = install is null ? null : $"{install.Id}|{install.Folder}|{_launcher.LastSession?.Ended}";
        if (key == _healthKey) return;
        _healthKey = key;

        if (install is null || info is null)
        {
            HealthFindings = [];
            return;
        }

        using var linked = ReplaceCts(ref _healthCts, ct);
        try
        {
            var findings = await _launcher.RunQuickHealthCheckAsync(install, info, linked.Token);
            if (_healthKey != key || linked.Token.IsCancellationRequested || _disposed) return;
            HealthFindings = findings;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError("Launcher.Health", ex, install.Folder);
        }
    }

    public void DismissCurrentHealthFindings()
    {
        _dismissedFindingsSignature = FindingsSignature(HealthFindings);
        OnPropertyChanged(nameof(HasVisibleHealthFindings));
    }

    public Task<PreLaunchEvaluation?> EvaluatePreLaunchAsync(CancellationToken ct = default)
        => EvaluatePreLaunchAsync(slot: null, ct);

    public async Task<PreLaunchEvaluation?> EvaluatePreLaunchAsync(LaunchSlot? slot, CancellationToken ct = default)
    {
        if (_disposed) return null;
        if (_launcher.Active is not { } install || _launcher.ActiveInfo is not { } info) return null;

        using var linked = ReplaceCts(ref _healthCts, ct);
        BeginHealthCheck();
        try
        {
            var findings = await _launcher.RunFullHealthCheckAsync(install, info, slot, linked.Token);
            if (_disposed) return new PreLaunchEvaluation([], [], Cancelled: true);
            HealthFindings = FilterBannerFindings(findings);
            var blocking = findings.Where(IsBlockingFinding).ToList();
            return new PreLaunchEvaluation(findings, blocking);
        }
        catch (OperationCanceledException)
        {
            return new PreLaunchEvaluation([], [], Cancelled: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The check is a help, not a gate: a failing check never stops a start.
            _logger.LogError("Launcher.HealthBeforeStart", ex, install.Folder);
            return null;
        }
        finally
        {
            EndHealthCheck();
        }
    }

    public async Task<IReadOnlyList<HealthFinding>?> RunManualHealthCheckAsync(CancellationToken ct = default)
    {
        if (_disposed) return null;
        if (_launcher.Active is not { } install || _launcher.ActiveInfo is not { } info) return null;

        using var linked = ReplaceCts(ref _healthCts, ct);
        BeginHealthCheck();
        try
        {
            return await _launcher.RunFullHealthCheckAsync(install, info, linked.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError("Launcher.HealthDialog", ex);
            return null;
        }
        finally
        {
            EndHealthCheck();
        }
    }

    public void CancelHealthCheck()
    {
        var previous = Interlocked.Exchange(ref _healthCts, null);
        if (previous is null) return;
        try { previous.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public Task SetActiveAsync(string id) => _launcher.SetActiveAsync(id);
    public Task SetMinimizeWhileRunningAsync(bool minimize) => _launcher.SetMinimizeWhileRunningAsync(minimize);
    public void DismissLastSession() => _launcher.DismissLastSession();
    public Task<LaunchOutcome> LaunchAsync(LaunchOption option, CancellationToken ct = default) => _launcher.LaunchAsync(option, ct);
    public Task RefreshAsync(CancellationToken ct = default) => _launcher.RefreshAsync(ct);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _launcher.Changed -= OnLauncherChanged;
        Interlocked.Exchange(ref _healthActivity, null)?.Dispose();
        CancelAndDispose(ref _activeRefreshCts);
        CancelAndDispose(ref _healthCts);
    }

    private void OnLauncherChanged() => StateChanged?.Invoke();

    private void BeginHealthCheck()
    {
        if (Interlocked.Increment(ref _activeHealthChecks) == 1)
        {
            IsCheckingHealth = true;
            var scope = _activities.Begin("launcher-health", _healthCheckTitle(), CancelHealthCheck, Active?.Name ?? "");
            Interlocked.Exchange(ref _healthActivity, scope)?.Dispose();
        }
    }

    private void EndHealthCheck()
    {
        if (Interlocked.Decrement(ref _activeHealthChecks) <= 0)
        {
            Interlocked.Exchange(ref _activeHealthChecks, 0);
            Interlocked.Exchange(ref _healthActivity, null)?.Dispose();
            IsCheckingHealth = false;
        }
    }

    private static CancellationTokenSource ReplaceCts(ref CancellationTokenSource? slot, CancellationToken externalCt)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        var previous = Interlocked.Exchange(ref slot, linked);
        if (previous is not null)
        {
            try { previous.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        return linked;
    }

    private static void CancelAndDispose(ref CancellationTokenSource? slot)
    {
        var previous = Interlocked.Exchange(ref slot, null);
        if (previous is null) return;
        try { previous.Cancel(); }
        catch (ObjectDisposedException) { }
        previous.Dispose();
    }
}
