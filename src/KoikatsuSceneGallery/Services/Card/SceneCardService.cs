using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Services;

public class SceneCardService : PngCardScanService<SceneCard>
{
    protected override SceneCard CreateCard(
        string filePath, long fileSize, DateTime dateModified, DateTime dateCreated, int width, int height) =>
        new()
        {
            FilePath = filePath,
            FileSize = fileSize,
            DateModified = dateModified,
            DateCreated = dateCreated,
            Width = width,
            Height = height,
        };
}
