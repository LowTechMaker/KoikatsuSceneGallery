using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed class InstalledModCatalogTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("modcatalog").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string File_(string relative, string content = "x")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static ZipmodManifest Manifest(string guid) => new(guid, null, "1.0", null, []);

    private static ModFileEntry Entry(string path, long length, long ticks, string? guid)
        => new(path, length, ticks, guid is null ? null : Manifest(guid));

    private sealed class Reader(Func<string, string?> guidOf)
    {
        public List<string> Opened { get; } = [];

        public ZipmodManifest? Read(string path)
        {
            lock (Opened) Opened.Add(Path.GetFileName(path));
            return guidOf(path) is { } guid ? Manifest(guid) : null;
        }
    }

    [Fact]
    public void FindsModsBelowTheFolderAndIgnoresOtherFiles()
    {
        File_("a.zipmod"); File_(Path.Combine("sub", "b.ZIP")); File_("notes.txt");
        var reader = new Reader(path => Path.GetFileNameWithoutExtension(path).ToLowerInvariant() + ".guid");

        var files = InstalledModCatalog.Scan(_root, [], reader.Read, CancellationToken.None);

        Assert.Equal(["a.guid", "b.guid"], files.Select(file => file.Guid).Order());
        Assert.Equal(2, files.Count);
    }

    [Fact]
    public void AFileThatIsNotAModIsRememberedSoItIsNotOpenedAgain()
    {
        File_("a.zipmod"); File_("backup.zip");
        var reader = new Reader(path => path.EndsWith("a.zipmod", StringComparison.Ordinal) ? "a.guid" : null);

        var first = InstalledModCatalog.Scan(_root, [], reader.Read, CancellationToken.None);
        Assert.Contains(first, file => file.Guid is null);

        var again = new Reader(_ => "unexpected");
        var second = InstalledModCatalog.Scan(_root, first, again.Read, CancellationToken.None);

        Assert.Empty(again.Opened);
        Assert.Equal(first.Select(f => f.Guid), second.Select(f => f.Guid));
    }

    [Fact]
    public void OnlyChangedFilesAreOpenedAgain()
    {
        var a = File_("a.zipmod", "one"); File_("b.zipmod", "two");
        var first = InstalledModCatalog.Scan(_root, [], new Reader(path => Path.GetFileName(path)).Read, CancellationToken.None);

        File.WriteAllText(a, "a longer content than before");
        File_("c.zipmod");
        var reader = new Reader(path => Path.GetFileName(path));
        var second = InstalledModCatalog.Scan(_root, first, reader.Read, CancellationToken.None);

        Assert.Equal(["a.zipmod", "c.zipmod"], reader.Opened.Order());
        Assert.Equal(3, second.Count);
    }

    [Fact]
    public void AMissingFolderIsAnEmptyIndex()
    {
        Assert.Empty(InstalledModCatalog.Scan(Path.Combine(_root, "nope"), [], new Reader(_ => "x").Read, CancellationToken.None));
    }

    [Fact]
    public void ASnapshotAnswersWithoutCaseAndAnyVersionCounts()
    {
        var snapshot = new InstalledModSnapshot(ModGame.Koikatsu, _root, [
            Entry("1", 1, 1, "Mod.A"), Entry("2", 1, 1, "mod.a"), Entry("3", 1, 1, null)]);

        Assert.True(snapshot.Contains("MOD.a"));
        Assert.False(snapshot.Contains("other"));
        Assert.Equal(1, snapshot.ModCount);
    }

    [Fact]
    public void AModInEitherGamesFolderIsNotMissing()
    {
        var koikatsu = new InstalledModSnapshot(ModGame.Koikatsu, "kk", [Entry("1", 1, 1, "a")]);
        var sunshine = new InstalledModSnapshot(ModGame.KoikatsuSunshine, "kks", [Entry("2", 1, 1, "b")]);

        var result = ModAvailabilityChecker.Check(["A", "b", "c"], [koikatsu, sunshine]);

        Assert.Equal(ModAvailabilityState.Ready, result.State);
        Assert.Equal(["c"], result.Missing);
        Assert.Equal(2, result.Present);
    }

    [Fact]
    public void AnEmptyFolderMakesEverythingMissingOnlyWhenItWasRead()
    {
        var empty = new InstalledModSnapshot(ModGame.Koikatsu, "kk", []);

        Assert.Equal(["a"], ModAvailabilityChecker.Check(["a"], [empty]).Missing);
        Assert.Empty(ModAvailability.Of(ModAvailabilityState.Scanning).Missing);
        Assert.Empty(ModAvailability.Of(ModAvailabilityState.NotConfigured).Missing);
    }

    [Fact]
    public async Task TheSavedIndexComesBackAndAnotherSchemaIsIgnored()
    {
        var path = Path.Combine(_root, "index", AppFiles.InstalledModsIndex);
        var games = new[] { new InstalledModsGame("Koikatsu", "kk", [Entry("p", 5, 7, "g"), Entry("q", 1, 2, null)]) };

        await InstalledModsFile.SaveAsync(path, games, CancellationToken.None);
        var loaded = InstalledModsFile.Load(path);

        Assert.Equal("kk", Assert.Single(loaded).ModsDirectory);
        Assert.Equal(["g", null], loaded[0].Files.Select(file => file.Guid));

        File.WriteAllText(path, "{\"schemaVersion\":99,\"games\":[]}");
        Assert.Empty(InstalledModsFile.Load(path));
        File.WriteAllText(path, "not json");
        Assert.Empty(InstalledModsFile.Load(path));
        Assert.Empty(InstalledModsFile.Load(Path.Combine(_root, "absent.json")));
    }

    private static ZipmodManifest? ParseManifest(string xml)
        => ZipmodManifestReader.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml)));

    [Fact]
    public void TheManifestsMigrationInfoIsRead()
    {
        var manifest = ParseManifest("""
            <manifest schema-ver="1">
              <guid>new.mod</guid>
              <migrationInfo>
                <info MigrationType="MigrateAll" GUIDOld="old.all" GUIDNew="new.mod" />
                <info MigrationType="Migrate" GUIDOld="old.item" GUIDNew="new.mod" IDOld="1" IDNew="2" Category="ao_hair" />
                <info MigrationType="Migrate" GUIDOld="old.item" GUIDNew="NEW.MOD" IDOld="3" IDNew="4" Category="ao_hair" />
                <info MigrationType="StripGUID" GUIDOld="old.stripped" />
                <info MigrationType="Migrate" GUIDOld="no.target" />
                <info MigrationType="MigrateAll" GUIDNew="no.source" />
              </migrationInfo>
            </manifest>
            """);

        Assert.NotNull(manifest);
        Assert.Equal(
            [new ModMigration("old.all", "new.mod"), new ModMigration("old.item", "new.mod"), new ModMigration("old.stripped", null)],
            manifest.Migrations);
    }

    [Fact]
    public void AManifestWithoutMigrationInfoHasNoMigrations()
        => Assert.Null(ParseManifest("<manifest><guid>a</guid></manifest>")!.Migrations);

    [Fact]
    public void AnOldIdCountsAsInstalledOnlyWhenWhatItMigratesToIsThere()
    {
        var migrating = new ZipmodManifest("new.mod", null, "2.0", null, [],
            [new ModMigration("old.mod", "new.mod"), new ModMigration("elsewhere.old", "absent.mod"), new ModMigration("stripped.mod", null)]);
        var snapshot = new InstalledModSnapshot(ModGame.Koikatsu, "kk", [new ModFileEntry("m", 1, 1, migrating)]);

        Assert.True(snapshot.Contains("OLD.MOD"));
        Assert.True(snapshot.Contains("stripped.mod"));
        Assert.False(snapshot.Contains("elsewhere.old"));
        Assert.Equal(["elsewhere.old"], ModAvailabilityChecker.Check(["old.mod", "elsewhere.old", "new.mod"], [snapshot]).Missing);
    }

    [Fact]
    public void TheSnapshotBecomesAnInstallIndexOfItsModsOnly()
    {
        var snapshot = new InstalledModSnapshot(ModGame.Koikatsu, "kk",
            [Entry("a1", 1, 1, "a"), Entry("a2", 1, 1, "A"), Entry("b", 1, 1, "b"), Entry("cards.zip", 1, 1, null)]);

        var index = snapshot.ToIndex();

        Assert.Equal(3, index.Count);
        Assert.Equal(["a1", "a2"], index.Find("a").Select(mod => mod.Path).Order());
        Assert.Empty(index.Find("cards.zip"));
    }

    [Fact]
    public async Task TheSavedIndexKeepsTheWholeManifestAndDropsTheFirstSchema()
    {
        var path = Path.Combine(_root, "index", AppFiles.InstalledModsIndex);
        var manifest = new ZipmodManifest("g", "Name", "1.2", "Author", ["Koikatsu", "KoikatsuSunshine"], [new ModMigration("old", "g"), new ModMigration("gone", null)]);
        await InstalledModsFile.SaveAsync(path, [new InstalledModsGame("Koikatsu", "kk", [new ModFileEntry("p", 5, 7, manifest)])], CancellationToken.None);

        var loaded = Assert.Single(Assert.Single(InstalledModsFile.Load(path)).Files).Manifest;

        Assert.NotNull(loaded);
        Assert.Equal(("g", "Name", "1.2", "Author"), (loaded.Guid, loaded.Name, loaded.Version, loaded.Author));
        Assert.Equal(["Koikatsu", "KoikatsuSunshine"], loaded.Games);
        Assert.Equal(manifest.Migrations, loaded.Migrations);

        // An index saved by the first version only had GUIDs: read the archives again instead.
        File.WriteAllText(path, "{\"schemaVersion\":1,\"games\":[{\"game\":\"Koikatsu\",\"modsDirectory\":\"kk\",\"files\":[{\"path\":\"p\",\"length\":5,\"writeUtcTicks\":7,\"guid\":\"g\"}]}]}");
        Assert.Empty(InstalledModsFile.Load(path));
    }

    [Fact]
    public void TryReadWithSlotsParsesCharacustomAndStudioCsvsAndIgnoresCategoryGroup()
    {
        var zipPath = Path.Combine(_root, "items.zipmod");
        using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "manifest.xml", "<manifest><guid>csv.mod</guid><version>1.0</version></manifest>");
            WriteZipEntry(archive, "abdata/list/characustom/00/co_top_00.csv",
                "10\n0\n0\nID,Name\n10,ShirtA\n20,ShirtB\n");
            WriteZipEntry(archive, "abdata/studio/info/00/itemlist_00.csv",
                "ID,Name\n30,PropA\n10,PropB\n");
            WriteZipEntry(archive, "abdata/studio/info/00/itemcategory_00.csv", "999,Cat\n");
            WriteZipEntry(archive, "abdata/studio/info/00/ItemGroup_00.csv", "888,Group\n");
        }

        var (manifest, slots) = ZipmodManifestReader.TryReadWithSlots(zipPath);

        Assert.NotNull(manifest);
        Assert.Equal("csv.mod", manifest.Guid);
        Assert.Equal([10, 20, 30], slots);
    }

    [Fact]
    public void TryReadWithSlotsReturnsNullSlotsWhenNoCsvOrNoSlotsPresent()
    {
        var zipPath = Path.Combine(_root, "nocsv.zipmod");
        using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "manifest.xml", "<manifest><guid>nocsv.mod</guid></manifest>");
        }

        var (manifest, slots) = ZipmodManifestReader.TryReadWithSlots(zipPath);

        Assert.NotNull(manifest);
        Assert.Null(slots);
    }

    [Fact]
    public void ModAvailabilityCheckerDetectsMissingAndOutdatedModsWithoutFalsePositives()
    {
        var migrating = new ZipmodManifest("new.mod", null, "2.0", null, [], [new ModMigration("old.mod", "new.mod")]);
        var snapshot1 = new InstalledModSnapshot(ModGame.Koikatsu, "kk", [
            new ModFileEntry("m1", 1, 1, new ZipmodManifest("outdated.mod", null, "1.0", null, []), [1]),
            new ModFileEntry("m2", 1, 1, new ZipmodManifest("ok.mod", null, "2.0", null, []), [1, 2, 3]),
            new ModFileEntry("m3", 1, 1, new ZipmodManifest("nocsv.mod", null, "1.0", null, []), null),
            new ModFileEntry("m4", 1, 1, migrating, [1]),
        ]);
        var snapshot2 = new InstalledModSnapshot(ModGame.KoikatsuSunshine, "kks", [
            new ModFileEntry("m5", 1, 1, new ZipmodManifest("outdated.mod", null, "1.5", null, []), [2]),
        ]);

        var result = ModAvailabilityChecker.Check([
            new CardModRequirement("missing.mod", [1]),
            new CardModRequirement("ok.mod", [1, 3]),
            new CardModRequirement("outdated.mod", [1, 2, 3]),
            new CardModRequirement("nocsv.mod", [99]),
            new CardModRequirement("ok.mod", []),
            new CardModRequirement("old.mod", [99]),
        ], [snapshot1, snapshot2]);

        Assert.Equal(["missing.mod"], result.Missing);
        Assert.Equal(5, result.Present);
        var outdated = Assert.Single(result.Outdated);
        Assert.Equal("outdated.mod", outdated.Guid);
        Assert.Equal("1.5", outdated.InstalledVersion);
        Assert.Equal([3], outdated.MissingSlots);
    }

    [Fact]
    public async Task SchemaVersion3PersistsSlotsAndDropsSchemaVersion2()
    {
        var path = Path.Combine(_root, "index3", AppFiles.InstalledModsIndex);
        var manifest = new ZipmodManifest("g", "Name", "1.2", "Author", [], null);
        await InstalledModsFile.SaveAsync(path, [new InstalledModsGame("Koikatsu", "kk", [new ModFileEntry("p", 5, 7, manifest, [1, 5])])], CancellationToken.None);

        var loadedEntry = Assert.Single(Assert.Single(InstalledModsFile.Load(path)).Files);
        Assert.Equal([1, 5], loadedEntry.Slots);

        File.WriteAllText(path, "{\"schemaVersion\":2,\"games\":[{\"game\":\"Koikatsu\",\"modsDirectory\":\"kk\",\"files\":[{\"path\":\"p\",\"length\":5,\"writeUtcTicks\":7,\"manifest\":{\"guid\":\"g\"}}]}]}");
        Assert.Empty(InstalledModsFile.Load(path));
    }

    private static void WriteZipEntry(System.IO.Compression.ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
}
