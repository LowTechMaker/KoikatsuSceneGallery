using System.IO.Compression;
using System.Net;
using System.Text;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery.IntegrationTests;

public sealed class ModUpdateIgnoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ksg-mod-ignore").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string ConfigPath => Path.Combine(_root, "config.json");

    [Fact]
    public async Task SettingsViewModelIgnoresDeduplicatesAndPersistsAcrossReload()
    {
        var settingsService = new SettingsService(ConfigPath);
        var logger = new SilentLogger();
        using var vm = CreateSettingsViewModel(settingsService, logger);
        vm.Load(new SettingsService.ConfigData());

        var changedCount = 0;
        vm.ModUpdateSettingsChanged += () => changedCount++;

        var entry = new ModUpdateIgnoreEntry("zipmod:Koikatsu:com.example.mod", "Example Mod", "Zipmod", "example.zipmod");
        Assert.True(vm.IgnoreModUpdate(entry));
        Assert.False(vm.IgnoreModUpdate(new ModUpdateIgnoreEntry("ZIPMOD:Koikatsu:COM.EXAMPLE.MOD", entry.DisplayName, entry.KindLabel, entry.Detail)));
        Assert.True(vm.IsModUpdateIgnored("zipmod:Koikatsu:com.example.mod"));
        Assert.Equal(1, changedCount);
        Assert.Single(vm.GetIgnoredModUpdates());

        await vm.FlushAsync();

        var reloaded = await settingsService.LoadConfigAsync();
        var saved = Assert.Single(reloaded.ModUpdateIgnoredItems);
        Assert.Equal(entry.Key, saved.Key);

        using var vm2 = CreateSettingsViewModel(settingsService, logger);
        vm2.Load(reloaded);
        Assert.True(vm2.IsModUpdateIgnored(entry.Key));
        Assert.True(vm2.UnignoreModUpdate("ZIPMOD:Koikatsu:COM.EXAMPLE.MOD"));
        Assert.False(vm2.UnignoreModUpdate(entry.Key));
        Assert.False(vm2.IsModUpdateIgnored(entry.Key));
        Assert.Empty(vm2.GetIgnoredModUpdates());
    }

    [Fact]
    public async Task ModUpdateServiceFiltersIgnoredUpdatesWithoutDeletingRawResultAndBlocksInstall()
    {
        var kkDir = Path.Combine(_root, "KK");
        var modPath = Path.Combine(kkDir, "mods", "Nami v1.0.zipmod");
        Directory.CreateDirectory(Path.GetDirectoryName(modPath)!);
        await File.WriteAllBytesAsync(modPath, CreateZipmod("com.example.nami", "1.0", "Nami"));

        var remoteUrl = "https://updates.example.test/mods/Nami%20v1.2.zipmod";
        var listingHtml = "<html><body><a href=\"Nami%20v1.2.zipmod\">Nami v1.2.zipmod</a></body></html>";
        var remoteBytes = CreateZipmod("com.example.nami", "1.2", "Nami");
        var downloadCalls = 0;

        using var handler = new StubHttpHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == "https://updates.example.test/mods/")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(listingHtml, Encoding.UTF8, "text/html") };
            if (url == remoteUrl)
            {
                if (request.Method == HttpMethod.Get && request.Headers.Range is null) downloadCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(remoteBytes) };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var settingsService = new SettingsService(ConfigPath);
        var logger = new SilentLogger();
        using var settings = CreateSettingsViewModel(settingsService, logger);
        settings.Load(new SettingsService.ConfigData
        {
            KoikatsuGameFolder = kkDir,
            ModUpdateBuiltInEnabled = false,
            ModUpdateSources = [new ModUpdateSource("src-1", ModUpdateSourceKind.HttpDirectory, "https://updates.example.test/mods/")],
            ModUpdateIgnoredItems = [new ModUpdateIgnoreEntry(ModUpdateIgnoreKey.OfAppPlugin("ignored-app"), "Ignored App Plugin", "App plugin")],
        });

        var installedMods = new InstalledModService(() => Task.FromResult(new SettingsService.ConfigData { KoikatsuGameFolder = kkDir }), logger, indexPath: Path.Combine(_root, "mods-index.json"));
        var engine = new ModUpdateEngine(new ModUpdateEngineOptions(Path.Combine(_root, "state.json"), () => null, "Test/1.0", TimeSpan.FromSeconds(10)), handler);
        using var service = new ModUpdateService(settings, installedMods, NullBackgroundActivityCenter.Instance, logger, engine, _ => false);

        var updatesFoundCounts = new List<int>();
        service.UpdatesFound += count => updatesFoundCounts.Add(count);
        var changedCount = 0;
        service.Changed += () => changedCount++;

        service.AttachAppPluginCheck(_ => Task.FromResult<IReadOnlyList<AppPluginUpdate>>([
            new AppPluginUpdate("ignored-app", "Ignored App Plugin", "1.0", "2.0", "https://example.test/1", null),
            new AppPluginUpdate("visible-app", "Visible App Plugin", "1.0", "2.0", "https://example.test/2", null),
        ]));
        await WaitUntilAsync(() => service.AppPluginUpdates.Count == 2);

        // Only the non-ignored app plugin triggers UpdatesFound.
        Assert.Equal([1], updatesFoundCounts);
        Assert.Single(service.GetVisibleAppPluginUpdates());

        var result = await service.CheckNowAsync();
        Assert.NotNull(result);
        var candidate = Assert.Single(result.Updates);
        Assert.Equal(2, service.UpdateCount);

        // Ignoring the zipmod candidate hides it immediately without deleting LastResult.
        var ignoreKey = ModUpdateIgnoreKey.Of(candidate);
        var changedBefore = changedCount;
        Assert.True(settings.IgnoreModUpdate(new ModUpdateIgnoreEntry(ignoreKey, "Nami", "Zipmod")));
        Assert.True(changedCount > changedBefore);
        Assert.Empty(service.GetVisibleCandidates());
        Assert.Single(service.LastResult!.Updates);
        Assert.Equal(1, service.UpdateCount);

        // InstallAsync refuses to install ignored candidates and performs no download.
        downloadCalls = 0;
        var installResult = await service.InstallAsync([candidate]);
        Assert.Empty(installResult.Outcomes);
        Assert.Null(installResult.Refusal);
        Assert.Equal(0, downloadCalls);

        // Unignoring restores visibility immediately without another network check.
        Assert.True(settings.UnignoreModUpdate(ignoreKey));
        Assert.Single(service.GetVisibleCandidates());
        Assert.Equal(2, service.UpdateCount);
    }

    [Fact]
    public async Task SettingsViewModelMovesReordersAndPersistsModUpdateSourcesAboveBuiltIn()
    {
        var settingsService = new SettingsService(ConfigPath);
        var logger = new SilentLogger();
        using var vm = CreateSettingsViewModel(settingsService, logger);
        vm.Load(new SettingsService.ConfigData());

        Assert.True(vm.AddModUpdateSource(ModUpdateSourceKind.GitHubOwner, "CustomOwner"));
        Assert.True(vm.AddModUpdateSource(ModUpdateSourceKind.GitHubRepo, "Other/Repo"));
        var initial = vm.GetModUpdateSources();
        Assert.Equal([ModUpdateSource.BuiltInId, initial[1].Id, initial[2].Id], initial.Select(s => s.Id));

        // Move the first custom source above BuiltIn.
        var customId = initial[1].Id;
        var otherId = initial[2].Id;
        Assert.True(vm.MoveModUpdateSource(customId, -1));
        Assert.False(vm.MoveModUpdateSource(customId, -1)); // already at top
        Assert.Equal([customId, ModUpdateSource.BuiltInId, otherId], vm.GetModUpdateSources().Select(s => s.Id));

        // Reorder via drag-drop list: otherId -> BuiltIn -> customId.
        Assert.True(vm.ReorderModUpdateSources([otherId, ModUpdateSource.BuiltInId, customId]));
        Assert.Equal([otherId, ModUpdateSource.BuiltInId, customId], vm.GetModUpdateSources().Select(s => s.Id));

        await vm.FlushAsync();

        var reloadedConfig = await settingsService.LoadConfigAsync();
        using var vm2 = CreateSettingsViewModel(settingsService, logger);
        vm2.Load(reloadedConfig);
        Assert.Equal([otherId, ModUpdateSource.BuiltInId, customId], vm2.GetModUpdateSources().Select(s => s.Id));

        // Removing a source cleans its ID from ModUpdateSourceOrder as well.
        vm2.RemoveModUpdateSource(otherId);
        Assert.Equal([ModUpdateSource.BuiltInId, customId], vm2.GetModUpdateSources().Select(s => s.Id));
    }

    private SettingsViewModel CreateSettingsViewModel(SettingsService settingsService, IAppLogger logger)
        => new(settingsService, new ThumbnailCacheService(logger, Path.Combine(_root, "thumbs")), () => null, () => null, logger);

    private static byte[] CreateZipmod(string guid, string version, string name)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifest = archive.CreateEntry("manifest.xml");
            using var writer = new StreamWriter(manifest.Open(), Encoding.UTF8);
            writer.Write($"<manifest><guid>{guid}</guid><version>{version}</version><name>{name}</name><game>Koikatsu</game></manifest>");
        }
        return ms.ToArray();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(50);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    private sealed class SilentLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? path = null) { }
    }
}
