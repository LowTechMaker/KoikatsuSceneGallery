namespace SceneGallery.PluginSdk;

/// <summary>
/// Services the host gives one plugin. Valid from
/// <see cref="IPlugin.InitializeAsync"/> until the plugin is disposed.
/// </summary>
public interface IPluginContext
{
    /// <summary>The plugin's own manifest, as the host read it.</summary>
    PluginManifest Manifest { get; }

    /// <summary>Per-plugin data directory, guaranteed to exist.</summary>
    string StorageDirectory { get; }

    /// <summary>
    /// BCP-47 tag of the language the app's UI is displayed in (e.g. "zh-Hant",
    /// "en-US"). Plugins that fetch localized data ask their backend for it.
    /// </summary>
    string Language { get; }

    IPluginLog Log { get; }

    /// <summary>User-facing settings, stored and protected by the host.</summary>
    IPluginSettings Settings { get; }

    IUserInteraction User { get; }

    /// <summary>Browser profiles the host owns and lends to plugins.</summary>
    IBrowserProfiles Browser { get; }

    /// <summary>Cancelled when the host starts shutting the plugin down.</summary>
    CancellationToken Stopping { get; }

    /// <summary>
    /// Offers <paramref name="capability"/> to the app under its type
    /// <typeparamref name="T"/>. Only during <see cref="IPlugin.InitializeAsync"/>.
    /// A second provider with the same <see cref="IProviderCapability.ProviderId"/>
    /// for the same capability is refused and reported on the plugin's status.
    /// </summary>
    void Register<T>(T capability) where T : class, IPluginCapability;

    /// <summary>Adds a button to the plugin's settings dialog. Only during initialization.</summary>
    void AddAction(PluginAction action);
}

/// <summary>Writes to the app's plugin log, prefixed with the plugin id. Never throws.</summary>
public interface IPluginLog
{
    void Info(string message);

    void Warn(string message);

    void Error(string message, Exception? exception = null);
}

/// <summary>Things only the user can do.</summary>
public interface IUserInteraction
{
    /// <summary>
    /// Asks for a single text value in a modal dialog. Returns the entered
    /// string, or null when the user cancelled or the app cannot show UI.
    /// </summary>
    Task<string?> RequestTextAsync(string title, string message, string? placeholder, CancellationToken ct);

    /// <summary>Opens a local file, folder or web address with the user's default handler.</summary>
    Task OpenAsync(string pathOrUrl);
}

/// <summary>
/// A button in the plugin's settings dialog, such as "Clear cache" or "Sign in".
/// The host disables the button while <see cref="RunAsync"/> runs and reports
/// an exception from it to the user.
/// </summary>
public sealed record PluginAction(
    string Key,
    string Label,
    string? Description,
    string ButtonText,
    Func<CancellationToken, Task> RunAsync);
