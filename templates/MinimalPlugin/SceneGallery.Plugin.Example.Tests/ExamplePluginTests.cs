using NetArchTest.Rules;
using SceneGallery.PluginSdk;

namespace SceneGallery.Plugin.Example.Tests;

public sealed class ExamplePluginTests
{
    [Fact]
    public void SdkKeepsTheOneMajorRuntimeIdentity()
    {
        // The host loads the SDK once, into its own default context; plugins
        // must never ship a second copy. If this assertion fails, the package
        // version was bumped in a way that breaks every installed plugin.
        Assert.Equal(new Version(2, 0, 0, 0), typeof(IPlugin).Assembly.GetName().Version);
    }

    [Fact]
    public async Task InitializeRegistersTheAuthorSourceForThePlatform()
    {
        var context = new RecordingContext();
        await using var plugin = new ExamplePlugin();

        await plugin.InitializeAsync(context, CancellationToken.None);

        var source = Assert.IsAssignableFrom<IAuthorSource>(Assert.Single(context.Registered));
        Assert.Equal("example", source.ProviderId);
    }

    [Fact]
    public async Task ParsedAuthorResolvesUsingFakeSource()
    {
        var (plugin, source) = await InitializedPluginAsync();
        await using var _ = plugin;

        var parsed = source.TryParseFolderName("example_42");
        Assert.NotNull(parsed);
        var author = await source.GetAuthorAsync(parsed.Key, false, CancellationToken.None);
        Assert.Equal("Example Author", author?.Name);
        Assert.Equal("https://example.invalid/authors/42", author?.ProfileUrl);
    }

    [Theory]
    [InlineData("example_")]
    [InlineData("example_abc")]
    [InlineData("other_42")]
    public async Task ParserRejectsUnrecognizedFolder(string name)
    {
        var (plugin, source) = await InitializedPluginAsync();
        await using var _ = plugin;
        Assert.Null(source.TryParseFolderName(name));
    }

    [Fact]
    public async Task MissingOrForeignAuthorReturnsNull()
    {
        var (plugin, source) = await InitializedPluginAsync();
        await using var _ = plugin;
        Assert.Null(await source.GetAuthorAsync(new AuthorKey("other", "42"), false, CancellationToken.None));
        Assert.Null(await source.GetAuthorAsync(new AuthorKey("example", "99"), false, CancellationToken.None));
    }

    [Fact]
    public async Task CancellationAndDisposalAreNotReportedAsMissing()
    {
        var context = new RecordingContext();
        var plugin = new ExamplePlugin();
        await plugin.InitializeAsync(context, CancellationToken.None);
        var source = (IAuthorSource)context.Registered.Single();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            source.GetAuthorAsync(new AuthorKey("example", "42"), false, new CancellationToken(true)));

        await plugin.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            source.GetAuthorAsync(new AuthorKey("example", "42"), false, CancellationToken.None));
    }

    [Fact]
    public void ArchitectureHasOnePublicEntryAndPureParser()
    {
        var assembly = typeof(ExamplePlugin).Assembly;
        Assert.Equal([typeof(ExamplePlugin)], assembly.GetExportedTypes());
        var parser = Types.InAssembly(assembly).That().HaveName(nameof(ExampleFolderParser));
        Assert.Single(parser.GetTypes());
        Assert.True(parser.ShouldNot().HaveDependencyOnAny("System.Net.Http", "System.IO.File", typeof(ExamplePlugin).FullName!, typeof(ExampleAuthorService).FullName!, typeof(ExampleAuthorSource).FullName!).GetResult().IsSuccessful);
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference => reference.Name!.StartsWith("KoikatsuSceneGallery") || reference.Name.StartsWith("NetArchTest"));
    }

    private static async Task<(ExamplePlugin Plugin, IAuthorSource Source)> InitializedPluginAsync()
    {
        var context = new RecordingContext();
        var plugin = new ExamplePlugin();
        await plugin.InitializeAsync(context, CancellationToken.None);
        return (plugin, (IAuthorSource)context.Registered.Single());
    }

    /// <summary>
    /// A stand-in for the host. Plugins only need the parts they use; the rest
    /// throws so a template copied from here does not silently depend on them.
    /// </summary>
    private sealed class RecordingContext : IPluginContext
    {
        public List<IPluginCapability> Registered { get; } = [];

        public PluginManifest Manifest { get; } = new(
            "example", "Example", "0.0.0-dev", null, null, new Version(2, 0), null, []);

        public string StorageDirectory => Path.GetTempPath();

        public string Language => "en";

        public IPluginLog Log { get; } = new SilentLog();

        public IPluginSettings Settings { get; } = new NoSettings();

        public IUserInteraction User => throw new NotSupportedException();

        public IBrowserProfiles Browser => throw new NotSupportedException();

        public CancellationToken Stopping => CancellationToken.None;

        public void Register<T>(T capability) where T : class, IPluginCapability => Registered.Add(capability);

        public void AddAction(PluginAction action) => throw new NotSupportedException();
    }

    private sealed class SilentLog : IPluginLog
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? exception = null) { }
    }

    private sealed class NoSettings : IPluginSettings
    {
        private readonly Dictionary<string, string?> _values = [];
        public void Define(IReadOnlyList<SettingDefinition> definitions) { }
        public void ImportLegacy(Func<IReadOnlyDictionary<string, string?>?> readLegacy) { }
        public string? Get(string key) => _values.GetValueOrDefault(key);
        public void Set(string key, string? value) => _values[key] = value;
        // Written out so the compiler does not warn about an unused event.
        public event Action<string>? Changed { add { } remove { } }
    }
}
