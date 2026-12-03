using System.Collections.Concurrent;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Services;

internal sealed class ImportFileExecutor(IAppLogger logger, Func<string>? getFileExistsError = null)
{
    private readonly int _maxConcurrency = AppLimits.IoWorkers;
    private readonly Func<string> _getFileExistsError = getFileExistsError ?? (() => "File already exists.");

    public async Task ExecuteAsync(
        IReadOnlyList<ImportItem> items,
        Func<Action, bool> enqueue,
        CancellationToken cancellationToken,
        Func<ImportItem, CancellationToken, Task>? onCompleted = null)
    {
        var completedSourceDirectories = new ConcurrentDictionary<string, byte>(
            StringComparer.OrdinalIgnoreCase);

        await Parallel.ForEachAsync(
            items,
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = _maxConcurrency,
            },
            async (item, token) =>
            {
                token.ThrowIfCancellationRequested();
                PublishItemOutcome(enqueue, item, ImportItemStatus.Importing);
                var completed = false;

                try
                {
                    var destination = item.DestinationPath!;
                    var destinationDirectory = Path.GetDirectoryName(destination)!;
                    Directory.CreateDirectory(destinationDirectory);

                    var destinationExists = File.Exists(destination);
                    var identical = destinationExists
                        && ImportDuplicateDetector.AreFilesIdentical(
                            item.SourceFilePath,
                            destination,
                            token);
                    var conflict = ImportDestinationPolicy.ClassifyFileConflict(
                        destinationExists,
                        identical);

                    switch (conflict)
                    {
                        case ImportFileConflict.Duplicate:
                            File.Delete(item.SourceFilePath);
                            completedSourceDirectories.TryAdd(item.SourceFolder, 0);
                            PublishItemOutcome(enqueue, item, ImportItemStatus.Completed);
                            completed = true;
                            break;
                        case ImportFileConflict.Collision:
                            PublishItemOutcome(enqueue, item, ImportItemStatus.Skipped, _getFileExistsError());
                            break;
                        default:
                            File.Move(item.SourceFilePath, destination);
                            completedSourceDirectories.TryAdd(item.SourceFolder, 0);
                            PublishItemOutcome(enqueue, item, ImportItemStatus.Completed);
                            completed = true;
                            break;
                    }

                    if (completed && onCompleted is not null)
                        await onCompleted(item, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogError("Import.MoveFile", ex, item.SourceFilePath);
                    PublishItemOutcome(enqueue, item, ImportItemStatus.Failed, ex.Message);
                }
            });

        await Task.Run(() => CleanupEmptyDirectories(
            completedSourceDirectories.Keys,
            cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private static void PublishItemOutcome(
        Func<Action, bool> enqueue,
        ImportItem item,
        ImportItemStatus status,
        string? errorMessage = null)
    {
        enqueue(() =>
        {
            item.Status = status;
            if (errorMessage is not null)
                item.ErrorMessage = errorMessage;
        });
    }

    private void CleanupEmptyDirectories(
        IEnumerable<string> directories,
        CancellationToken cancellationToken)
    {
        foreach (var directory in directories.OrderByDescending(path => path.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (Directory.Exists(directory)
                    && !Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
            catch (Exception ex)
            {
                logger.LogError("Import.DeleteEmptySourceDirectory", ex, directory);
            }
        }
    }

}
