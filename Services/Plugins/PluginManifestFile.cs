using System.Text.Json;
using System.Text.RegularExpressions;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services.Plugins;

/// <summary>A browser profile slot as declared in plugin.json, with the host-only migration hint.</summary>
/// <param name="LegacyFolder">
/// Folder, relative to the plugin's data directory, that held this login before
/// the host owned profiles (e.g. "fanbox-webview2-profile"). Moved into the
/// profile the first time the profile is created.
/// </param>
internal sealed record ManifestBrowserProfile(string Slot, string DefaultProfile, bool AllowSeparate, string? LegacyFolder);

/// <summary>
/// plugin.json, schema 1, as written by the SDK's build targets
/// (PluginSdk/build/SceneGallery.PluginSdk.targets). Read without loading the plugin.
/// </summary>
internal sealed partial record PluginManifestFile(
    string Id,
    string Name,
    string Version,
    string Assembly,
    string EntryType,
    Version RequiredSdk,
    Version? RequiredCore,
    string? Description,
    string? UpdateUrl,
    IReadOnlyList<ManifestBrowserProfile> BrowserProfiles,
    IReadOnlyList<string> LegacyStorageNames)
{
    public const string FileName = "plugin.json";

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex ProfilePattern();

    public PluginManifest ToSdkManifest() => new(
        Id, Name, Version, Description, UpdateUrl, RequiredSdk, RequiredCore,
        [.. BrowserProfiles.Select(p => new BrowserProfileSlot(p.Slot, p.DefaultProfile, p.AllowSeparate))]);

    /// <exception cref="PluginManifestException">The text is not a valid schema-1 manifest; the message says what is wrong.</exception>
    public static PluginManifestFile Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new PluginManifestException($"plugin.json is not valid JSON: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new PluginManifestException("plugin.json must be a JSON object.");

            var schema = root.TryGetProperty("schema", out var schemaElement) && schemaElement.TryGetInt32(out var s) ? s : 0;
            if (schema != 1)
                throw new PluginManifestException($"plugin.json schema {schema} is not supported; this version of the app reads schema 1.");

            var id = RequiredString(root, "id");
            if (!IdPattern().IsMatch(id))
                throw new PluginManifestException($"plugin.json id '{id}' must be lower-case letters, digits and '-'.");

            var assembly = RequiredString(root, "assembly");
            if (assembly != Path.GetFileName(assembly) || !assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                throw new PluginManifestException($"plugin.json assembly '{assembly}' must be a .dll file name in the plugin's folder.");

            if (!root.TryGetProperty("requires", out var requires) || requires.ValueKind != JsonValueKind.Object)
                throw new PluginManifestException("plugin.json has no 'requires' object naming the SDK version the plugin needs.");
            var sdk = ParseVersion(RequiredString(requires, "sdk"), "requires.sdk");
            var coreText = OptionalString(requires, "core");
            var core = coreText is null ? null : ParseVersion(coreText, "requires.core");

            string? updateUrl = null;
            if (root.TryGetProperty("update", out var update) && update.ValueKind == JsonValueKind.Object)
                updateUrl = OptionalString(update, "url");

            var profiles = new List<ManifestBrowserProfile>();
            if (root.TryGetProperty("browserProfiles", out var profileArray) && profileArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in profileArray.EnumerateArray())
                {
                    var slot = RequiredString(entry, "slot");
                    var profile = RequiredString(entry, "defaultProfile");
                    if (!ProfilePattern().IsMatch(profile))
                        throw new PluginManifestException($"plugin.json browser profile '{profile}' must be lower-case letters, digits and '-'.");
                    if (profiles.Any(p => p.Slot == slot))
                        throw new PluginManifestException($"plugin.json declares browser profile slot '{slot}' twice.");
                    var legacyFolder = OptionalString(entry, "legacyFolder");
                    if (legacyFolder is not null && (Path.IsPathRooted(legacyFolder) || legacyFolder.Contains("..", StringComparison.Ordinal)))
                        throw new PluginManifestException($"plugin.json legacyFolder '{legacyFolder}' must be a folder inside the plugin's data directory.");
                    profiles.Add(new ManifestBrowserProfile(
                        slot,
                        profile,
                        entry.TryGetProperty("allowSeparate", out var allow) && allow.ValueKind == JsonValueKind.True,
                        legacyFolder));
                }
            }

            var legacyNames = new List<string>();
            if (root.TryGetProperty("legacyStorageNames", out var legacyArray) && legacyArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in legacyArray.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(entry.GetString()))
                        legacyNames.Add(entry.GetString()!);
                }
            }

            return new PluginManifestFile(
                id,
                RequiredString(root, "name"),
                RequiredString(root, "version"),
                assembly,
                RequiredString(root, "entryType"),
                sdk,
                core,
                OptionalString(root, "description"),
                updateUrl,
                profiles,
                legacyNames);
        }
    }

    private static string RequiredString(JsonElement parent, string name)
        => OptionalString(parent, name)
           ?? throw new PluginManifestException($"plugin.json is missing '{name}'.");

    private static string? OptionalString(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
           && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;

    private static Version ParseVersion(string text, string field)
        => System.Version.TryParse(text, out var version)
            ? version
            : throw new PluginManifestException($"plugin.json {field} '{text}' is not a version such as \"2.0\".");
}

internal sealed class PluginManifestException(string message) : Exception(message);
