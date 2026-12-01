namespace SceneGallery.PluginSdk;

public sealed record PluginUpdateRequest(
    string PluginName,
    string CurrentVersion,
    string UpdateUrl);

public sealed record PluginUpdateResult(
    string Version,
    string? DownloadUrl = null,
    string? Changelog = null);

/// <summary>
/// Checks a release source for newer versions of plugins. The host asks it
/// about every plugin whose manifest has an update address.
/// </summary>
public interface IUpdateSource : IPluginCapability
{
    /// <summary>Whether this source understands <see cref="PluginUpdateRequest.UpdateUrl"/>. No I/O.</summary>
    bool CanCheck(PluginUpdateRequest request);

    /// <summary>The latest release, or null when it could not be determined.</summary>
    Task<PluginUpdateResult?> CheckAsync(PluginUpdateRequest request, CancellationToken ct);
}
