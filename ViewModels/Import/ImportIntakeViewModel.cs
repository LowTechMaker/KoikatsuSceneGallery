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
    private readonly Task _settingsLoaded;
    private readonly Func<IReadOnlyList<string>, Task> _stageModsAsync;
    private readonly Func<IReadOnlyList<ImportItem>, int, CancellationToken, Task> _onBatchAnalyzedAsync;
    private readonly Func<Task> _afterBatchAsync;
    private readonly ImportAnalysisTracker _analysisTracker = new();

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
        Func<Task> afterBatchAsync)
    {
        _importService = importService;
        _dispatcher = dispatcher;
        _logger = logger;
        _board = board;
        _settingsLoaded = settingsLoaded;
        _stageModsAsync = stageModsAsync;
        _onBatchAnalyzedAsync = onBatchAnalyzedAsync;
        _afterBatchAsync = afterBatchAsync;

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

        filePaths = await ExpandArchivesAsync(filePaths);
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

            rejected = await _importService.AnalyzeAsync(newPaths, _board.Items, _dispatcher, batch.Token);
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
    private async Task<IReadOnlyList<string>> ExpandArchivesAsync(IReadOnlyList<string> filePaths)
    {
        var archives = filePaths.Where(ArchiveExtractor.IsCandidateArchive).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (archives.Count == 0) return filePaths;

        var expanded = await Task.Run(() =>
        {
            var result = new List<string>();
            foreach (var archive in archives)
            {
                if (ZipmodManifestReader.TryRead(archive) is not null) { result.Add(archive); continue; } // a mod, not a pack
                var staging = Path.Combine(StagingRoot, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24],
                    PathSanitizer.SanitizeFolderName(Path.GetFileNameWithoutExtension(archive)));
                try
                {
                    var extraction = ArchiveExtractor.Extract(archive, staging);
                    foreach (var file in extraction.Files)
                    {
                        lock (_archiveOrigins) _archiveOrigins[file.Path] = file.ArchivePath;
                        result.Add(file.Path);
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    _logger.LogError("Import.ExtractArchive", ex, archive);
                }
            }
            return result;
        });

        var archiveSet = archives.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return filePaths.Where(path => !archiveSet.Contains(path)).Concat(expanded).ToList();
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
    }

    internal void ResetProgress()
    {
        _analysisTracker.ResetProgress();
        AnalysisTotalCount = 0;
        AnalysisCompletedCount = 0;
        IsAnalyzing = false;
    }

    internal void CancelAll() => _analysisTracker.CancelAll();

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
