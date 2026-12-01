using System.Globalization;
using System.Text.Json;
using SceneGallery.PluginCore;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services.Plugins;

/// <summary>
/// One plugin's settings, owned by the host: <c>host-settings.json</c> in the
/// plugin's data directory, <c>{ "schema": 1, "values": { key: value } }</c>.
/// Secret values are stored DPAPI-protected for the current Windows user.
/// </summary>
/// <remarks>
/// Values of keys the plugin no longer declares stay in the file, so going
/// back to an older plugin version does not lose them. A file that cannot be
/// read is moved aside (never deleted) and the plugin runs on defaults.
/// </remarks>
internal sealed class PluginSettingsStore : IPluginSettings
{
    public const string FileName = "host-settings.json";
    private const int Schema = 1;

    private readonly string _path;
    private readonly Action<string> _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);
    // Keys that were encrypted on disk stay encrypted even if no longer declared Secret.
    private readonly HashSet<string> _storedProtected = new(StringComparer.Ordinal);
    private Dictionary<string, SettingDefinition> _definitions = new(StringComparer.Ordinal);
    private IReadOnlyList<SettingDefinition> _ordered = [];
    private bool _defined;
    private bool _sealed;
    private readonly bool _existed;

    public PluginSettingsStore(string storageDirectory, Action<string> log)
    {
        _path = Path.Combine(storageDirectory, FileName);
        _log = log;
        _existed = File.Exists(_path);
        if (_existed)
            LoadFile();
    }

    public event Action<string>? Changed;

    /// <summary>Declared settings in declaration order, for the settings dialog.</summary>
    public IReadOnlyList<SettingDefinition> Definitions
    {
        get { lock (_gate) return _ordered; }
    }

    /// <summary>No more <see cref="Define"/> or <see cref="ImportLegacy"/>; called when initialization ends.</summary>
    public void Seal()
    {
        lock (_gate) _sealed = true;
    }

    public void Define(IReadOnlyList<SettingDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        lock (_gate)
        {
            if (_sealed) throw new InvalidOperationException("Settings can only be defined during InitializeAsync.");
            if (_defined) throw new InvalidOperationException("Settings were already defined.");

            var byKey = new Dictionary<string, SettingDefinition>(StringComparer.Ordinal);
            foreach (var definition in definitions)
            {
                if (string.IsNullOrWhiteSpace(definition.Key))
                    throw new ArgumentException("A setting has an empty key.", nameof(definitions));
                if (!byKey.TryAdd(definition.Key, definition))
                    throw new ArgumentException($"Setting '{definition.Key}' is defined twice.", nameof(definitions));
                if (definition.DefaultValue is not null)
                    Normalize(definition, definition.DefaultValue);
            }

            _definitions = byKey;
            _ordered = [.. definitions];
            _defined = true;

            // A value in the file that no longer fits its kind (the plugin
            // changed it) is dropped in memory only; the default applies.
            foreach (var definition in definitions)
            {
                if (_values.TryGetValue(definition.Key, out var stored) && stored is not null
                    && TryNormalize(definition, stored) is null)
                {
                    _log($"Setting '{definition.Key}' had a value that is not a valid {definition.Kind}; using the default.");
                    _values.Remove(definition.Key);
                }
            }
        }
    }

    public void ImportLegacy(Func<IReadOnlyDictionary<string, string?>?> readLegacy)
    {
        ArgumentNullException.ThrowIfNull(readLegacy);
        lock (_gate)
        {
            if (_sealed) throw new InvalidOperationException("Legacy settings can only be imported during InitializeAsync.");
            if (!_defined) throw new InvalidOperationException("Call Define before ImportLegacy.");
        }

        if (_existed) return;

        IReadOnlyDictionary<string, string?>? legacy;
        try
        {
            legacy = readLegacy();
        }
        catch (Exception ex)
        {
            // Keep the old file where it is (the plugin owns it); run on defaults.
            _log($"Importing earlier settings failed, using defaults; the old settings file was left unchanged: {ex.GetType().Name}: {ex.Message}");
            return;
        }
        if (legacy is null) return;

        var imported = 0;
        lock (_gate)
        {
            foreach (var (key, value) in legacy)
            {
                if (!_definitions.TryGetValue(key, out var definition) || value is null)
                    continue;
                var normalized = TryNormalize(definition, value);
                if (normalized is null)
                {
                    _log($"Earlier setting '{key}' is not a valid {definition.Kind}; skipped.");
                    continue;
                }
                _values[key] = normalized;
                imported++;
            }
            if (imported > 0) SaveLocked();
        }
        _log($"Imported {imported} setting(s) from the earlier plugin version.");
    }

    public string? Get(string key)
    {
        lock (_gate)
        {
            var definition = Definition(key);
            return _values.TryGetValue(key, out var value) ? value : definition.DefaultValue;
        }
    }

    public void Set(string key, string? value)
    {
        lock (_gate)
        {
            var definition = Definition(key);
            var normalized = value is null ? null : Normalize(definition, value);
            if (_values.TryGetValue(key, out var old) && old == normalized) return;
            if (normalized is null) _values.Remove(key);
            else _values[key] = normalized;
            SaveLocked();
        }
        Changed?.Invoke(key);
    }

    /// <summary>
    /// The settings dialog's save. Same as <see cref="Set"/>, but empty text
    /// means "back to default" and the exception message is meant for the user.
    /// </summary>
    /// <exception cref="ArgumentException">The value does not fit the setting's kind.</exception>
    public void SetFromUser(string key, string? value)
        => Set(key, string.IsNullOrEmpty(value) ? null : value);

    private SettingDefinition Definition(string key)
    {
        if (!_defined) throw new InvalidOperationException("Settings were not defined.");
        return _definitions.TryGetValue(key, out var definition)
            ? definition
            : throw new ArgumentException($"Setting '{key}' is not defined.", nameof(key));
    }

    private static string Normalize(SettingDefinition definition, string value)
        => TryNormalize(definition, value)
           ?? throw new ArgumentException(definition.Kind switch
           {
               SettingKind.Integer => $"{definition.Label}: enter a whole number.",
               SettingKind.Boolean => $"{definition.Label}: must be true or false.",
               _ => $"{definition.Label}: invalid value.",
           });

    private static string? TryNormalize(SettingDefinition definition, string value) => definition.Kind switch
    {
        SettingKind.Integer => long.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n.ToString(CultureInfo.InvariantCulture)
            : null,
        SettingKind.Boolean => bool.TryParse(value.Trim(), out var b) ? (b ? "true" : "false") : null,
        _ => value,
    };

    private void LoadFile()
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(_path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schema", out var schema) || !schema.TryGetInt32(out var s) || s != Schema
                || !root.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object)
                throw new JsonException($"not a schema-{Schema} settings file");

            foreach (var property in values.EnumerateObject())
            {
                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.String:
                        var stored = property.Value.GetString();
                        if (stored is not null && stored.StartsWith(DpapiSecretProtector.Prefix, StringComparison.Ordinal))
                        {
                            _storedProtected.Add(property.Name);
                            var plaintext = DpapiSecretProtector.Unprotect(stored, property.Name, _log, out _);
                            // Undecryptable (other user or machine): treat as unset rather than keep ciphertext.
                            if (plaintext is not null) _values[property.Name] = plaintext;
                        }
                        else
                        {
                            _values[property.Name] = stored;
                        }
                        break;
                    case JsonValueKind.Null:
                        _values[property.Name] = null;
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _values.Clear();
            var aside = $"{_path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}";
            try
            {
                File.Move(_path, aside);
                _log($"Settings file could not be read ({ex.Message}); moved to {Path.GetFileName(aside)}, using defaults.");
            }
            catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
            {
                _log($"Settings file could not be read ({ex.Message}) or moved aside ({moveEx.Message}); using defaults this session.");
            }
        }
    }

    private void SaveLocked()
    {
        try
        {
            AtomicFileWriter.Write(_path, stream =>
            {
                using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
                writer.WriteStartObject();
                writer.WriteNumber("schema", Schema);
                writer.WriteStartObject("values");
                foreach (var (key, value) in _values.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    var secret = (_definitions.TryGetValue(key, out var definition) && definition.Kind == SettingKind.Secret)
                                 || _storedProtected.Contains(key);
                    var stored = secret ? DpapiSecretProtector.Protect(value) : value;
                    if (stored is null) writer.WriteNull(key);
                    else writer.WriteString(key, stored);
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            // The value stays in effect for this session.
            _log($"Saving settings failed: {ex.Message}");
        }
    }
}
