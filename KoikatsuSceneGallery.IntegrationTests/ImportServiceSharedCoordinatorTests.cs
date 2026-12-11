using System.Collections.ObjectModel;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.IntegrationTests;

public sealed class ImportServiceSharedCoordinatorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ksg-shared-import").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task SharedImportService_IsolatesResolutionCoordinatorsBetweenCallers()
    {
        var libraryA = Path.Combine(_root, "libA");
        var libraryB = Path.Combine(_root, "libB");
        Directory.CreateDirectory(libraryA);
        Directory.CreateDirectory(libraryB);

        var config = new SettingsService.ConfigData
        {
            CharacterFolderPaths = [libraryB],
            ArtworkSubfolderThreshold = 99,
        };

        var callerAEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callerAGate = new TaskCompletionSource<SettingsService.ConfigData>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loadCallCount = 0;

        var service = new ImportService(
            [],
            [],
            async () =>
            {
                if (Interlocked.Increment(ref loadCallCount) == 1)
                {
                    callerAEntered.TrySetResult();
                    return await callerAGate.Task.ConfigureAwait(false);
                }
                return config;
            },
            new SilentLogger(),
            new PostMetadataStore(),
            new LibraryFileCache());

        static bool ImmediateEnqueue(Action action)
        {
            action();
            return true;
        }

        var coordinatorA = new ImportResolutionCoordinator<ResolveDiagnosticResult>();
        var coordinatorB = new ImportResolutionCoordinator<ResolveDiagnosticResult>();

        var cardA = Path.Combine(_root, "cardA.png");
        var cardB = Path.Combine(_root, "cardB.png");
        await File.WriteAllBytesAsync(cardA, [1, 2, 3]);
        await File.WriteAllBytesAsync(cardB, [4, 5, 6]);

        var itemsA = new ObservableCollection<ImportItem>
        {
            new()
            {
                SourceFilePath = cardA,
                CardType = CardType.Character,
                GameVersion = GameVersion.Koikatsu,
                Rating = ContentRating.AllAges,
                Status = ImportItemStatus.ReadyToImport,
            },
        };
        var itemsB = new ObservableCollection<ImportItem>
        {
            new()
            {
                SourceFilePath = cardB,
                CardType = CardType.Character,
                GameVersion = GameVersion.Koikatsu,
                Rating = ContentRating.AllAges,
                Status = ImportItemStatus.ReadyToImport,
            },
        };

        var taskA = service.ReResolveWithDetailedDiagnosticsAsync(
            itemsA, ImmediateEnqueue, CancellationToken.None, coordinator: coordinatorA);
        await callerAEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Cancelling caller A's coordinator must not cancel caller B's resolution on the same ImportService.
        coordinatorA.CancelAll();
        callerAGate.TrySetResult(config);

        var taskB = service.ReResolveWithDetailedDiagnosticsAsync(
            itemsB, ImmediateEnqueue, CancellationToken.None, coordinator: coordinatorB);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => taskA);
        var resultB = await taskB.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(resultB);
        Assert.NotNull(itemsB[0].DestinationPath);
        Assert.StartsWith(libraryB, itemsB[0].DestinationPath!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SharedImportService_SeesReverseImageSearchRegisteredAfterConstruction()
    {
        var registry = new CapabilityRegistry();
        var reverseSearch = new LiveCapabilityList<IReverseImageSearch>(registry);
        var service = new ImportService(
            new LiveCapabilityList<IArtworkSource>(registry),
            new LiveCapabilityList<IAuthorSource>(registry),
            () => Task.FromResult(new SettingsService.ConfigData()),
            new SilentLogger(),
            new PostMetadataStore(),
            new LibraryFileCache(),
            () => reverseSearch.FirstOrDefault());

        Assert.Null(service.ReverseImageSearch);
        Assert.Null(await service.SearchReverseImageAsync("card.png", CancellationToken.None));

        var stub = new StubReverseImageSearch(new ReverseImageSearchResult(
            "SauceNAO",
            new ArtworkId("pixiv", "123456"),
            "Title",
            "Author",
            "42",
            98.0,
            null,
            "https://example.test/art/123456"));
        var problems = registry.Commit("saucenao", builtIn: false,
            [new CapabilityRegistration(typeof(IReverseImageSearch), stub)]);
        Assert.Empty(problems);

        Assert.Same(stub, service.ReverseImageSearch);
        var found = await service.SearchReverseImageAsync("card.png", CancellationToken.None);
        Assert.NotNull(found);
        Assert.Equal("123456", found!.ArtworkId!.Id);
        Assert.Equal(1, stub.CallCount);
    }

    private sealed class StubReverseImageSearch(ReverseImageSearchResult result) : IReverseImageSearch
    {
        public string ServiceName => "SauceNAO";
        public bool IsConfigured => true;
        public int CallCount { get; private set; }

        public Task<ReverseImageSearchResult?> SearchAsync(string imagePath, CancellationToken ct)
        {
            CallCount++;
            return Task.FromResult<ReverseImageSearchResult?>(result);
        }
    }

    private sealed class SilentLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? filePath = null) { }
    }
}
