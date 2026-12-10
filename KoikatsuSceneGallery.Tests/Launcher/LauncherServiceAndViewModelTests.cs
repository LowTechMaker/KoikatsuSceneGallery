using System.Diagnostics;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery.Tests;

public sealed class LauncherServiceAndViewModelTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("launcher-vm").FullName;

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

    private string CreateInstallFolder(string name = "KK")
    {
        var folder = Path.Combine(_root, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Koikatu.exe"), "");
        File.WriteAllText(Path.Combine(folder, "KoikatuVR.exe"), "");
        File.WriteAllText(Path.Combine(folder, "CharaStudio.exe"), "");
        Directory.CreateDirectory(Path.Combine(folder, "BepInEx"));
        Directory.CreateDirectory(Path.Combine(folder, "UserData"));
        return folder;
    }

    // ------------------------------------------------------------ LauncherCustomization

    [Fact]
    public void VisualPathHelpersResolveCharaAndCustomOrDefaultBackground()
    {
        var folder = CreateInstallFolder();
        Assert.Null(LauncherCustomization.FindCharaImage(folder));
        Assert.Null(LauncherCustomization.FindDefaultBackgroundImage(folder));

        var chara = Touch(@"KK\BepInEx\LauncherEN\Chara.png");
        var defaultBg = Touch(@"KK\BepInEx\LauncherEN\LauncherBG.png");
        var customBg = Touch(@"custom.png");

        Assert.Equal(chara, LauncherCustomization.FindCharaImage(folder));
        Assert.Equal(defaultBg, LauncherCustomization.FindDefaultBackgroundImage(folder));

        var withCustom = new GameInstallation { Folder = folder, BackgroundImage = customBg };
        Assert.Equal(customBg, LauncherCustomization.ResolveCustomBackgroundImage(withCustom));

        var withMissingCustom = new GameInstallation { Folder = folder, BackgroundImage = Path.Combine(_root, "gone.png") };
        Assert.Equal(defaultBg, LauncherCustomization.ResolveCustomBackgroundImage(withMissingCustom));
    }

    // ------------------------------------------------------------ LauncherService

    [Fact]
    public async Task LoadSeedsInstallsSavesJsonProbesActiveAndFiltersVr()
    {
        var kk = CreateInstallFolder("KK");
        var statePath = Path.Combine(_root, "launcher.json");
        using var service = new LauncherService(new LauncherStateStore(statePath), new NullLogger());

        var changedCount = 0;
        service.Changed += () => changedCount++;

        await service.LoadAsync(kk, null);

        Assert.True(File.Exists(statePath));
        Assert.Single(service.State.Installs);
        Assert.NotNull(service.ActiveInfo);
        Assert.True(changedCount >= 1);
        Assert.Contains(service.Options, o => o.IsVr);

        await service.SetHideVrAsync(true);
        Assert.DoesNotContain(service.Options, o => o.IsVr);

        await service.SetHideVrAsync(false);
        Assert.Contains(service.Options, o => o.IsVr);
    }

    [Fact]
    public async Task LaunchAsyncMatchesDisplayResolutionBeforeStartingProcess()
    {
        var kk = CreateInstallFolder("KK");
        var registry = new FakeRegistry();
        var statePath = Path.Combine(_root, "launcher.json");
        var sessionTcs = new TaskCompletionSource<SessionReport>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var service = new LauncherService(
            new LauncherStateStore(statePath),
            new NullLogger(),
            registry,
            displaySize: _ => (2560, 1440),
            isSlotRunning: (_, _) => false,
            startProcess: _ => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            }));

        service.SessionEnded += report => sessionTcs.TrySetResult(report);
        await service.LoadAsync(kk, null);
        await service.UpdateAsync(service.State with
        {
            Installs = [service.Active! with { MatchDisplayResolution = true }],
        });

        var option = service.ActiveInfo!.Option(LaunchTarget.Game)!;
        await service.LaunchAsync(option);
        var report = await sessionTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var setup = GameSetupFile.Read(kk).Setup;
        Assert.Equal((2560, 1440), (setup.Width, setup.Height));
        Assert.Equal(2560, registry.Values[(@"Software\illusion\Koikatu\Koikatu", GameRegistrySettings.WidthValue)]);
        Assert.Null(service.RunningInstallId);
        Assert.Equal(service.Active!.Id, report.InstallId);
        Assert.Same(report, service.LastSession);
    }

    [Fact]
    public async Task FastExitingProcessClearsRunningIdAndDoesNotLoseConcurrentStateEdits()
    {
        var kk = CreateInstallFolder("KK");
        var statePath = Path.Combine(_root, "launcher.json");
        var sessionTcs = new TaskCompletionSource<SessionReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t0 = new DateTimeOffset(2026, 12, 2, 14, 0, 0, TimeSpan.FromHours(8));
        var calls = 0;

        using var service = new LauncherService(
            new LauncherStateStore(statePath),
            new NullLogger(),
            isSlotRunning: (_, _) => false,
            startProcess: _ => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            }),
            now: () => Interlocked.Increment(ref calls) == 1 ? t0 : t0.AddMinutes(5));

        service.SessionEnded += report => sessionTcs.TrySetResult(report);
        await service.LoadAsync(kk, null);

        var launchTask = service.LaunchAsync(service.ActiveInfo!.Option(LaunchTarget.Game)!);
        var hideVrTask = service.SetHideVrAsync(true);
        await Task.WhenAll(launchTask, hideVrTask);

        var report = await sessionTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await service.StopAsync();

        Assert.Null(service.RunningInstallId);
        Assert.True(service.State.HideVr);
        Assert.Equal(1, service.Active!.Stats.Sessions);
        Assert.Equal(300L, service.Active!.Stats.TotalSeconds);
        Assert.Equal(t0.AddMinutes(5), report.Ended);
    }

    [Fact]
    public async Task StopAndDisposeDrainCleanlyAndIgnorePostDisposeMutations()
    {
        var kk = CreateInstallFolder("KK");
        var service = new LauncherService(new LauncherStateStore(Path.Combine(_root, "launcher.json")), new NullLogger());
        await service.LoadAsync(kk, null);

        await service.StopAsync();
        service.Dispose();
        service.Dispose();

        await service.SetHideVrAsync(true);
        await service.RefreshAsync();
        Assert.False(service.State.HideVr);
    }

    [Fact]
    public async Task GameSettingsLoadAndSaveRoundTripsFilesAndRegistry()
    {
        var kk = CreateInstallFolder("KK");
        Touch(@"KK\BepInEx\config\BepInEx.cfg", "[Logging.Console]\r\nEnabled = false\r\n");
        Touch(@"KK\BepInEx\plugins\KK_PovX.dll");
        var registry = new FakeRegistry();

        using var service = new LauncherService(new LauncherStateStore(Path.Combine(_root, "launcher.json")), new NullLogger(), registry);
        await service.LoadAsync(kk, null);
        var install = service.Active!;

        var snapshot = await service.LoadGameSettingsAsync(install);
        Assert.False(snapshot.ConsoleEnabled);
        var toggle = Assert.Single(snapshot.Plugins);
        Assert.True(toggle.Enabled);

        var newSetup = new GameSetup { Width = 1920, Height = 1080, Quality = 2, FullScreen = true, Display = 1 };
        var failures = await service.SaveGameSettingsAsync(
            install,
            newSetup,
            snapshot.ConsoleEnabled,
            consoleOn: true,
            pluginChanges: [(toggle, false)],
            matchDisplay: true);

        Assert.Empty(failures);
        Assert.Equal(newSetup, GameSetupFile.Read(kk).Setup);
        Assert.True(BepInExToggles.ReadConsoleEnabled(kk));
        Assert.True(File.Exists(Path.Combine(kk, @"BepInEx\plugins\KK_PovX.dl_")));
        Assert.Equal(1920, registry.Values[(@"Software\illusion\Koikatu\Koikatu", GameRegistrySettings.WidthValue)]);
        Assert.True(service.Active!.MatchDisplayResolution);
    }

    [Fact]
    public async Task RunFullHealthCheckIncludesRuntimeFlagsAndHonorsCancellation()
    {
        var kk = CreateInstallFolder("KK");
        using var service = new LauncherService(
            new LauncherStateStore(Path.Combine(_root, "launcher.json")),
            new NullLogger(),
            isAnyGameRunning: _ => true,
            runsAtLowIntegrity: () => true);

        await service.LoadAsync(kk, null);
        var findings = await service.RunFullHealthCheckAsync(service.Active!, service.ActiveInfo!);

        Assert.Equal(HealthIssue.AlreadyRunning, findings[0].Issue);
        Assert.Contains(findings, f => f.Issue == HealthIssue.LowIntegrity);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.RunFullHealthCheckAsync(service.Active!, service.ActiveInfo!, cts.Token));
    }

    // ------------------------------------------------------------ LauncherViewModel

    [Fact]
    public async Task ViewModelRefreshActiveResolvesFoldersCharaAndAnOldRandomSceneSettingShowsTheWall()
    {
        var kk = CreateInstallFolder("KK");
        var chara = Touch(@"KK\BepInEx\LauncherEN\Chara.png");
        var defaultBg = Touch(@"KK\BepInEx\LauncherEN\LauncherBG.png");
        var scene1 = Touch("scene1.png");
        var scene2 = Touch("scene2.png");

        using var service = new LauncherService(new LauncherStateStore(Path.Combine(_root, "launcher.json")), new NullLogger());
        await service.LoadAsync(kk, null);
        using var vm = new LauncherViewModel(service, new NullLogger(), _ => 0);

        await vm.RefreshActiveAsync([scene1, scene2]);
        Assert.Contains(vm.ActiveFolders, f => f.Kind == GameFolderKind.BepInEx);
        Assert.Equal(chara, vm.CharaImagePath);
        Assert.Equal(defaultBg, vm.BackgroundImagePath);
        Assert.Empty(vm.SceneWallPaths);
        Assert.False(vm.UseBackgroundVeil);

        // The single random card is gone (user decision): a launcher.json that still
        // says RandomScene gets the wall, never one card as the background.
        await service.UpdateAsync(service.State with
        {
            Installs = [service.Active! with { BackgroundMode = LauncherBackgroundMode.RandomScene }],
        });
        Assert.True(LauncherCustomization.UsesSceneWall(service.Active!));
        vm.ResetVisitCache();
        await vm.RefreshActiveAsync([scene1, scene2]);
        Assert.Null(vm.BackgroundImagePath);
        Assert.Equal(2, vm.SceneWallPaths.Count);
    }

    [Fact]
    public async Task ViewModelPreLaunchEvaluationFiltersBannerAndDetectsBlockingFindings()
    {
        var folder = Path.Combine(_root, "MissingBep");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Koikatu.exe"), "");

        // Case 1: warnings only (NoBepInEx + LowIntegrity) -> NeedsConfirmation is false.
        using (var warningOnlyService = new LauncherService(
            new LauncherStateStore(Path.Combine(_root, "warn.json")),
            new NullLogger(),
            isAnyGameRunning: _ => false,
            runsAtLowIntegrity: () => true))
        {
            await warningOnlyService.LoadAsync(folder, null);
            using var vm = new LauncherViewModel(warningOnlyService, new NullLogger());

            var eval = await vm.EvaluatePreLaunchAsync();
            Assert.NotNull(eval);
            Assert.False(eval.NeedsConfirmation);
            Assert.False(vm.IsCheckingHealth);
            Assert.DoesNotContain(vm.HealthFindings, f => f.Issue == HealthIssue.LowIntegrity);
            Assert.Contains(vm.HealthFindings, f => f.Issue == HealthIssue.NoBepInEx);
            Assert.True(vm.HasVisibleHealthFindings);

            vm.DismissCurrentHealthFindings();
            Assert.False(vm.HasVisibleHealthFindings);
        }

        // Case 2: AlreadyRunning + Error (missing exe) -> NeedsConfirmation is true and blocking items come first.
        var noExeFolder = Path.Combine(_root, "EmptyInstall");
        Directory.CreateDirectory(noExeFolder);
        using var blockingService = new LauncherService(
            new LauncherStateStore(Path.Combine(_root, "block.json")),
            new NullLogger(),
            isAnyGameRunning: _ => true,
            runsAtLowIntegrity: () => true);

        await blockingService.LoadAsync(noExeFolder, null);
        using var blockingVm = new LauncherViewModel(blockingService, new NullLogger());
        var blockingEval = await blockingVm.EvaluatePreLaunchAsync();

        Assert.NotNull(blockingEval);
        Assert.True(blockingEval.NeedsConfirmation);
        Assert.Contains(blockingEval.BlockingFindings, f => f.Issue == HealthIssue.AlreadyRunning);
        Assert.Contains(blockingEval.BlockingFindings, f => f.Issue == HealthIssue.ExeMissing);
        Assert.DoesNotContain(blockingVm.HealthFindings, f => f.Issue == HealthIssue.AlreadyRunning);
        Assert.True(LauncherViewModel.IsBlockingFinding(blockingEval.OrderedForDialog[0]));
    }

    [Fact]
    public async Task ViewModelHealthCheckNotifiesIsCheckingHealthAndHonorsCancellation()
    {
        var kk = CreateInstallFolder("KK");
        using var service = new LauncherService(new LauncherStateStore(Path.Combine(_root, "cancel.json")), new NullLogger());
        await service.LoadAsync(kk, null);
        using var vm = new LauncherViewModel(service, new NullLogger());

        // Safe no-op when idle.
        vm.CancelHealthCheck();

        var transitions = new List<bool>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LauncherViewModel.IsCheckingHealth))
                transitions.Add(vm.IsCheckingHealth);
        };

        using var preCancelled = new CancellationTokenSource();
        preCancelled.Cancel();

        var eval = await vm.EvaluatePreLaunchAsync(preCancelled.Token);
        Assert.NotNull(eval);
        Assert.True(eval.Cancelled);
        Assert.False(eval.NeedsConfirmation);
        Assert.False(vm.IsCheckingHealth);
        Assert.Equal([true, false], transitions);

        transitions.Clear();
        var manual = await vm.RunManualHealthCheckAsync(preCancelled.Token);
        Assert.Null(manual);
        Assert.False(vm.IsCheckingHealth);
        Assert.Equal([true, false], transitions);

        // Cancelling via PropertyChanged transition (as MainWindow.Activity does) never throws and clears IsCheckingHealth.
        transitions.Clear();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LauncherViewModel.IsCheckingHealth) && vm.IsCheckingHealth)
                vm.CancelHealthCheck();
        };
        var hookEval = await vm.EvaluatePreLaunchAsync();
        Assert.NotNull(hookEval);
        Assert.False(vm.IsCheckingHealth);
        Assert.Equal([true, false], transitions);
    }

    [Fact]
    public async Task LauncherServiceAndViewModelPublishActivitiesToActivityCenter()
    {
        var kk = CreateInstallFolder("KK");
        var activities = new BackgroundActivityCenter();
        var seenGameActivity = false;
        var seenHealthActivity = false;
        activities.Changed += () =>
        {
            foreach (var item in activities.Snapshot())
            {
                if (item.Id == "launcher-game") seenGameActivity = true;
                if (item.Id == "launcher-health")
                {
                    seenHealthActivity = true;
                    item.Cancel?.Invoke();
                }
            }
        };

        var sessionEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new LauncherService(
            new LauncherStateStore(Path.Combine(_root, "activity.json")),
            new NullLogger(),
            isSlotRunning: (_, _) => false,
            startProcess: _ => Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c exit 0",
                CreateNoWindow = true,
                UseShellExecute = false,
            }),
            activities: activities,
            gameRunningTitle: () => "Game running");
        service.SessionEnded += _ => sessionEnded.TrySetResult();

        await service.LoadAsync(kk, null);
        using var vm = new LauncherViewModel(
            service,
            new NullLogger(),
            activities: activities,
            healthCheckTitle: () => "Checking health");

        var eval = await vm.EvaluatePreLaunchAsync();
        Assert.NotNull(eval);
        Assert.True(seenHealthActivity);
        Assert.Empty(activities.Snapshot());

        await service.LaunchAsync(service.ActiveInfo!.Option(LaunchTarget.Game)!);
        await sessionEnded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await service.StopAsync();

        Assert.True(seenGameActivity);
        Assert.Empty(activities.Snapshot());
    }

    // ------------------------------------------------------------ appearance (settings' launcher category)

    [Fact]
    public void TheCharacterIsTheChosenPictureElseCharaPngAndNoneWhenHidden()
    {
        var folder = CreateInstallFolder();
        var gameChara = Touch(@"KK\BepInEx\LauncherEN\Chara.png");
        var chosen = Touch("mine.png");

        Assert.Equal(gameChara, LauncherCustomization.ResolveCharaImage(new GameInstallation { Folder = folder }));
        Assert.Equal(chosen, LauncherCustomization.ResolveCharaImage(new GameInstallation { Folder = folder, CharaImage = chosen }));
        // A chosen picture that was moved away falls back to the game's.
        Assert.Equal(gameChara, LauncherCustomization.ResolveCharaImage(new GameInstallation { Folder = folder, CharaImage = Path.Combine(_root, "gone.png") }));
        Assert.Null(LauncherCustomization.ResolveCharaImage(new GameInstallation { Folder = folder, CharaImage = chosen, HideChara = true }));
    }

    [Fact]
    public void ScreenshotsArePicturesUnderCapIncludingSubfolders()
    {
        var folder = CreateInstallFolder();
        var cap = LauncherCustomization.DefaultScreenshotFolder(folder);
        Assert.Equal(Path.Combine(folder, "UserData", "cap"), cap);
        Assert.Empty(LauncherCustomization.ListScreenshots(cap));

        var a = Touch(@"KK\UserData\cap\a.png");
        var b = Touch(@"KK\UserData\cap\2026\b.JPG");
        Touch(@"KK\UserData\cap\notes.txt");
        Touch(@"KK\UserData\Studio\scene\not-a-screenshot.png");

        Assert.Equal(new[] { b, a }.Order(StringComparer.OrdinalIgnoreCase), LauncherCustomization.ListScreenshots(cap));
    }

    [Fact]
    public void TheScreenshotFolderIsTheChosenOneWhileItExistsElseUserDataCap()
    {
        var folder = CreateInstallFolder();
        var mine = Path.Combine(_root, "my shots");
        Directory.CreateDirectory(mine);
        var cap = Path.Combine(folder, "UserData", "cap");

        Assert.Equal(cap, LauncherCustomization.ResolveScreenshotFolder(new GameInstallation { Folder = folder }));
        Assert.Equal(mine, LauncherCustomization.ResolveScreenshotFolder(new GameInstallation { Folder = folder, ScreenshotFolder = mine }));
        Assert.Equal(cap, LauncherCustomization.ResolveScreenshotFolder(new GameInstallation { Folder = folder, ScreenshotFolder = Path.Combine(_root, "gone") }));
    }

    [Fact]
    public async Task ViewModelDealsFromTheChosenScreenshotFolder()
    {
        var kk = CreateInstallFolder("KK");
        Touch(@"KK\UserData\cap\game.png");
        var mine = Touch(@"shots\mine.png");
        using var service = new LauncherService(new LauncherStateStore(Path.Combine(_root, "launcher.json")), new NullLogger());
        await service.LoadAsync(kk, null);
        using var vm = new LauncherViewModel(service, new NullLogger(), _ => 0);

        await service.UpdateInstallAsync(service.Active!.Id, install => install with
        {
            BackgroundMode = LauncherBackgroundMode.RandomScreenshot,
            ScreenshotFolder = Path.GetDirectoryName(mine),
        });
        await vm.RefreshActiveAsync([]);

        Assert.Equal(mine, vm.BackgroundImagePath);
        Assert.False(vm.UsePlainBackground);
    }

    [Fact]
    public async Task ViewModelDealsARandomScreenshotInScreenshotMode()
    {
        var kk = CreateInstallFolder("KK");
        var defaultBg = Touch(@"KK\BepInEx\LauncherEN\LauncherBG.png");
        using var service = new LauncherService(new LauncherStateStore(Path.Combine(_root, "launcher.json")), new NullLogger());
        await service.LoadAsync(kk, null);
        using var vm = new LauncherViewModel(service, new NullLogger(), _ => 0);

        // No screenshots yet: the picture stays.
        await service.UpdateInstallAsync(service.Active!.Id, install => install with { BackgroundMode = LauncherBackgroundMode.RandomScreenshot });
        await vm.RefreshActiveAsync([]);
        Assert.Equal(defaultBg, vm.BackgroundImagePath);

        var shot = Touch(@"KK\UserData\cap\shot.png");
        vm.ResetVisitCache();
        await vm.RefreshActiveAsync([]);
        Assert.Equal(shot, vm.BackgroundImagePath);
        Assert.False(vm.UseBackgroundVeil);
        Assert.Empty(vm.SceneWallPaths);
    }

    [Fact]
    public async Task TheSceneWallTakesDifferentCardsAndWaitsForThemToArrive()
    {
        var kk = CreateInstallFolder("KK");
        var defaultBg = Touch(@"KK\BepInEx\LauncherEN\LauncherBG.png");
        string[] scenes = [.. Enumerable.Range(0, 5).Select(i => Touch($"scene{i}.png"))];
        using var service = new LauncherService(new LauncherStateStore(Path.Combine(_root, "launcher.json")), new NullLogger());
        await service.LoadAsync(kk, null);
        using var vm = new LauncherViewModel(service, new NullLogger(), max => max - 1);
        await service.UpdateInstallAsync(service.Active!.Id, install => install with { BackgroundMode = LauncherBackgroundMode.SceneWall });

        // Before the library is in: a plain background, never LauncherBG.png first
        // (user request), and the wall fills once the cards come.
        await vm.RefreshActiveAsync([]);
        Assert.Null(vm.BackgroundImagePath);
        Assert.True(vm.UsePlainBackground);
        Assert.Empty(vm.SceneWallPaths);
        Assert.True(vm.TryResolveRandomBackground(scenes));
        Assert.Null(vm.BackgroundImagePath);
        Assert.True(vm.UsePlainBackground);
        Assert.Equal(scenes.Order(), vm.SceneWallPaths.Order());
        Assert.Equal(scenes.Length, vm.SceneWallPaths.Distinct().Count());

        // Kept for the visit; choosing the picture goes back to it at once.
        var wall = vm.SceneWallPaths;
        await vm.RefreshActiveAsync(scenes);
        Assert.Same(wall, vm.SceneWallPaths);
        await service.UpdateInstallAsync(service.Active!.Id, install => install with { BackgroundMode = LauncherBackgroundMode.Custom });
        await vm.RefreshActiveAsync(scenes);
        Assert.Empty(vm.SceneWallPaths);
        Assert.Equal(defaultBg, vm.BackgroundImagePath);
        Assert.False(vm.UsePlainBackground);
    }

    [Fact]
    public async Task ChangingTheWallLookKeepsTheDealtCards()
    {
        var kk = CreateInstallFolder("KK");
        string[] scenes = [.. Enumerable.Range(0, 4).Select(i => Touch($"scene{i}.png"))];
        using var service = new LauncherService(new LauncherStateStore(Path.Combine(_root, "launcher.json")), new NullLogger());
        await service.LoadAsync(kk, null);
        using var vm = new LauncherViewModel(service, new NullLogger(), _ => 0);
        await service.UpdateInstallAsync(service.Active!.Id, install => install with { BackgroundMode = LauncherBackgroundMode.SceneWall });
        await vm.RefreshActiveAsync(scenes);
        var wall = vm.SceneWallPaths;
        Assert.Equal(new SceneWallTuning(), vm.WallTuning);

        var look = SceneWallMotion.Preset(SceneWallPreset.Immersive);
        await service.UpdateInstallAsync(service.Active!.Id, install => install with { WallTuning = look });
        await vm.RefreshActiveAsync(scenes);

        Assert.Equal(look, vm.WallTuning);
        Assert.Same(wall, vm.SceneWallPaths);
    }

    [Fact]
    public async Task TheOldWallSwitchStillShowsTheWall()
    {
        var kk = CreateInstallFolder("KK");
        Touch(@"KK\BepInEx\LauncherEN\LauncherBG.png");
        using var service = new LauncherService(new LauncherStateStore(Path.Combine(_root, "launcher.json")), new NullLogger());
        await service.LoadAsync(kk, null);
        using var vm = new LauncherViewModel(service, new NullLogger(), _ => 0);
        await service.UpdateInstallAsync(service.Active!.Id, install => install with { SceneWall = true });

        await vm.RefreshActiveAsync([Touch("scene.png")]);

        Assert.Single(vm.SceneWallPaths);
        Assert.Null(vm.BackgroundImagePath);
    }

    [Fact]
    public async Task UpdateInstallChangesOnlyThatInstallAndIsSaved()
    {
        var kk = CreateInstallFolder("KK");
        var statePath = Path.Combine(_root, "launcher.json");
        using var service = new LauncherService(new LauncherStateStore(statePath), new NullLogger());
        await service.LoadAsync(kk, null);
        var other = new GameInstallation { Name = "other", Folder = kk };
        await service.UpdateAsync(service.State with { Installs = [.. service.State.Installs, other] });

        await service.UpdateInstallAsync(other.Id, install => install with { HideChara = true });

        Assert.False(service.State.Installs[0].HideChara);
        Assert.True(service.State.Installs[1].HideChara);
        var reloaded = await new LauncherStateStore(statePath).LoadAsync(null, null);
        Assert.True(reloaded.Installs.Single(install => install.Id == other.Id).HideChara);
    }

    [Fact]
    public async Task DualSlotLaunchAllowsGameAndStudioConcurrentlyWithIndependentActivitiesAndReports()
    {
        var kk = CreateInstallFolder("KK");
        Touch(@"KK\CharaStudio.exe");
        var statePath = Path.Combine(_root, "launcher.json");
        var activities = new RecordingActivityCenter();
        var startedProcesses = new List<Process>();
        var reports = new List<SessionReport>();
        var twoReports = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var service = new LauncherService(
            new LauncherStateStore(statePath),
            new NullLogger(),
            isSlotRunning: (_, _) => false,
            startProcess: _ =>
            {
                var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c \"ping -n 30 127.0.0.1 >nul\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                })!;
                startedProcesses.Add(p);
                return p;
            },
            activities: activities);

        service.SessionEnded += report =>
        {
            lock (reports)
            {
                reports.Add(report);
                if (reports.Count == 2) twoReports.TrySetResult();
            }
        };

        try
        {
            await service.LoadAsync(kk, null);
            var gameOption = service.ActiveInfo!.Option(LaunchTarget.Game)!;
            var studioOption = service.ActiveInfo!.Option(LaunchTarget.Studio)!;

            Assert.Equal(LaunchOutcome.Started, await service.LaunchAsync(gameOption));
            Assert.True(service.IsGameRunning);
            Assert.False(service.IsStudioRunning);
            Assert.True(service.IsAnyRunning);

            Assert.Equal(LaunchOutcome.Started, await service.LaunchAsync(studioOption));
            Assert.True(service.IsGameRunning);
            Assert.True(service.IsStudioRunning);
            Assert.Equal(2, startedProcesses.Count);
            Assert.Equal(["launcher-game", "launcher-studio"], activities.BegunIds);
            Assert.Equal(2, activities.ActiveCount);

            startedProcesses[0].Kill(entireProcessTree: true);
            await WaitUntilAsync(() => !service.IsGameRunning);
            Assert.True(service.IsStudioRunning);
            Assert.True(service.IsAnyRunning);
            Assert.Equal(1, activities.ActiveCount);

            startedProcesses[1].Kill(entireProcessTree: true);
            await twoReports.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(service.IsAnyRunning);
            Assert.Equal(0, activities.ActiveCount);
            Assert.Contains(reports, r => r.Target == LaunchTarget.Game);
            Assert.Contains(reports, r => r.Target == LaunchTarget.Studio);
        }
        finally
        {
            foreach (var p in startedProcesses)
            {
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            }
        }
    }

    [Theory]
    [InlineData(LaunchTarget.Game, LaunchTarget.Game)]
    [InlineData(LaunchTarget.Game, LaunchTarget.GameVr)]
    [InlineData(LaunchTarget.Studio, LaunchTarget.Studio)]
    [InlineData(LaunchTarget.Studio, LaunchTarget.StudioVr)]
    public async Task SameSlotLaunchIsBlockedAcrossVariants(LaunchTarget first, LaunchTarget second)
    {
        var kks = CreateInstallFolder("KKS");
        Touch(@"KKS\KoikatsuSunshine.exe");
        Touch(@"KKS\CharaStudio.exe");
        Touch(@"KKS\BepInEx\plugins\KKS_VR\KKS_MainGameVR.dll");
        Touch(@"KKS\BepInEx\plugins\KKS_VR\KKS_CharaStudioVR.dll");
        var statePath = Path.Combine(_root, "launcher.json");
        var startedProcesses = new List<Process>();

        using var service = new LauncherService(
            new LauncherStateStore(statePath),
            new NullLogger(),
            isSlotRunning: (_, _) => false,
            startProcess: _ =>
            {
                var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c \"ping -n 30 127.0.0.1 >nul\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                })!;
                startedProcesses.Add(p);
                return p;
            });

        try
        {
            await service.LoadAsync(null, kks);
            var firstOption = service.ActiveInfo!.Option(first)!;
            var secondOption = service.ActiveInfo!.Option(second)!;

            Assert.Equal(LaunchOutcome.Started, await service.LaunchAsync(firstOption));
            Assert.Equal(LaunchOutcome.AlreadyRunning, await service.LaunchAsync(secondOption));
            Assert.Single(startedProcesses);
        }
        finally
        {
            foreach (var p in startedProcesses)
            {
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task ExternalProcessCheckAndHealthCheckAreSlotAware()
    {
        var kk = CreateInstallFolder("KK");
        Touch(@"KK\CharaStudio.exe");
        var statePath = Path.Combine(_root, "launcher.json");
        var startCount = 0;

        using var service = new LauncherService(
            new LauncherStateStore(statePath),
            new NullLogger(),
            isSlotRunning: (_, slot) => slot == LaunchSlot.Game,
            startProcess: _ =>
            {
                startCount++;
                return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                });
            });

        await service.LoadAsync(kk, null);
        var gameFindings = await service.RunFullHealthCheckAsync(service.Active!, service.ActiveInfo!, LaunchSlot.Game);
        var studioFindings = await service.RunFullHealthCheckAsync(service.Active!, service.ActiveInfo!, LaunchSlot.Studio);

        Assert.Contains(gameFindings, f => f.Issue == HealthIssue.AlreadyRunning);
        Assert.DoesNotContain(studioFindings, f => f.Issue == HealthIssue.AlreadyRunning);

        Assert.Equal(LaunchOutcome.AlreadyRunning, await service.LaunchAsync(service.ActiveInfo!.Option(LaunchTarget.Game)!));
        Assert.Equal(0, startCount);

        Assert.Equal(LaunchOutcome.Started, await service.LaunchAsync(service.ActiveInfo!.Option(LaunchTarget.Studio)!));
        Assert.Equal(1, startCount);
    }

    [Fact]
    public async Task DisposeCleansUpBothRunningSlotsAndActivities()
    {
        var kk = CreateInstallFolder("KK");
        Touch(@"KK\CharaStudio.exe");
        var statePath = Path.Combine(_root, "launcher.json");
        var activities = new RecordingActivityCenter();
        var startedProcesses = new List<Process>();

        var service = new LauncherService(
            new LauncherStateStore(statePath),
            new NullLogger(),
            isSlotRunning: (_, _) => false,
            startProcess: _ =>
            {
                var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c \"ping -n 30 127.0.0.1 >nul\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                })!;
                startedProcesses.Add(p);
                return p;
            },
            activities: activities);

        try
        {
            await service.LoadAsync(kk, null);
            await service.LaunchAsync(service.ActiveInfo!.Option(LaunchTarget.Game)!);
            await service.LaunchAsync(service.ActiveInfo!.Option(LaunchTarget.Studio)!);
            Assert.Equal(2, activities.ActiveCount);

            service.Dispose();

            Assert.False(service.IsAnyRunning);
            Assert.Null(service.RunningInstallId);
            Assert.Equal(0, activities.ActiveCount);
        }
        finally
        {
            foreach (var p in startedProcesses)
            {
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(50);
    }

    private sealed class RecordingActivityCenter : IBackgroundActivityCenter
    {
        private int _activeCount;
        public List<string> BegunIds { get; } = [];
        public int ActiveCount => Volatile.Read(ref _activeCount);
        public event Action? Changed { add { } remove { } }
        public IReadOnlyList<BackgroundActivitySnapshot> Snapshot() => [];
        public void Cancel(string id) { }
        public IBackgroundActivityScope Begin(string id, string title, Action? cancel = null, string? detail = null, double? progress = null)
        {
            BegunIds.Add(id);
            Interlocked.Increment(ref _activeCount);
            return new Scope(id, () => Interlocked.Decrement(ref _activeCount));
        }

        private sealed class Scope(string id, Action onDispose) : IBackgroundActivityScope
        {
            private int _disposed;
            public string Id => id;
            public void Report(string? detail = null, double? progress = null) { }
            public void SetTitle(string title) { }
            public void SetCancel(Action? cancel) { }
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0) onDispose();
            }
        }
    }

    private sealed class FakeRegistry : ICurrentUserRegistry
    {
        public Dictionary<(string, string), int> Values { get; } = [];
        public void SetDWord(string subKey, string name, int value) => Values[(subKey, name)] = value;
    }

    private sealed class NullLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? path = null) { }
    }
}
