using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using Microsoft.UI.Dispatching;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.IntegrationTests;

public sealed partial class AuthorInfoDynamicProvidersTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sg-author-dynamic-" + Guid.NewGuid().ToString("N"));

    public AuthorInfoDynamicProvidersTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void UpdateProviders_AddingProvider_UpdatesProviderInfosAndResolvesOnRebuild()
    {
        var controller = DispatcherActivation.Run(DispatcherQueueController.CreateOnDedicatedThread);
        var authorDir = Path.Combine(_root, "FANBOX", "Remote Author (creator01)");
        Directory.CreateDirectory(authorDir);

        var local = new LocalFolderSource();
        var remote = new BracketIdSource("fanbox");
        var service = new AuthorInfoService([local], controller.DispatcherQueue, new SilentLogger());
        service.UpdateRoots([_root]);

        var scene = new SceneCard { FilePath = Path.Combine(authorDir, "scene.png") };
        var cards = new ObservableCollection<SceneCard>();
        service.Attach(cards, AuthorCardKind.Scene);
        cards.Add(scene);
        Assert.Null(scene.Author);

        var providersChanged = 0;
        var authorsChanged = 0;
        service.ProvidersChanged += () => providersChanged++;
        service.AuthorsChanged += () => authorsChanged++;

        var updated = service.UpdateProviders(
            [remote, local],
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["fanbox"] = "FANBOX" });

        Assert.True(updated);
        Assert.Equal(1, providersChanged);
        Assert.Equal(1, authorsChanged);
        Assert.Equal(["fanbox", "local"], service.ProviderInfos.Select(p => p.ProviderId));
        Assert.Equal("FANBOX", service.ProviderInfos.First(p => p.ProviderId == "fanbox").DisplayName);

        service.RebuildAssignments(cards, [], []);

        Assert.NotNull(scene.Author);
        Assert.Equal("fanbox", scene.Author.Key.ProviderId);
        Assert.Equal("creator01", scene.Author.Key.Id);
        var summary = Assert.Single(service.GetSummaries());
        Assert.Equal("fanbox", summary.Display.Key.ProviderId);
    }

    [Fact]
    public void UpdateProviders_RemovingProvider_PrunesDisplaysAndClearsCardAuthorOnRebuild()
    {
        var controller = DispatcherActivation.Run(DispatcherQueueController.CreateOnDedicatedThread);
        var authorDir = Path.Combine(_root, "Remote Author (creator02)");
        Directory.CreateDirectory(authorDir);

        var remote = new BracketIdSource("fanbox");
        var local = new LocalFolderSource();
        var service = new AuthorInfoService([remote, local], controller.DispatcherQueue, new SilentLogger());
        service.UpdateRoots([_root]);

        var scene = new SceneCard { FilePath = Path.Combine(authorDir, "scene.png") };
        var cards = new ObservableCollection<SceneCard>();
        service.Attach(cards, AuthorCardKind.Scene);
        cards.Add(scene);
        Assert.Single(service.GetSummaries());

        var updated = service.UpdateProviders([local]);

        Assert.True(updated);
        Assert.Equal(["local"], service.ProviderInfos.Select(p => p.ProviderId));
        Assert.Empty(service.GetSummaries());

        service.RebuildAssignments(cards, [], []);

        Assert.Null(scene.Author);
        Assert.Empty(service.GetSummaries());
    }

    [Fact]
    public void UpdateProviders_UnchangedSnapshot_ReturnsFalseAndRaisesNoEvents()
    {
        var controller = DispatcherActivation.Run(DispatcherQueueController.CreateOnDedicatedThread);
        var remote = new BracketIdSource("fanbox");
        var local = new LocalFolderSource();
        var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["fanbox"] = "FANBOX" };
        var service = new AuthorInfoService([remote, local], controller.DispatcherQueue, new SilentLogger(), destinations);

        var providersChanged = 0;
        var authorsChanged = 0;
        service.ProvidersChanged += () => providersChanged++;
        service.AuthorsChanged += () => authorsChanged++;

        var updated = service.UpdateProviders([remote, local], destinations);

        Assert.False(updated);
        Assert.Equal(0, providersChanged);
        Assert.Equal(0, authorsChanged);
    }

    [Fact]
    public void UpdateProviders_StartingEmpty_AttachesAndResolvesOnceProviderArrives()
    {
        var controller = DispatcherActivation.Run(DispatcherQueueController.CreateOnDedicatedThread);
        var authorDir = Path.Combine(_root, "Empty Start (creator03)");
        Directory.CreateDirectory(authorDir);

        var service = new AuthorInfoService([], controller.DispatcherQueue, new SilentLogger());
        service.UpdateRoots([_root]);

        var cards = new ObservableCollection<SceneCard>();
        service.Attach(cards, AuthorCardKind.Scene);

        var remote = new BracketIdSource("fanbox");
        Assert.True(service.UpdateProviders([remote]));

        var scene = new SceneCard { FilePath = Path.Combine(authorDir, "scene.png") };
        cards.Add(scene);
        Assert.NotNull(scene.Author);
        Assert.Equal("fanbox", scene.Author.Key.ProviderId);

        var authorsChanged = 0;
        service.AuthorsChanged += () => authorsChanged++;

        Assert.True(service.UpdateProviders([]));
        service.RebuildAssignments(cards, [], []);

        Assert.Null(scene.Author);
        Assert.Empty(service.GetSummaries());
        Assert.True(authorsChanged >= 1);
    }

    [Fact]
    public async Task PluginServiceConstructor_ReactsToCapabilityRegistrationAndIgnoresUnchangedPluginsChanged()
    {
        var controller = DispatcherActivation.Run(DispatcherQueueController.CreateOnDedicatedThread);
        var storageDir = Path.Combine(_root, "plugin-data");
        var pluginsDir = Path.Combine(_root, "plugins");
        Directory.CreateDirectory(storageDir);
        Directory.CreateDirectory(pluginsDir);

        var pluginService = new PluginService(new SilentLogger(), storageDir, pluginsDir);
        using var service = new AuthorInfoService(pluginService, controller.DispatcherQueue, new SilentLogger());

        var providersChanged = 0;
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.ProvidersChanged += () =>
        {
            Interlocked.Increment(ref providersChanged);
            registered.TrySetResult();
        };

        var remote = new BracketIdSource("fanbox");
        pluginService.RegisterBuiltIn("test.fanbox", remote);

        await registered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(service.ProviderInfos, p => p.ProviderId == "fanbox");
        Assert.Equal(1, Volatile.Read(ref providersChanged));

        await pluginService.LoadAsync("en");

        var flushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(controller.DispatcherQueue.TryEnqueue(() => flushed.TrySetResult()));
        await flushed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Volatile.Read(ref providersChanged));
    }

    [Fact]
    public void SuppressionCoalescesBatchAddsAndRebuildsIntoSingleAuthorsChanged()
    {
        var controller = DispatcherActivation.Run(DispatcherQueueController.CreateOnDedicatedThread);
        var authorDir = Path.Combine(_root, "Batch Author (creator09)");
        Directory.CreateDirectory(authorDir);

        var remote = new BracketIdSource("fanbox");
        var service = new AuthorInfoService([remote], controller.DispatcherQueue, new SilentLogger());
        service.UpdateRoots([_root]);

        var cards = new ObservableCollection<SceneCard>();
        service.Attach(cards, AuthorCardKind.Scene);

        var authorsChanged = 0;
        service.AuthorsChanged += () => authorsChanged++;

        using (var batch = service.DeferNotifications())
        {
            for (var i = 0; i < 50; i++)
                cards.Add(new SceneCard { FilePath = Path.Combine(authorDir, $"scene_{i}.png") });
            service.RebuildAssignments(cards, [], []);
            Assert.Equal(0, authorsChanged);
            Assert.NotNull(cards[0].Author);
            Assert.NotNull(cards[49].Author);
            batch.Dispose();
            Assert.Equal(1, authorsChanged);
        }

        Assert.Equal(1, authorsChanged);
    }

    [Fact]
    public void AuthorsVersionIncrementsOnlyWhenAuthorsChange()
    {
        var controller = DispatcherActivation.Run(DispatcherQueueController.CreateOnDedicatedThread);
        var authorDir = Path.Combine(_root, "Version Author (creator10)");
        Directory.CreateDirectory(authorDir);

        var remote = new BracketIdSource("fanbox");
        var service = new AuthorInfoService([remote], controller.DispatcherQueue, new SilentLogger());
        service.UpdateRoots([_root]);

        var v0 = service.AuthorsVersion;
        Assert.Equal(v0, service.AuthorsVersion);

        var cards = new ObservableCollection<SceneCard>();
        service.Attach(cards, AuthorCardKind.Scene);
        cards.Add(new SceneCard { FilePath = Path.Combine(authorDir, "scene_0.png") });
        var v1 = service.AuthorsVersion;
        Assert.True(v1 > v0);

        using (service.DeferNotifications())
        {
            cards.Add(new SceneCard { FilePath = Path.Combine(authorDir, "scene_1.png") });
            Assert.Equal(v1, service.AuthorsVersion);
        }

        Assert.True(service.AuthorsVersion > v1);
    }

    private sealed partial class BracketIdSource(string providerId) : IAuthorSource
    {
        [GeneratedRegex(@"^(?<name>.+?)\s*\((?<id>[A-Za-z][A-Za-z0-9_-]{1,63})\)$", RegexOptions.CultureInvariant)]
        private static partial Regex FolderPattern();

        public string ProviderId { get; } = providerId;

        public ParsedAuthor? TryParseFolderName(string folderName)
        {
            var match = FolderPattern().Match(folderName.Trim());
            return match.Success
                ? new ParsedAuthor(new AuthorKey(ProviderId, match.Groups["id"].Value), match.Groups["name"].Value.Trim())
                : null;
        }

        public Task<AuthorInfo?> GetAuthorAsync(AuthorKey key, bool forceRefresh, CancellationToken ct)
            => Task.FromResult<AuthorInfo?>(null);

        public string GetProfileUrl(AuthorKey key) => $"https://{ProviderId}.example/{key.Id}";
    }

    private sealed partial class LocalFolderSource : IAuthorSource
    {
        [GeneratedRegex(@"^(?<name>.*?)\s*\((?<id>local-[A-Za-z0-9_-]{3,32})\)$", RegexOptions.CultureInvariant)]
        private static partial Regex FolderPattern();

        public string ProviderId => "local";

        public ParsedAuthor? TryParseFolderName(string folderName)
        {
            var match = FolderPattern().Match(folderName.Trim());
            return match.Success
                ? new ParsedAuthor(new AuthorKey(ProviderId, match.Groups["id"].Value), match.Groups["name"].Value.Trim())
                : null;
        }

        public Task<AuthorInfo?> GetAuthorAsync(AuthorKey key, bool forceRefresh, CancellationToken ct)
            => Task.FromResult<AuthorInfo?>(null);

        public string GetProfileUrl(AuthorKey key) => "";
    }

    private sealed class SilentLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? path = null) { }
    }
}
