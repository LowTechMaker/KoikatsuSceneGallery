using KoikatsuSceneGallery.Helpers;
using Windows.Storage;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Turns the storage items of a drop into the paths the import page accepts. A folder is
/// enumerated recursively; an unreadable subdirectory is skipped rather than discarding
/// everything already enumerated.
/// </summary>
internal static class ImportDropCollector
{
    public static async Task<IReadOnlyList<string>> CollectAsync(
        IReadOnlyList<IStorageItem> storageItems,
        IAppLogger logger)
    {
        var paths = new List<string>();

        foreach (var item in storageItems)
        {
            if (item is StorageFile file)
            {
                if (!string.IsNullOrEmpty(file.Path))
                    paths.Add(file.Path);
            }
            else if (item is StorageFolder folder && !string.IsNullOrEmpty(folder.Path))
            {
                var folderPath = folder.Path;
                // Returned rather than appended from the background thread, and
                // unreadable subdirectories are skipped so one of them cannot
                // discard everything already enumerated.
                paths.AddRange(await Task.Run(() =>
                {
                    try
                    {
                        // Cards, and the zipmods authors ship beside them.
                        return Directory.EnumerateFiles(folderPath, "*", new EnumerationOptions
                        {
                            RecurseSubdirectories = true,
                            IgnoreInaccessible = true,
                        }).Where(ImportDropPathFilter.IsSupported).ToArray();
                    }
                    catch (Exception ex)
                    {
                        logger.LogError("Import.EnumerateDroppedFolder", ex, folderPath);
                        return [];
                    }
                }));
            }
        }

        return paths;
    }
}
