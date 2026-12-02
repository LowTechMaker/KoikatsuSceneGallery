using SceneGallery.PluginCore;

namespace KoikatsuSceneGallery.Services;

public sealed class CoordinateCardCacheService : CardCacheService
{
    public CoordinateCardCacheService(IAppLogger logger)
        : base(logger, AppFiles.CoordinateCardCache, "CoordinateCardCache")
    {
    }

    internal CoordinateCardCacheService(
        IAppLogger logger,
        string cachePath,
        Func<string, Action<Stream>, Action<Exception>, DebouncedDiskPersistence> createPersistence)
        : base(logger, cachePath, "CoordinateCardCache", createPersistence)
    {
    }
}
