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

    [ObservableProperty]
    public partial bool UseBackgroundVeil { get; set; }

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

    public bool IsActiveGameRunning => Active is { } install && _launcher.RunningInstallId == install.Id;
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

    public void ResetVisitCache()
    {
        _shownBackgroundKey = null;
    }

    public async Task RefreshActiveAsync(IReadOnlyList<string> sceneCardPaths, CancellationToken ct = default)
    {
        if (_disposed) return;
        using var linked = ReplaceCts(ref _activeRefreshCts, ct);
        var token = linked.Token;

        var install = _launcher.Active;
        if (install is null)
        {
            ActiveFolders = [];
            CharaImagePath = null;
            BackgroundImagePath = null;
            UseBackgroundVeil = false;
            _shownBackgroundKey = null;
            return;
        }

        try
        {
            var foldersTask = _launcher.ListActiveFoldersAsync(token);
            var visualsTask = _launcher.ResolveVisualPathsAsync(install, token);
            await Task.WhenAll(foldersTask, visualsTask);
            if (token.IsCancellationRequested || _disposed) return;

            ActiveFolders = foldersTask.Result;
            var visuals = visualsTask.Result;
            CharaImagePath = visuals.CharaImagePath;

            if (install.BackgroundMode == LauncherBackgroundMode.RandomScene)
            {
                var key = $"random:{install.Id}";
                if (_shownBackgroundKey == key && BackgroundImagePath is not null) return;
                if (sceneCardPaths.Count > 0)
                {
                    BackgroundImagePath = sceneCardPaths[_nextRandom(sceneCardPaths.Count)];
                    UseBackgroundVeil = true;
                    _shownBackgroundKey = key;
                    return;
                }
            }

            BackgroundImagePath = visuals.CustomBackgroundPath;
            UseBackgroundVeil = false;
            _shownBackgroundKey = visuals.CustomBackgroundPath;
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Deals a random scene background once cards arrive, when none has been shown yet.</summary>
    public bool TryResolveRandomBackground(IReadOnlyList<string> sceneCardPaths)
    {
        if (_launcher.Active is not { BackgroundMode: LauncherBackgroundMode.RandomScene } install) return false;
        if (BackgroundImagePath is not null || sceneCardPaths.Count == 0) return false;
        BackgroundImagePath = sceneCardPaths[_nextRandom(sceneCardPaths.Count)];
        UseBackgroundVeil = true;
        _shownBackgroundKey = $"random:{install.Id}";
        return true;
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

    public async Task<PreLaunchEvaluation?> EvaluatePreLaunchAsync(CancellationToken ct = default)
    {
        if (_disposed) return null;
        if (_launcher.Active is not { } install || _launcher.ActiveInfo is not { } info) return null;

        using var linked = ReplaceCts(ref _healthCts, ct);
        BeginHealthCheck();
        try
        {
            var findings = await _launcher.RunFullHealthCheckAsync(install, info, linked.Token);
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
    public Task LaunchAsync(LaunchOption option, CancellationToken ct = default) => _launcher.LaunchAsync(option, ct);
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
