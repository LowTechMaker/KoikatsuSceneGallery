using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

/// <summary>The launcher's tools: plugin scan, play stats, crash summary, health check.</summary>
public sealed class LauncherToolsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("launcher-tools").FullName;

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

    // ------------------------------------------------------------ plugins

    [Fact]
    public void ThePluginListHasEveryAssemblyEnabledOrNot()
    {
        Touch(@"BepInEx\plugins\KKAPI.dll", "not really a dll");
        Touch(@"BepInEx\plugins\Sub\Foo.dl_");
        Touch(@"BepInEx\patchers\Patch.dll");
        Touch(@"BepInEx\plugins\readme.txt");

        var plugins = BepInExPluginCatalog.List(_root);

        Assert.Equal(new[] { "Foo", "KKAPI", "Patch" }, plugins.Select(p => p.DisplayName));
        var foo = plugins.Single(p => p.DisplayName == "Foo");
        Assert.False(foo.Enabled);
        Assert.Equal(Path.Combine("Sub", "Foo.dll"), foo.RelativePath);
        Assert.Equal(PluginKind.Patcher, plugins.Single(p => p.DisplayName == "Patch").Kind);
        // Not an assembly: listed by file name, no details.
        Assert.Null(plugins.Single(p => p.DisplayName == "KKAPI").Guid);
    }

    [Fact]
    public void AnAssemblyWithoutBepInPluginHasNoDetails()
    {
        var copy = Path.Combine(_root, @"BepInEx\plugins\Plain.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(typeof(BepInExPluginCatalog).Assembly.Location, copy);

        var entry = Assert.Single(BepInExPluginCatalog.List(_root));
        Assert.Null(entry.Guid);
        Assert.Equal("Plain", entry.DisplayName);
    }

    [Fact]
    public void ARealBepInPluginAssemblyListsItsDetailsAndProcesses()
    {
        var bytes = ModUpdates.TestArchives.PluginDll("com.example.real", "Real Plugin", "2.3", "Koikatu", "CharaStudio");
        var path = Path.Combine(_root, @"BepInEx\plugins\Real.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);

        var entry = Assert.Single(BepInExPluginCatalog.List(_root));

        Assert.Equal("com.example.real", entry.Guid);
        Assert.Equal("Real Plugin", entry.Name);
        Assert.Equal("2.3", entry.Version);
        using var stream = File.OpenRead(path);
        Assert.Equal(new[] { "Koikatu", "CharaStudio" }, BepInExPluginCatalog.ReadBepInProcesses(stream));
    }

    [Fact]
    public void TheSamePatcherEnabledTwiceIsAConflictButADisabledCopyIsNot()
    {
        Touch(@"BepInEx\patchers\A\Dup.dll");
        Touch(@"BepInEx\patchers\B\Dup.dll");
        Touch(@"BepInEx\patchers\C\Off.dll");
        Touch(@"BepInEx\patchers\D\Off.dl_");

        var conflict = Assert.Single(BepInExPluginCatalog.FindConflicts(BepInExPluginCatalog.List(_root)));
        Assert.Equal(PluginConflictKind.SameFile, conflict.Kind);
        Assert.Equal(2, conflict.Entries.Count);
    }

    [Fact]
    public void ALibraryShippedTwiceIsNotAConflict()
    {
        // Plugins bring their own Newtonsoft.Json and the like; BepInEx does not mind.
        Touch(@"BepInEx\plugins\StudioMCP\Newtonsoft.Json.dll");
        Touch(@"BepInEx\plugins\XUnity.AutoTranslator\Translators\FullNET\Newtonsoft.Json.dll");

        Assert.Empty(BepInExPluginCatalog.FindConflicts(BepInExPluginCatalog.List(_root)));
    }

    [Fact]
    public void TwoPluginsWithOneGuidAreAConflict()
    {
        PluginEntry Entry(string path, string guid) => new(PluginKind.Plugin, path, path, true, guid, guid, "1.0", 1);
        var conflicts = BepInExPluginCatalog.FindConflicts([Entry(@"x\A.dll", "com.x"), Entry(@"y\B.dll", "com.x"), Entry(@"z\C.dll", "com.z")]);

        var conflict = Assert.Single(conflicts);
        Assert.Equal(PluginConflictKind.SameGuid, conflict.Kind);
        Assert.Equal("com.x", conflict.Key);
    }

    // ------------------------------------------------------------ sessions and logs

    [Fact]
    public void ShortSessionsDoNotCountAsPlay()
    {
        var start = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var stats = new PlayStats()
            .Add(start, start.AddSeconds(5))
            .Add(start, start.AddMinutes(30));

        Assert.Equal((1, 1800L, start.AddMinutes(30)), (stats.Sessions, stats.TotalSeconds, stats.LastPlayed!.Value));
    }

    [Fact]
    public void TheSessionOutputCountsFilesWrittenSinceTheStart()
    {
        var since = DateTime.UtcNow;
        var old = Touch(@"UserData\Studio\scene\old.png");
        File.SetLastWriteTimeUtc(old, since.AddHours(-1));
        Touch(@"UserData\Studio\scene\new.png");
        Touch(@"UserData\chara\female\a.png");
        Touch(@"UserData\cap\shot.jpg");
        Touch(@"UserData\cap\notes.txt");

        var output = SessionOutput.Collect(_root, since);

        Assert.Equal((1, 1, 1, 0, 3), (output.Scenes, output.Characters, output.Screenshots, output.Outfits, output.Total));
        Assert.DoesNotContain(old, output.Newest);
    }

    [Fact]
    public void TheLogSummaryCountsErrorsBySourceOnceEach()
    {
        string[] log =
        [
            "[Info   :   BepInEx] Loading [Foo 1.0]",
            "[Error  :   Foo] NullReferenceException: boom",
            "  at Foo.Update ()",
            "[Error  :   Foo] NullReferenceException: boom",
            "[Warning:   Bar] slow",
            "[Fatal  :Unity Log] Crash!",
        ];

        var summary = LogSummary.Parse(log);

        Assert.Equal((1, 2, 1), (summary.Fatals, summary.Errors, summary.Warnings));
        Assert.Equal(("Foo", 2), summary.TopSources[0]);
        Assert.Equal(2, summary.Issues.Count);
        Assert.Equal("at Foo.Update ()", summary.Issues[0].Detail);
        Assert.True(summary.HasProblems);
    }

    // ------------------------------------------------------------ LauncherEN

    [Fact]
    public void KkmanTxtPointsAtTheKKManagerFolder()
    {
        Touch(@"BepInEx\LauncherEN\kkman.txt", "﻿Tools\\KKManager\r\n");
        var exe = Touch(@"Tools\KKManager\KKManager.exe");

        Assert.Equal(exe, LauncherCustomization.KKManagerFromConfig(_root));
    }

    [Fact]
    public void AKkmanTxtPointingNowhereIsIgnored()
    {
        Touch(@"BepInEx\LauncherEN\kkman.txt", @"Tools\Gone");
        Assert.Null(LauncherCustomization.KKManagerFromConfig(_root));
    }

    // ------------------------------------------------------------ health check

    [Fact]
    public void AMissingFolderIsTheOnlyFinding()
    {
        var install = new GameInstallation { Folder = Path.Combine(_root, "gone"), Game = ModGame.Koikatsu };
        var finding = Assert.Single(HealthCheck.Run(install, GameInstallProbe.Probe(install.Folder, install.Game)));
        Assert.Equal((HealthIssue.FolderMissing, HealthSeverity.Error), (finding.Issue, finding.Severity));
    }

    [Fact]
    public void LowDiskSpaceAndNoBepInExAreReported()
    {
        Touch("Koikatu.exe");
        var install = new GameInstallation { Folder = _root, Game = ModGame.Koikatsu };

        var findings = HealthCheck.Run(install, GameInstallProbe.Probe(_root, ModGame.Koikatsu), plugins: [], freeBytes: _ => 100L * 1024 * 1024);

        Assert.Contains(findings, f => f is { Issue: HealthIssue.LowDiskSpace, Severity: HealthSeverity.Error });
        Assert.Contains(findings, f => f.Issue == HealthIssue.NoBepInEx);
        Assert.DoesNotContain(findings, f => f.Issue == HealthIssue.ExeMissing);
    }
}
