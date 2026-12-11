using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Dispatching;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>
/// Turning dropped files into cards: unpacking the archives among them, staging the mods,
/// running the analysis batch, and reporting its progress. Destination resolution, review
/// and import execution stay in <see cref="ImportViewModel"/> and are reached through the
/// two callbacks this intake is given.
/// </summary>
internal sealed partial class ImportIntakeViewModel : ObservableObject
{
    private readonly ImportService _importService;
    private readonly DispatcherQueue _dispatcher;
    private readonly IAppLogger _logger;
    private readonly ImportBoard _board;
    private readonly ImportResolutionCoordinator<ResolveDiagnosticResult>? _resolutionCoordinator;
    private readonly Task _settingsLoaded;
    private readonly Func<IReadOnlyList<string>, Task> _stageModsAsync;
    private readonly Func<IReadOnlyList<ImportItem>, int, CancellationToken, Task> _onBatchAnalyzedAsync;
    private readonly Func<Task> _afterBatchAsync;
    private readonly IBackgroundActivityCenter _activities;
    private readonly ImportAnalysisTracker _analysisTracker = new();
    private readonly Lock _extractLock = new();
    private readonly HashSet<CancellationTokenSource> _activeExtracts = [];
    private IBackgroundActivityScope? _analysisActivity;

    // Cards and mods unpacked from an archive, by staged path: the archive they came from.
    private readonly Dictionary<string, string> _archiveOrigins = new(StringComparer.OrdinalIgnoreCase);

    public ImportIntakeViewModel(
        ImportService importService,
        DispatcherQueue dispatcher,
        IAppLogger logger,
        ImportBoard board,
        Task settingsLoaded,
        Func<IReadOnlyList<string>, Task> stageModsAsync,
        Func<IReadOnlyList<ImportItem>, int, CancellationToken, Task> onBatchAnalyzedAsync,
        Func<Task> afterBatchAsync,
        IBackgroundActivityCenter? activities = null,
        ImportResolutionCoordinator<ResolveDiagnosticResult>? resolutionCoordinator = null)
    {
        _importService = importService;
        _dispatcher = dispatcher;
        _logger = logger;
        _board = board;
        _resolutionCoordinator = resolutionCoordinator;
        _settingsLoaded = settingsLoaded;
        _stageModsAsync = stageModsAsync;
        _onBatchAnalyzedAsync = onBatchAnalyzedAsync;
        _afterBatchAsync = afterBatchAsync;
        _activities = activities ?? NullBackgroundActivityCenter.Instance;

        _ = Task.Run(DeleteStaging);
    }

