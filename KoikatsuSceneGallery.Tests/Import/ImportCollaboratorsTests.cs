using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Text;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Tests.Import;

public sealed class ImportCollaboratorsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ksg-import-collab-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task InspectionClassifiesCardsExtractsIdsRespectsLocalAssignmentAndScansAuthors()
    {
        Directory.CreateDirectory(_root);
        var staging = Path.Combine(_root, "staging");
        var scenesRoot = Path.Combine(_root, "scenes");
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(Path.Combine(scenesRoot, "Koikatsu", "R-18", "[pixiv] Alice (123)"));
        Directory.CreateDirectory(Path.Combine(scenesRoot, "KoikatsuSunshine", "G", "[pixiv] Bob (456)"));

        var scenePath = WriteSceneCard(Path.Combine(staging, "98765432_p0.png"), sunshine: false);
        var charaPath = WriteCharacterCard(Path.Combine(staging, "char.png"), sunshine: true);
        var junkPath = Path.Combine(staging, "readme.txt");
        await File.WriteAllTextAsync(junkPath, "not a card");

        var handoff = new FeedHandoffManifest();
        var provider = new StubArtworkSource("pixiv");
        var authorProvider = new StubAuthorSource("pixiv");
        var config = CreateRoutingConfig(scenesRoot: scenesRoot);
        var logger = new SilentLogger();
        var resolver = new ImportDestinationResolver(
            [provider],
            [authorProvider],
            () => Task.FromResult(config),
            new ImportLibraryIndexer(new LibraryFileCache(), logger.LogError),
            logger);
        var inspection = new ImportInspectionService(
            [provider],
            [authorProvider],
            resolver,
            () => Task.FromResult(config),
            logger,
            computeFingerprint: (path, _) => Task.FromResult<(ulong, float[])?>((
                path == scenePath ? 111UL : 222UL,
                [1f, 0f])),
            feedHandoff: handoff);

        var (valid, rejected) = await inspection.ClassifyBatchAsync(
            [scenePath, charaPath, junkPath],
            new ImportAnalysisOptions(),
            CancellationToken.None);

        Assert.Equal(1, rejected);
        Assert.Equal(2, valid.Count);

        var scene = Assert.Single(valid, i => i.CardType == CardType.Scene);
        Assert.Equal("pixiv", scene.ArtworkId?.ProviderId);
        Assert.Equal("98765432", scene.ArtworkId?.Id);

        var chara = Assert.Single(valid, i => i.CardType == CardType.Character);
        Assert.Equal(GameVersion.KoikatsuSunshine, chara.GameVersion);
        Assert.Null(chara.ArtworkId);

        // Local source assignment suppresses filename-based remote IDs.
        var (localValid, _) = await inspection.ClassifyBatchAsync(
            [scenePath],
            new ImportAnalysisOptions(new LocalSourceAssignment("local-1", "Local Author")),
            CancellationToken.None);
        var localItem = Assert.Single(localValid);
        Assert.Null(localItem.ArtworkId);
        Assert.Equal("local-1", localItem.AuthorId);

        // Fingerprinting delegates to the injected computer cleanly.
        await inspection.ComputeFingerprintsAsync([scene], CancellationToken.None);
        Assert.Equal(111UL, scene.PHash);
        Assert.NotNull(scene.ColorHistogram);

        // Known author scan aggregates both rating & game-version subtrees.
        var authors = await inspection.GetKnownAuthorsAsync(CancellationToken.None);
        Assert.Equal(["123", "456"], authors.Select(a => a.Id).OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public async Task DestinationResolverComputesHierarchicalPathsAndDetectsAlreadyInLibrary()
    {
        var scenesRoot = Path.Combine(_root, "scenes");
        var charactersRoot = Path.Combine(_root, "characters");
        var coordinatesRoot = Path.Combine(_root, "coordinates");
        var staging = Path.Combine(_root, "staging");
        Directory.CreateDirectory(scenesRoot);
        Directory.CreateDirectory(charactersRoot);
        Directory.CreateDirectory(coordinatesRoot);
        Directory.CreateDirectory(staging);

        var sceneSource = WriteSceneCard(Path.Combine(staging, "999_p0.png"), sunshine: true);
        var sceneSource2 = WriteSceneCard(Path.Combine(staging, "999_p1.png"), sunshine: true);
        var charaSource = WriteCharacterCard(Path.Combine(staging, "chara.png"), sunshine: false);

        var config = CreateRoutingConfig(
            scenesRoot: scenesRoot,
            charactersRoot: charactersRoot,
            coordinatesRoot: coordinatesRoot,
            artworkSubfolderThreshold: 1);

        var provider = new StubArtworkSource("pixiv");
        var authorProvider = new StubAuthorSource("pixiv");
        var logger = new SilentLogger();
        var fileCache = new LibraryFileCache();
        var resolver = new ImportDestinationResolver(
            [provider],
            [authorProvider],
            () => Task.FromResult(config),
            new ImportLibraryIndexer(fileCache, logger.LogError),
            logger);

        var scene = new ImportItem
        {
            SourceFilePath = sceneSource,
            CardType = CardType.Scene,
            GameVersion = GameVersion.KoikatsuSunshine,
            ArtworkId = new ArtworkId("pixiv", "999"),
            AuthorId = "42",
            AuthorName = "Alice",
            AuthorProviderId = "pixiv",
            Title = "Sunset",
            Rating = ContentRating.R18,
            Status = ImportItemStatus.ReadyToImport,
        };
        var scene2 = new ImportItem
        {
            SourceFilePath = sceneSource2,
            CardType = CardType.Scene,
            GameVersion = GameVersion.KoikatsuSunshine,
            ArtworkId = new ArtworkId("pixiv", "999"),
            AuthorId = "42",
            AuthorName = "Alice",
            AuthorProviderId = "pixiv",
            Title = "Sunset",
            Rating = ContentRating.R18,
            Status = ImportItemStatus.ReadyToImport,
        };
        var character = new ImportItem
        {
            SourceFilePath = charaSource,
            CardType = CardType.Character,
            GameVersion = GameVersion.Koikatsu,
            AuthorId = "42",
            AuthorName = "Alice",
            AuthorProviderId = "pixiv",
            Rating = ContentRating.AllAges,
            Status = ImportItemStatus.ReadyToImport,
        };

        var items = new ObservableCollection<ImportItem> { scene, scene2, character };
        await resolver.ReResolveWithDetailedDiagnosticsAsync(
            items,
            action =>
            {
                action();
                return true;
            },
            CancellationToken.None);

        var expectedScene = Path.Combine(
            scenesRoot,
            "pixiv",
            "Alice (42)",
            "Sunset (999)",
            "999_p0.png");
        Assert.Equal(expectedScene, scene.DestinationPath);
        Assert.Equal(
            Path.Combine(scenesRoot, "pixiv", "Alice (42)", "Sunset (999)", "999_p1.png"),
            scene2.DestinationPath);
        Assert.Equal(ImportItemStatus.ReadyToImport, scene.Status);

        var expectedChara = Path.Combine(
            charactersRoot,
            "pixiv",
            "Alice (42)",
            "!unrecognized",
            "chara.png");
        Assert.Equal(expectedChara, character.DestinationPath);
        Assert.Equal(ImportItemStatus.ReadyToImport, character.Status);

        // Copying the exact card bytes into the library marks the incoming item as AlreadyInLibrary.
        Directory.CreateDirectory(Path.GetDirectoryName(expectedChara)!);
        File.Copy(charaSource, expectedChara);
        fileCache.Invalidate();

        await resolver.ReResolveWithDetailedDiagnosticsAsync(
            items,
            action =>
            {
                action();
                return true;
            },
            CancellationToken.None);

        Assert.Equal(ImportItemStatus.AlreadyInLibrary, character.Status);
        Assert.Equal(expectedChara, character.ExistingLibraryPath);
    }

    [Fact]
    public async Task RemoteLookupEnrichesArtworkGroupsAndLogsProviderErrors()
    {
        var staging = Path.Combine(_root, "remote");
        Directory.CreateDirectory(staging);
        var scenePath = WriteSceneCard(Path.Combine(staging, "555_p0.png"), sunshine: false);
        var failingPath = WriteSceneCard(Path.Combine(staging, "777_p0.png"), sunshine: false);

        var provider = new StubArtworkSource("pixiv")
        {
            FetchHandler = (id, _, _) =>
            {
                if (id.Id == "777")
                    throw new InvalidOperationException("network down");

                return Task.FromResult(ArtworkFetchResult.Found(new ArtworkInfo(
                    id,
                    "Alice",
                    "42",
                    "Title 555",
                    "desc",
                    ContentRating.R18,
                    [new ArtworkTag("tagA", null), new ArtworkTag("tagB", "標籤B")],
                    DateTimeOffset.UtcNow,
                    IsSavedLocally: false)));
            },
        };
        var logger = new SilentLogger();
        var lookup = new ImportRemoteLookupService([provider], [], null, logger);

        var artworkItem = new ImportItem
        {
            SourceFilePath = scenePath,
            CardType = CardType.Scene,
            ArtworkId = new ArtworkId("pixiv", "555"),
            Status = ImportItemStatus.Analyzing,
        };
        var failingItem = new ImportItem
        {
            SourceFilePath = failingPath,
            CardType = CardType.Scene,
            ArtworkId = new ArtworkId("pixiv", "777"),
            Status = ImportItemStatus.Analyzing,
        };
        var localItem = new ImportItem
        {
            SourceFilePath = Path.Combine(staging, "local.png"),
            CardType = CardType.Character,
            Status = ImportItemStatus.Analyzing,
        };
        var items = new ObservableCollection<ImportItem> { artworkItem, failingItem, localItem };

        await lookup.EnrichAnalyzedItemsAsync(
            [artworkItem, failingItem, localItem],
            items,
            action =>
            {
                action();
                return true;
            },
            CancellationToken.None);

        Assert.Equal(ImportItemStatus.ReadyToImport, artworkItem.Status);
        Assert.Equal("Alice", artworkItem.AuthorName);
        Assert.Equal("42", artworkItem.AuthorId);
        Assert.Equal("pixiv", artworkItem.AuthorProviderId);
        Assert.Equal("Title 555", artworkItem.Title);
        Assert.Equal(ContentRating.R18, artworkItem.Rating);
        Assert.NotNull(artworkItem.FetchedArtworkInfo);

        Assert.Equal(ImportItemStatus.ReadyToImport, failingItem.Status);
        Assert.Null(failingItem.FetchedArtworkInfo);
        Assert.Equal(ImportItemStatus.ReadyToImport, localItem.Status);
        Assert.Contains(logger.Errors, e => e.Operation == "Import.FetchArtworkMetadata");
    }

    [Fact]
    public async Task CommitServiceWritesAtomicallyHandlesCollisionsAndWritesSidecar()
    {
        var sourceDir = Path.Combine(_root, "incoming");
        var destDir = Path.Combine(_root, "library");
        var authorDir = Path.Combine(destDir, "G", "Koikatsu", "[pixiv] Alice (42)");
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(authorDir);

        var source1 = WriteSceneCard(Path.Combine(sourceDir, "101_p0.png"), sunshine: false);
        var source2 = WriteSceneCard(Path.Combine(sourceDir, "102_p0.png"), sunshine: false);
        var dest1 = Path.Combine(authorDir, "101_p0.png");
        var dest2 = Path.Combine(authorDir, "102_p0.png");
        await File.WriteAllTextAsync(dest2, "pre-existing");

        var config = CreateRoutingConfig(scenesRoot: destDir);
        var metadataStore = new PostMetadataStore();
        var fileCache = new LibraryFileCache();
        var logger = new SilentLogger();
        var resolver = new ImportDestinationResolver(
            [],
            [],
            () => Task.FromResult(config),
            new ImportLibraryIndexer(fileCache, logger.LogError),
            logger);
        var commit = new ImportCommitService(
            resolver,
            () => Task.FromResult(config),
            metadataStore,
            fileCache,
            logger,
            formatArtworkConflictError: name => $"Conflict: {name}",
            getFileExistsError: () => "Already exists");

        var artworkId = new ArtworkId("pixiv", "101");
        var okItem = new ImportItem
        {
            SourceFilePath = source1,
            CardType = CardType.Scene,
            ArtworkId = artworkId,
            AuthorDirectoryPath = authorDir,
            DestinationPath = dest1,
            Status = ImportItemStatus.ReadyToImport,
            FetchedArtworkInfo = new ArtworkInfo(
                artworkId,
                "Alice",
                "42",
                "Post 101",
                "desc",
                ContentRating.AllAges,
                [new ArtworkTag("tag1", null)],
                DateTimeOffset.UtcNow,
                IsSavedLocally: false),
        };
        var collisionItem = new ImportItem
        {
            SourceFilePath = source2,
            CardType = CardType.Scene,
            AuthorDirectoryPath = authorDir,
            DestinationPath = dest2,
            Status = ImportItemStatus.ReadyToImport,
        };

        var items = new ObservableCollection<ImportItem> { okItem, collisionItem };
        await commit.ImportAsync(
            items,
            action =>
            {
                action();
                return true;
            },
            CancellationToken.None);

        Assert.Equal(ImportItemStatus.Completed, okItem.Status);
        Assert.True(File.Exists(dest1));
        Assert.False(File.Exists(source1));
        Assert.True(File.Exists(metadataStore.GetSidecarPath(authorDir, "pixiv", "101")));

        Assert.Equal(ImportItemStatus.Skipped, collisionItem.Status);
        Assert.Equal("Already exists", collisionItem.ErrorMessage);
        Assert.Equal("pre-existing", await File.ReadAllTextAsync(dest2));
    }

    private static ImportRoutingConfig CreateRoutingConfig(
        string scenesRoot = "",
        string charactersRoot = "",
        string coordinatesRoot = "",
        string importSubfolder = "",
        int artworkSubfolderThreshold = 1)
        => new(
            FolderPaths: string.IsNullOrEmpty(scenesRoot) ? [] : [scenesRoot],
            CharacterFolderPaths: string.IsNullOrEmpty(charactersRoot) ? [] : [charactersRoot],
            CoordinateFolderPaths: string.IsNullOrEmpty(coordinatesRoot) ? [] : [coordinatesRoot],
            ImportSubfolder: importSubfolder,
            AuthorFolderFormat: "{name} ({id})",
            ArtworkFolderFormat: "{title} ({id})",
            UnknownFolderName: "Unknown",
            KoikatsuFolderName: "Koikatsu",
            KoikatsuSunshineFolderName: "KoikatsuSunshine",
            GFolderName: "G",
            R18FolderName: "R-18",
            R18GFolderName: "R-18G",
            ArtworkSubfolderThreshold: artworkSubfolderThreshold,
            UseVisualSimilarity: false);

    private static string WriteSceneCard(string path, bool sunshine)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        WriteMinimalPng(fs);
        fs.Write(Encoding.UTF8.GetBytes("【KStudio】"));
        if (sunshine)
            fs.Write(Encoding.UTF8.GetBytes("KoiKatuCharaSun"));
        return path;
    }

    private static string WriteCharacterCard(string path, bool sunshine)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        WriteMinimalPng(fs);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);
        bw.Write(100);
        bw.Write(sunshine ? "【KoiKatuCharaSun】" : "【KoiKatuChara】");
        return path;
    }

    private static void WriteMinimalPng(Stream stream)
    {
        // Minimal valid 1x1 PNG (Signature + IHDR + IEND) sufficient for PngEmbeddedData.GetPngSize.
        stream.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(stream, "IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0]);
        WriteChunk(stream, "IEND", []);
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        stream.Write(len);
        stream.Write(Encoding.ASCII.GetBytes(type));
        stream.Write(data);
        stream.Write([0, 0, 0, 0]); // CRC placeholder (GetPngSize checks chunk lengths/types only)
    }

    private sealed class SilentLogger : IAppLogger
    {
        public List<(string Operation, Exception Exception)> Errors { get; } = [];

        public void LogError(string operation, Exception exception, string? path = null)
            => Errors.Add((operation, exception));
    }

    private sealed class StubArtworkSource(string providerId) : IArtworkSource
    {
        public string ProviderId => providerId;
        public ImportDestination Destination { get; set; } = new(providerId, UsesRatingFolders: true);
        public bool CanRefresh => true;
        public Func<ArtworkId, ArtworkFetchOptions, CancellationToken, Task<ArtworkFetchResult>>? FetchHandler { get; set; }

        public ArtworkId? TryParseFilename(string fileName)
        {
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var idx = stem.IndexOf('_');
            var raw = idx > 0 ? stem[..idx] : stem;
            return long.TryParse(raw, out _) ? new ArtworkId(providerId, raw) : null;
        }

        public ArtworkId? TryParseFolderName(string folderName) => null;
        public ArtworkId? TryParseUrl(string url) => null;
        public string GetArtworkUrl(ArtworkId id) => $"https://example.invalid/{providerId}/{id.Id}";

        public Task<ArtworkFetchResult> FetchAsync(ArtworkId id, ArtworkFetchOptions options, CancellationToken ct)
            => FetchHandler is not null
                ? FetchHandler(id, options, ct)
                : Task.FromResult(ArtworkFetchResult.Failed);
    }

    private sealed class StubAuthorSource(string providerId) : IAuthorSource
    {
        public string ProviderId => providerId;

        public ParsedAuthor? TryParseFolderName(string folderName)
        {
            var prefix = $"[{providerId}] ";
            if (!folderName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return null;

            var open = folderName.LastIndexOf('(');
            var close = folderName.LastIndexOf(')');
            if (open <= prefix.Length || close != folderName.Length - 1)
                return null;

            var id = folderName[(open + 1)..close].Trim();
            return id.Length > 0 ? new ParsedAuthor(new AuthorKey(providerId, id), folderName) : null;
        }

        public Task<AuthorInfo?> GetAuthorAsync(AuthorKey key, bool forceRefresh, CancellationToken ct)
            => Task.FromResult<AuthorInfo?>(null);

        public string GetProfileUrl(AuthorKey key) => $"https://example.invalid/{key.ProviderId}/users/{key.Id}";
    }
}
