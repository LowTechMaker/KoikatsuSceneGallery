using System.Text.Json;

namespace SceneGallery.PluginCore.Tests;

public sealed class LegacyPluginSettingsReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("plugincore-legacy-").FullName;
    private readonly List<string> _log = [];

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string WriteFile(string content)
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void MissingFile_ReturnsNull()
    {
        var result = LegacyPluginSettingsReader.Read(Path.Combine(_dir, "nope.json"), [], _log.Add);

        Assert.Null(result);
    }

    [Fact]
    public void CorruptFile_Throws_SoTheHostKeepsTheFileAndUsesDefaults()
    {
        var path = WriteFile("{ not json");

        Assert.ThrowsAny<JsonException>(() => LegacyPluginSettingsReader.Read(path, [], _log.Add));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void NonObjectRoot_Throws()
    {
        var path = WriteFile("[1, 2]");

        Assert.Throws<JsonException>(() => LegacyPluginSettingsReader.Read(path, [], _log.Add));
    }

    [Fact]
    public void Values_AreConvertedToText_NestedValuesSkipped()
    {
        // Shape of PixivAuthorsPlugin/PluginSettings.cs SettingsDocument (camelCase, nulls omitted).
        var path = WriteFile("""
            {
              "destinationFolderName": "Pixiv",
              "usesRatingFolders": false,
              "retryCount": 3,
              "nothing": null,
              "nested": { "a": 1 },
              "list": [1]
            }
            """);

        var result = LegacyPluginSettingsReader.Read(path, [], _log.Add)!;

        Assert.Equal("Pixiv", result["destinationFolderName"]);
        Assert.Equal("false", result["usesRatingFolders"]);
        Assert.Equal("3", result["retryCount"]);
        Assert.True(result.ContainsKey("nothing"));
        Assert.Null(result["nothing"]);
        Assert.False(result.ContainsKey("nested"));
        Assert.False(result.ContainsKey("list"));
    }

    [Fact]
    public void ProtectedSecret_IsDecrypted()
    {
        var stored = DpapiSecretProtector.Protect("secret-value");
        var path = WriteFile(JsonSerializer.Serialize(new Dictionary<string, string?> { ["apiKey"] = stored }));

        var result = LegacyPluginSettingsReader.Read(path, ["apiKey"], _log.Add)!;

        Assert.Equal("secret-value", result["apiKey"]);
    }

    [Fact]
    public void PlaintextSecretFromBeforeEncryption_IsReturnedAsIs()
    {
        var path = WriteFile("""{ "apiKey": "plain-old-value" }""");

        var result = LegacyPluginSettingsReader.Read(path, ["apiKey"], _log.Add)!;

        Assert.Equal("plain-old-value", result["apiKey"]);
    }

    [Fact]
    public void UndecryptableSecret_BecomesNull_AndIsLogged()
    {
        var path = WriteFile($$"""{ "apiKey": "{{DpapiSecretProtector.Prefix}}AAAA" }""");

        var result = LegacyPluginSettingsReader.Read(path, ["apiKey"], _log.Add)!;

        Assert.Null(result["apiKey"]);
        Assert.Contains(_log, line => line.Contains("apiKey", StringComparison.Ordinal));
    }

    [Fact]
    public void NonSecretKey_IsNotDecrypted()
    {
        var stored = DpapiSecretProtector.Protect("secret-value")!;
        var path = WriteFile(JsonSerializer.Serialize(new Dictionary<string, string?> { ["other"] = stored }));

        var result = LegacyPluginSettingsReader.Read(path, ["apiKey"], _log.Add)!;

        Assert.Equal(stored, result["other"]);
    }
}