    public int AnalysisPendingCount => _board.AnalyzingItems.Count;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressPercent), nameof(AnalysisStatusText))]
    public partial int AnalysisTotalCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressPercent), nameof(AnalysisStatusText))]
    public partial int AnalysisCompletedCount { get; set; }

    [ObservableProperty]
    public partial bool IsAnalyzing { get; set; }

    public int AnalysisProgressPercent =>
        AnalysisTotalCount <= 0
            ? 0
            : (int)Math.Round((double)AnalysisCompletedCount / AnalysisTotalCount * 100);

    public string AnalysisStatusText =>
        AnalysisTotalCount <= 0
            ? string.Empty
            : $"{AnalysisCompletedCount}/{AnalysisTotalCount} ({AnalysisProgressPercent}%)";

    private static string StagingRoot => Path.Combine(AppPaths.LocalFolder, AppFiles.ImportStagingFolder);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task AddFilesAsync(IReadOnlyList<string> filePaths)
    {
        if (filePaths.Count == 0) return;

        var (expandedPaths, extractCanceled) = await ExpandArchivesAsync(filePaths);
        if (extractCanceled) return;
        filePaths = expandedPaths;
        await _stageModsAsync(filePaths);

        var newPaths = filePaths
            .Where(p => Path.GetExtension(p).Equals(".png", StringComparison.OrdinalIgnoreCase))
            .Where(p => _board.Items.All(existing => !string.Equals(existing.SourceFilePath, p, StringComparison.OrdinalIgnoreCase)))
            .Where(p => !_analysisTracker.ContainsPath(p))
            .ToList();

        if (newPaths.Count == 0) return;

        var batch = _analysisTracker.Begin(newPaths);
        UpdateAnalysisProgress();
        var rejected = 0;

        try
        {
            await _settingsLoaded;

            rejected = await _importService.AnalyzeAsync(
                newPaths,
                _board.Items,
                _dispatcher,
                batch.Token,
                options: null,
                coordinator: _resolutionCoordinator);
            batch.AddRejectedCount(rejected);
            UpdateAnalysisProgress();

            // Compute fingerprints for subfolder decisions and optional unknown visual grouping.
            var newPathSet = new HashSet<string>(newPaths, StringComparer.OrdinalIgnoreCase);
            var newItems = _board.Items.Where(i => newPathSet.Contains(i.SourceFilePath)).ToList();
            lock (_archiveOrigins)
                foreach (var item in newItems)
                    if (_archiveOrigins.TryGetValue(item.SourceFilePath, out var archive)) item.ArchivePath = archive;
            await _importService.ComputeFingerprintsAsync(newItems, batch.Token);

            await _onBatchAnalyzedAsync(newItems, rejected, batch.Token);
        }
        catch (OperationCanceledException ex) { _logger.LogError("Import.AnalysisCanceled", ex); }
        finally
        {
            batch.Dispose();
            UpdateAnalysisProgress();
        }

        await _afterBatchAsync();
    }

    /// <summary>
    /// Unpacks the archives among <paramref name="filePaths"/> that are not mods, and returns
    /// the list with each such archive replaced by what came out of it.
    /// </summary>
    private async Task<(IReadOnlyList<string> Files, bool Canceled)> ExpandArchivesAsync(IReadOnlyList<string> filePaths)
    {
        var archives = filePaths.Where(ArchiveExtractor.IsCandidateArchive).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (archives.Count == 0) return (filePaths, false);

        using var extractCts = new CancellationTokenSource();
        lock (_extractLock) _activeExtracts.Add(extractCts);

        void CancelExtract()
        {
            try { extractCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        using var activity = _activities.Begin(
            "import-extract",
            UiText.Get("Activity_ImportExtract"),
            CancelExtract,
            Path.GetFileName(archives[0]));

        try
        {
            var expanded = await Task.Run(() =>
            {
                var result = new List<string>();
                for (var archiveIndex = 0; archiveIndex < archives.Count; archiveIndex++)
                {
                    var archive = archives[archiveIndex];
                    extractCts.Token.ThrowIfCancellationRequested();
                    if (ZipmodManifestReader.TryRead(archive) is not null) { result.Add(archive); continue; } // a mod, not a pack

                    var archiveName = Path.GetFileName(archive);
                    activity.Report(archiveName, archives.Count > 1 ? (double)archiveIndex / archives.Count : null);

                    var staging = Path.Combine(StagingRoot, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24],
                        PathSanitizer.SanitizeFolderName(Path.GetFileNameWithoutExtension(archive)));
                    try
                    {
                        var extraction = ArchiveExtractor.Extract(
                            archive,
                            staging,
                            (done, total) =>
                            {
                                var archiveFraction = total > 0 ? (double)done / total : 0.0;
                                var overall = (archiveIndex + archiveFraction) / archives.Count;
                                var detail = total > 0 ? $"{archiveName} ({done}/{total})" : archiveName;
                                activity.Report(detail, overall);
                            },
                            extractCts.Token);
                        foreach (var file in extraction.Files)
                        {
                            lock (_archiveOrigins) _archiveOrigins[file.Path] = file.ArchivePath;
                            result.Add(file.Path);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        TryDeleteDirectory(staging);
                        throw;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        _logger.LogError("Import.ExtractArchive", ex, archive);
                    }
                }
                return result;
            }, extractCts.Token);

            var archiveSet = archives.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return (filePaths.Where(path => !archiveSet.Contains(path)).Concat(expanded).ToList(), false);
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogError("Import.ExtractArchiveCanceled", ex);
            return ([], true);
        }
        finally
        {
            lock (_extractLock) _activeExtracts.Remove(extractCts);
        }
    }

    internal string? ArchiveNameOf(string path)
    {
        lock (_archiveOrigins)
            return _archiveOrigins.TryGetValue(path, out var archive) ? Path.GetFileName(archive) : null;
    }

    internal void UpdateAnalysisProgress()
    {
        var progress = _analysisTracker.GetProgress(_board.Items
            .Where(item => item.Status != ImportItemStatus.Analyzing)
            .Select(item => item.SourceFilePath));
        AnalysisTotalCount = progress.TotalCount;
        AnalysisCompletedCount = progress.CompletedCount;
        IsAnalyzing = progress.IsAnalyzing;
        SyncAnalysisActivity();
    }

    internal void ResetProgress()
    {
        _analysisTracker.ResetProgress();
        AnalysisTotalCount = 0;
        AnalysisCompletedCount = 0;
        IsAnalyzing = false;
        SyncAnalysisActivity();
    }

    internal void CancelAll()
    {
        List<CancellationTokenSource> extracts;
        lock (_extractLock) extracts = [.. _activeExtracts];
        foreach (var cts in extracts)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        _analysisTracker.CancelAll();
    }

    private void SyncAnalysisActivity()
    {
        if (!IsAnalyzing)
        {
            Interlocked.Exchange(ref _analysisActivity, null)?.Dispose();
            return;
        }

        var progress = AnalysisTotalCount > 0 ? (double)AnalysisCompletedCount / AnalysisTotalCount : (double?)null;
        if (_analysisActivity is null)
        {
            var scope = _activities.Begin(
                "import-analysis",
                UiText.Get("Activity_ImportAnalysis"),
                CancelAll,
                AnalysisStatusText,
                progress);
            Interlocked.Exchange(ref _analysisActivity, scope)?.Dispose();
        }
        else
        {
            _analysisActivity.Report(AnalysisStatusText, progress);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal void ClearArchiveOrigins()
    {
        lock (_archiveOrigins) _archiveOrigins.Clear();
    }

    internal void DeleteStagingInBackground() => _ = Task.Run(DeleteStaging);

    /// <summary>Nothing is pending when the app starts, so what an earlier run unpacked can go.</summary>
    private static void DeleteStaging()
    {
        try { if (Directory.Exists(StagingRoot)) Directory.Delete(StagingRoot, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
