namespace SceneGallery.PluginSdk;

/// <summary>
/// What a plugin's <c>plugin.json</c> declares, as handed to the plugin. The
/// host reads the file without loading the plugin, so a plugin that cannot
/// load is still listed with its name and the reason.
/// </summary>
/// <param name="Id">
/// Stable identifier, lower-case. Names the plugin's data directory, so it
/// must never change between releases.
/// </param>
/// <param name="Name">Display name.</param>
/// <param name="Version">The plugin's version, e.g. "2.0.0".</param>
/// <param name="Description">One or two sentences for the plugin list.</param>
/// <param name="UpdateUrl">Where an update source looks for newer releases.</param>
/// <param name="RequiredSdk">Lowest SDK version the plugin was built against.</param>
/// <param name="RequiredCore">Lowest shared Core version it needs, or null when it does not use Core.</param>
/// <param name="BrowserProfiles">Browser profile slots the plugin may acquire.</param>
public sealed record PluginManifest(
    string Id,
    string Name,
    string Version,
    string? Description,
    string? UpdateUrl,
    Version RequiredSdk,
    Version? RequiredCore,
    IReadOnlyList<BrowserProfileSlot> BrowserProfiles);

/// <summary>
/// A browser profile a plugin uses, under a name of the plugin's choosing.
/// </summary>
/// <param name="Slot">The plugin's name for it, passed to <see cref="IBrowserProfiles.AcquireAsync"/>.</param>
/// <param name="DefaultProfile">
/// The host profile the slot maps to unless the user says otherwise. Plugins
/// that sign in to the same account name the same profile, e.g. "pixiv-account".
/// </param>
/// <param name="AllowSeparate">Whether the user may give this plugin its own profile instead.</param>
public sealed record BrowserProfileSlot(string Slot, string DefaultProfile, bool AllowSeparate);
