namespace SceneGallery.PluginSdk;

/// <summary>How the host edits and stores a setting.</summary>
public enum SettingKind
{
    Text,

    /// <summary>Shown masked and stored encrypted for the current Windows user.</summary>
    Secret,

    /// <summary>Validated by the host; <see cref="IPluginSettings.Get"/> returns the invariant-culture digits.</summary>
    Integer,

    /// <summary><see cref="IPluginSettings.Get"/> returns "true" or "false".</summary>
    Boolean,
}

/// <summary>One user-facing setting of a plugin.</summary>
public sealed record SettingDefinition(
    string Key,
    string Label,
    string? Description,
    SettingKind Kind,
    string? DefaultValue = null);

/// <summary>
/// The plugin's settings. The host owns the file, the encryption of secrets
/// and the settings dialog; the plugin declares the keys and reads values.
/// </summary>
public interface IPluginSettings
{
    /// <summary>Declares the settings. Once, during initialization.</summary>
    void Define(IReadOnlyList<SettingDefinition> definitions);

    /// <summary>
    /// Brings values over from a settings file of an earlier plugin version.
    /// Runs <paramref name="readLegacy"/> only when the host has no settings
    /// for this plugin yet; it returns null when there is nothing to bring
    /// over. Keys not declared through <see cref="Define"/> are ignored. When
    /// it throws, the host logs it, keeps the old file and uses defaults.
    /// Call after <see cref="Define"/>.
    /// </summary>
    void ImportLegacy(Func<IReadOnlyDictionary<string, string?>?> readLegacy);

    /// <summary>The value, or the declared default. Secrets come back decrypted.</summary>
    string? Get(string key);

    /// <summary>Stores a value the plugin itself decided on; the host persists it.</summary>
    void Set(string key, string? value);

    /// <summary>Raised with the key after a value changed, from any thread.</summary>
    event Action<string>? Changed;
}
