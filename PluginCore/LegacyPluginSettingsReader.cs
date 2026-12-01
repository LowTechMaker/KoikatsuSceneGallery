using System.Text.Json;

namespace SceneGallery.PluginCore;

/// <summary>
/// Reads a settings file written by an SDK 1.x plugin, for
/// <c>IPluginSettings.ImportLegacy</c>. Those files were one flat JSON object
/// with camelCase keys, string/boolean/number values, and some strings
/// protected with <see cref="DpapiSecretProtector"/>.
/// </summary>
public static class LegacyPluginSettingsReader
{
    /// <summary>
    /// The file's top-level values as text, or null when the file does not exist.
    /// Booleans become "true"/"false", numbers keep their JSON text, nested
    /// objects and arrays are skipped. Keys in <paramref name="secretKeys"/> are
    /// decrypted; one that cannot be decrypted (another PC or Windows user) is
    /// returned as null and logged, so the user is asked to enter it again.
    /// </summary>
    /// <exception cref="JsonException">The file is not a JSON object.</exception>
    /// <exception cref="IOException">The file exists but cannot be read.</exception>
    public static IReadOnlyDictionary<string, string?>? Read(
        string path,
        IReadOnlyCollection<string> secretKeys,
        Action<string> log)
    {
        if (!File.Exists(path))
            return null;

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException($"Legacy settings file '{Path.GetFileName(path)}' is not a JSON object.");

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            string? value;
            switch (property.Value.ValueKind)
            {
                case JsonValueKind.String:
                    value = property.Value.GetString();
                    break;
                case JsonValueKind.True:
                case JsonValueKind.False:
                    value = property.Value.GetBoolean() ? "true" : "false";
                    break;
                case JsonValueKind.Number:
                    value = property.Value.GetRawText();
                    break;
                case JsonValueKind.Null:
                    value = null;
                    break;
                default:
                    continue;
            }

            if (secretKeys.Contains(property.Name))
                value = DpapiSecretProtector.Unprotect(value, property.Name, log, out _);

            values[property.Name] = value;
        }

        return values;
    }
}
