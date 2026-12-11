using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Shared PNG folder scanning and file-watcher configuration for scene,
/// character, and coordinate cards.
/// </summary>
public abstract class PngCardScanService<TCard> : CardScanService<TCard> where TCard : CardBase
{
    protected override IEnumerable<FileInfo> EnumerateCardFiles(string folder) =>
        new DirectoryInfo(folder).EnumerateFiles("*.png", SearchOption.AllDirectories);

    protected override void ConfigureWatcher(FileSystemWatcher watcher) =>
        watcher.Filter = "*.png";

    protected override TCard? TryCreateCard(FileInfo info)
    {
        try
        {
            if (!info.Exists)
                return null;

            var (width, height) = PngHelper.ReadDimensions(info.FullName);
            var card = CreateCard(info.FullName, info.Length, info.LastWriteTime, info.CreationTime, width, height);
            OnCardCreated(card);
            return card;
        }
        catch (Exception)
        {
            return null;
        }
    }

    protected abstract TCard CreateCard(
        string filePath,
        long fileSize,
        DateTime dateModified,
        DateTime dateCreated,
        int width,
        int height);

    protected virtual void OnCardCreated(TCard card)
    {
    }
}
