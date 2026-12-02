using SceneGallery.PluginCore;

namespace KoikatsuSceneGallery.Services;

public sealed class CharacterCardCacheService : CardCacheService
{
    public CharacterCardCacheService(IAppLogger logger)
        : base(logger, AppFiles.CharacterCardCache, "CharacterCardCache")
    {
    }

    internal CharacterCardCacheService(
        IAppLogger logger,
        string cachePath,
        Func<string, Action<Stream>, Action<Exception>, DebouncedDiskPersistence> createPersistence)
        : base(logger, cachePath, "CharacterCardCache", createPersistence)
    {
    }
}
