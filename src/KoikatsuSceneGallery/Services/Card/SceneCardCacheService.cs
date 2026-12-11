using SceneGallery.PluginCore;

namespace KoikatsuSceneGallery.Services;

public sealed class SceneCardCacheService : CardCacheService
{
    public SceneCardCacheService(IAppLogger logger)
        : base(logger, AppFiles.SceneCardCache, "SceneCardCache")
    {
    }

    internal SceneCardCacheService(
        IAppLogger logger,
        string cachePath,
        Func<string, Action<Stream>, Action<Exception>, DebouncedDiskPersistence> createPersistence)
        : base(logger, cachePath, "SceneCardCache", createPersistence)
    {
    }
}
