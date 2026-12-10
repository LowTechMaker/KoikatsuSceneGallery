using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed class LauncherCoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("launcher").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Touch(string relative, string text = "")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    // ------------------------------------------------------------ probe

    [Fact]
    public void AKoikatsuFolderOffersGameStudioAndVr()
    {
        Touch("Koikatu.exe");
        Touch("CharaStudio.exe");
        Touch("KoikatuVR.exe");

        var info = GameInstallProbe.Probe(_root);

        Assert.Equal(ModGame.Koikatsu, info.Game);
        Assert.Equal(new[] { LaunchTarget.Game, LaunchTarget.Studio, LaunchTarget.GameVr }, info.Options.Select(o => o.Target));
        Assert.True(info.Option(LaunchTarget.GameVr)!.IsVr);
        Assert.False(info.HasBepInEx);
    }

    [Fact]
    public void KoikatsuPartyIsTheFallbackMainExe()
    {
        Touch("Koikatsu Party.exe");

        var info = GameInstallProbe.Probe(_root);

        Assert.Equal(ModGame.Koikatsu, info.Game);
        Assert.EndsWith("Koikatsu Party.exe", info.Option(LaunchTarget.Game)!.ExePath);
    }

    [Fact]
    public void SunshineVrEntriesNeedTheirPluginsOrExes()
    {
        Touch("KoikatsuSunshine.exe");
        Touch("CharaStudio.exe");
        Touch(@"BepInEx\plugins\KKS_VR\KKS_MainGameVR.dll");
        Touch("VRTheater.exe");

        var info = GameInstallProbe.Probe(_root);

        Assert.Equal(ModGame.KoikatsuSunshine, info.Game);
        Assert.Equal(
            new[] { LaunchTarget.Game, LaunchTarget.Studio, LaunchTarget.GameVr, LaunchTarget.VrTheater },
            info.Options.Select(o => o.Target));
        Assert.Equal("--vr", info.Option(LaunchTarget.GameVr)!.Arguments);
        Assert.Null(info.Option(LaunchTarget.StudioVr));
        Assert.True(info.HasBepInEx);
    }

    [Fact]
    public void AMissingFolderOffersNothing()
    {
        var info = GameInstallProbe.Probe(Path.Combine(_root, "nope"), ModGame.Koikatsu);

        Assert.False(info.Exists);
        Assert.Empty(info.Options);
    }

    [Fact]
    public void KKManagerIsFoundTwoLevelsDown()
    {
        Touch("Koikatu.exe");
        Touch(@"[UTILITY] KKManager\KKManager.exe");

        Assert.NotNull(GameInstallProbe.Probe(_root).KKManagerPath);
    }

    [Theory]
    [InlineData(LaunchTarget.Game, LaunchSlot.Game)]
    [InlineData(LaunchTarget.GameVr, LaunchSlot.Game)]
    [InlineData(LaunchTarget.OfficialVr, LaunchSlot.Game)]
    [InlineData(LaunchTarget.VrTheater, LaunchSlot.Game)]
    [InlineData(LaunchTarget.Studio, LaunchSlot.Studio)]
    [InlineData(LaunchTarget.StudioVr, LaunchSlot.Studio)]
    public void LaunchTargetToSlotAndOptionSlotMapCorrectly(LaunchTarget target, LaunchSlot expected)
    {
        Assert.Equal(expected, target.ToSlot());
        Assert.Equal(expected, new LaunchOption(target, @"C:\game\app.exe").Slot);
    }

    // ------------------------------------------------------------ setup.xml

    [Fact]
    public void SetupRoundTripsAndKeepsUnknownElements()
    {
        Touch(@"UserData\setup.xml", "<?xml version=\"1.0\"?><Setting><Width>800</Width><Extra>keep</Extra></Setting>");

        var read = GameSetupFile.Read(_root);
        Assert.True(read.Exists);
        Assert.False(read.Corrupted);
        Assert.Equal(800, read.Setup.Width);
        Assert.Equal(720, read.Setup.Height);

        GameSetupFile.Write(_root, read.Setup with { Width = 1920, Height = 1080, FullScreen = true, Quality = 2 });

        var again = GameSetupFile.Read(_root).Setup;
        Assert.Equal((1920, 1080, true, 2), (again.Width, again.Height, again.FullScreen, again.Quality));
        var text = File.ReadAllText(GameSetupFile.PathFor(_root));
        Assert.Contains("<Extra>keep</Extra>", text);
        Assert.Contains("<Size>1920 x 1080 (16 : 9)</Size>", text);
    }

    [Fact]
    public void ACorruptSetupIsReportedAndLeftAlone()
    {
        var path = Touch(@"UserData\setup.xml", "<Setting><Width>");

        var read = GameSetupFile.Read(_root);

        Assert.True(read.Corrupted);
        Assert.Equal(new GameSetup(), read.Setup);
        Assert.Equal("<Setting><Width>", File.ReadAllText(path));
    }

    [Fact]
    public void RegistryGetsBothGameAndStudioKeys()
    {
        var registry = new FakeRegistry();

        GameRegistrySettings.Apply(registry, ModGame.KoikatsuSunshine, new GameSetup { Width = 1600, Height = 900, Display = 1 });

        Assert.Equal(10, registry.Values.Count);
        Assert.Equal(1600, registry.Values[(@"Software\illusion\KoikatsuSunshine\CharaStudioV2", GameRegistrySettings.WidthValue)]);
        Assert.Equal(1, registry.Values[(@"Software\illusion\KoikatsuSunshine\KoikatsuSunshine", GameRegistrySettings.MonitorValue)]);
    }

    private sealed class FakeRegistry : ICurrentUserRegistry
    {
        public Dictionary<(string, string), int> Values { get; } = [];
        public void SetDWord(string subKey, string name, int value) => Values[(subKey, name)] = value;
    }

    // ------------------------------------------------------------ BepInEx

    private const string Cfg =
        "[Caching]\r\n\r\nEnabled = true\r\n\r\n[Logging.Console]\r\n\r\n## Enables showing a console\r\n# Setting type: Boolean\r\nEnabled = false\r\n";

    [Fact]
    public void TheConsoleSwitchChangesOnlyItsLine()
    {
        var path = Touch(@"BepInEx\config\BepInEx.cfg", Cfg);

        Assert.False(BepInExToggles.ReadConsoleEnabled(_root));
        Assert.True(BepInExToggles.WriteConsoleEnabled(_root, true));

        Assert.True(BepInExToggles.ReadConsoleEnabled(_root));
        Assert.Equal(Cfg.Replace("Enabled = false", "Enabled = true"), File.ReadAllText(path));
    }

    [Fact]
    public void WithoutAConfigTheConsoleSwitchIsUnknown()
    {
        Assert.Null(BepInExToggles.ReadConsoleEnabled(_root));
        Assert.False(BepInExToggles.WriteConsoleEnabled(_root, true));
    }

    [Fact]
    public void KnownPluginsAreListedAndRenamed()
    {
        Touch(@"BepInEx\plugins\KK_PovX.dll");
        Touch(@"BepInEx\plugins\sub\KK_AutoSave.dl_");
        Touch(@"BepInEx\plugins\SomethingElse.dll");

        var toggles = BepInExToggles.ListPlugins(_root);

        Assert.Equal(new[] { "KK_AutoSave", "KK_PovX" }, toggles.Select(t => t.Name));
        Assert.False(toggles[0].Enabled);
        Assert.True(toggles[1].Enabled);

        var off = BepInExToggles.SetPlugin(toggles[1], enabled: false);
        Assert.False(off.Enabled);
        Assert.True(File.Exists(Path.Combine(_root, @"BepInEx\plugins\KK_PovX.dl_")));
        Assert.False(File.Exists(Path.Combine(_root, @"BepInEx\plugins\KK_PovX.dll")));

        BepInExToggles.SetPlugin(toggles[0], enabled: true);
        Assert.True(File.Exists(Path.Combine(_root, @"BepInEx\plugins\sub\KK_AutoSave.dll")));
    }

    // ------------------------------------------------------------ folders and state

    [Fact]
    public void OnlyExistingFoldersAreListed()
    {
        Directory.CreateDirectory(Path.Combine(_root, @"UserData\Studio\scene"));
        Directory.CreateDirectory(Path.Combine(_root, @"UserData\housing"));

        var kk = GameFolders.List(_root, ModGame.Koikatsu).Select(f => f.Kind);
        var kks = GameFolders.List(_root, ModGame.KoikatsuSunshine).Select(f => f.Kind);

        Assert.Equal(new[] { GameFolderKind.Root, GameFolderKind.UserData, GameFolderKind.StudioScenes, GameFolderKind.Housing }, kk);
        Assert.DoesNotContain(GameFolderKind.Housing, kks);
    }

    [Fact]
    public async Task TheFirstRunSeedsFromTheModFoldersAndSavesRoundTrip()
    {
        var store = new LauncherStateStore(Path.Combine(_root, "launcher.json"));

        var seeded = await store.LoadAsync(@"D:\KK", null);
        Assert.Single(seeded.Installs);
        Assert.Equal(ModGame.Koikatsu, seeded.Active!.Game);

        var branch = new GameInstallation { Name = "KK branch B", Game = ModGame.Koikatsu, Folder = @"D:\KK-B", BackgroundMode = LauncherBackgroundMode.RandomScreenshot, ScreenshotFolder = @"D:\shots", MatchDisplayResolution = true, CharaImage = @"D:\chara.png", HideChara = true };
        await store.SaveAsync(seeded with { Installs = [.. seeded.Installs, branch], ActiveId = branch.Id, HideVr = true });

        var loaded = await store.LoadAsync(@"ignored", @"ignored");
        Assert.Equal(2, loaded.Installs.Count);
        Assert.Equal(branch, loaded.Active);
        Assert.True(loaded.HideVr);
    }

    [Fact]
    public async Task TheWallLookRoundTripsAndABrokenOneLoadsAsTheDefault()
    {
        var path = Path.Combine(_root, "launcher.json");
        var store = new LauncherStateStore(path);
        var tuned = new GameInstallation
        {
            Name = "tuned", Folder = @"D:\KK", BackgroundMode = LauncherBackgroundMode.SceneWall,
            WallTuning = SceneWallMotion.Preset(SceneWallPreset.DepthPulse),
        };
        await store.SaveAsync(new LauncherState { Installs = [tuned], ActiveId = tuned.Id });
        Assert.Equal(tuned, (await store.LoadAsync(null, null)).Active);

        // Hand-edited: null and out of range.
        var json = await File.ReadAllTextAsync(path);
        json = System.Text.RegularExpressions.Regex.Replace(json, @"""WallTuning"":\s*\{[^}]*\}", @"""WallTuning"": null");
        await File.WriteAllTextAsync(path, json);
        Assert.Equal(new SceneWallTuning(), (await store.LoadAsync(null, null)).Active!.WallTuning);

        await store.SaveAsync(new LauncherState { Installs = [tuned with { WallTuning = new SceneWallTuning { Depth = 3, Motion = -1 } }] });
        Assert.Equal(new SceneWallTuning { Depth = 1, Motion = 0 }, (await store.LoadAsync(null, null)).Active!.WallTuning);
    }

    [Theory]
    [InlineData(true, LauncherBackgroundMode.Custom)]
    [InlineData(true, LauncherBackgroundMode.RandomScreenshot)]
    [InlineData(false, LauncherBackgroundMode.RandomScene)]
    public async Task OlderWallSettingsLoadAsTheWallBackground(bool wallSwitch, LauncherBackgroundMode mode)
    {
        var store = new LauncherStateStore(Path.Combine(_root, "launcher.json"));
        var old = new GameInstallation { Name = "old", Folder = @"D:\KK", BackgroundMode = mode, SceneWall = wallSwitch };
        var plain = new GameInstallation { Name = "plain", Folder = @"D:\KK2", BackgroundMode = LauncherBackgroundMode.RandomScreenshot };
        await store.SaveAsync(new LauncherState { Installs = [old, plain], ActiveId = old.Id });

        var loaded = await store.LoadAsync(null, null);

        Assert.Equal(LauncherBackgroundMode.SceneWall, loaded.Installs[0].BackgroundMode);
        Assert.False(loaded.Installs[0].SceneWall);
        Assert.Equal(plain, loaded.Installs[1]);
    }

    [Fact]
    public async Task AStaleActiveIdFallsBackToTheFirstInstall()
    {
        var store = new LauncherStateStore(Path.Combine(_root, "launcher.json"));
        var state = LauncherStateStore.Seed(@"D:\KK", @"D:\KKS") with { ActiveId = "gone" };
        await store.SaveAsync(state);

        Assert.Equal(state.Installs[0], (await store.LoadAsync(null, null)).Active);
    }

    [Theory]
    [InlineData(1280, 720, "1280 x 720 (16 : 9)")]
    [InlineData(1920, 1200, "1920 x 1200 (8 : 5)")]
    public void SizeTextMatchesTheGame(int width, int height, string expected)
        => Assert.Equal(expected, GameSetup.FormatSize(width, height));
}
