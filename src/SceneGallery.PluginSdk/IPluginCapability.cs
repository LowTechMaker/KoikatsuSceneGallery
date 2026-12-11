namespace SceneGallery.PluginSdk;

/// <summary>Marker for what a plugin offers the app through <see cref="IPluginContext.Register{T}"/>.</summary>
public interface IPluginCapability
{
}

/// <summary>A capability tied to one platform.</summary>
public interface IProviderCapability : IPluginCapability
{
    /// <summary>
    /// Platform identifier, e.g. "pixiv" or "bepisdb". It is stored in the
    /// user's library (folders, sidecars), so it never changes.
    /// </summary>
    string ProviderId { get; }
}
