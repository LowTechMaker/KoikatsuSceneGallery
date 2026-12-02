using System.Text.Json;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Reads the settings file once at start-up for two uses: the UI language, needed
/// before any resource loads, and the whole config, needed a moment later to build the
/// app (startup performance phase 2; it was two reads, one per use). Pure .NET for tests.
/// </summary>
public static class StartupConfigFile
{
    /// <summary>
    /// The config in <paramref name="path"/>, read with one call of
    /// <paramref name="readAllBytes"/>. Missing, unreadable or not a config gives
    /// <paramref name="defaults"/>; when the JSON is sound but does not fit the config
    /// type, the defaults still get its <c>Language</c> through
    /// <paramref name="setLanguage"/>, as the language-only read always did.
    /// </summary>
    public static T Read<T>(
        string path,
        Func<T> defaults,
        Action<T, string> setLanguage,
        JsonSerializerOptions? options = null,
        Func<string, byte[]?>? readAllBytes = null) where T : class
    {
        readAllBytes ??= ReadShared;
        byte[]? bytes;
        try
        {
            bytes = readAllBytes(path);
        }
        catch (Exception)
        {
            // Like LoadConfigAsync: an unreadable config never takes the app down.
            return defaults();
        }
        if (bytes is null || bytes.Length == 0) return defaults();

        try
        {
            return JsonSerializer.Deserialize<T>(bytes, options) ?? defaults();
        }
        catch (Exception)
        {
            var fallback = defaults();
            setLanguage(fallback, LanguageFrom(bytes));
            return fallback;
        }
    }

    /// <summary>The trimmed string <c>Language</c> of a JSON object; "" for anything else.</summary>
    public static string LanguageFrom(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("Language", out var language)
                && language.ValueKind == JsonValueKind.String
                    ? language.GetString()?.Trim() ?? ""
                    : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    /// <summary>The file's bytes, shared so a save replacing it is not blocked; null when it is not there.</summary>
    private static byte[]? ReadShared(string path)
    {
        if (!File.Exists(path)) return null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}

/// <summary>
/// A value handed over exactly once: the start-up config from the app's constructor to
/// its launch. After it is taken, every later read goes back to the file, so a setting
/// saved since is never answered from this copy.
/// </summary>
public sealed class TakeOnce<T> where T : class
{
    private T? _value;

    public void Set(T value) => Interlocked.Exchange(ref _value, value);

    /// <summary>The value, the first time; null after that, or when none was set.</summary>
    public T? Take() => Interlocked.Exchange(ref _value, null);
}
