using System.Text.Json;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class ModUpdateInstallerTests : IDisposable
{
    private const string ModGuid = "com.example.nami";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scg-installer", Guid.NewGuid().ToString("N"));

    public ModUpdateInstallerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static InstalledArtifact Installed(string path)
        => new(ArtifactKind.Zipmod, ModGame.Koikatsu, path, Path.GetFileName(path), ModGuid, "1.0", "Nami");

    private static RemoteArtifact Remote(string url, string fileName, string version = "1.2")
        => new("s", ArtifactKind.Zipmod, ModGame.Koikatsu, ModGuid, version, "Nami", fileName,
            new RemoteLocation(url), null, [ModGame.Koikatsu]);

    private static ModUpdateInstaller Installer(byte[] body, out FakeHttpHandler handler)
    {
        handler = new FakeHttpHandler(_ => TestHttp.Whole(body));
        return new ModUpdateInstaller(new HttpClient(handler), 50L * 1024 * 1024);
    }

    [Fact]
    public async Task InstallsZipmodUnderItsNewNameAndBacksUpTheOldOne()
    {
        var oldPath = Path.Combine(_root, "mods", "[00974] Nami v1.0.zipmod");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        var oldBytes = TestArchives.Zipmod(ModGuid, "1.0", "Nami", "Koikatsu");
        await File.WriteAllBytesAsync(oldPath, oldBytes);
        var logPath = Path.Combine(_root, "logs", "mod-updates.jsonl");
        var backup = Path.Combine(_root, "backup");

        var installer = Installer(TestArchives.Zipmod(ModGuid, "1.2", "Nami", "Koikatsu"), out _);
        var outcome = await installer.InstallAsync(
            new ModUpdateCandidate(Installed(oldPath), Remote("https://example.test/new.zipmod", "[00974] Nami v1.2.zipmod")),
            backup, logPath, null, CancellationToken.None);

        Assert.True(outcome.Succeeded, outcome.Error);
        Assert.False(File.Exists(oldPath));
        Assert.True(File.Exists(outcome.InstalledPath));
        Assert.EndsWith("[00974] Nami v1.2.zipmod", outcome.InstalledPath);
        Assert.True(File.Exists(outcome.BackupPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(oldPath)!, "*.sgtmp"));

        var line = Assert.Single(await File.ReadAllLinesAsync(logPath));
        using var json = JsonDocument.Parse(line);
        Assert.True(json.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.Equal("1.2", json.RootElement.GetProperty("to").GetString());
    }

    [Fact]
    public async Task RejectsADownloadThatDoesNotMatchTheExpectedVersion()
    {
        var oldPath = Path.Combine(_root, "mods", "Nami v1.0.zipmod");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        await File.WriteAllBytesAsync(oldPath, TestArchives.Zipmod(ModGuid, "1.0", "Nami", "Koikatsu"));

        var installer = Installer(TestArchives.Zipmod(ModGuid, "2.0", "Nami", "Koikatsu"), out _);
        var outcome = await installer.InstallAsync(
            new ModUpdateCandidate(Installed(oldPath), Remote("https://example.test/new.zipmod", "Nami v9.0.zipmod", "9.0")),
            Path.Combine(_root, "backup"), Path.Combine(_root, "log.jsonl"), null, CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.True(File.Exists(oldPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(oldPath)!, "*.sgtmp"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(oldPath)!, "*.tmp"));
    }

    [Fact]
    public async Task RestoresTheOldFileWhenTheFinalMoveFails()
    {
        var oldPath = Path.Combine(_root, "mods", "Nami v1.0.zipmod");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        var oldBytes = TestArchives.Zipmod(ModGuid, "1.0", "Nami", "Koikatsu");
        await File.WriteAllBytesAsync(oldPath, oldBytes);
        // A directory at the new name makes the final move fail after the old file has been backed up.
        Directory.CreateDirectory(Path.Combine(_root, "mods", "Nami v1.2.zipmod"));

        var installer = Installer(TestArchives.Zipmod(ModGuid, "1.2", "Nami", "Koikatsu"), out _);
        var outcome = await installer.InstallAsync(
            new ModUpdateCandidate(Installed(oldPath), Remote("https://example.test/new.zipmod", "Nami v1.2.zipmod")),
            Path.Combine(_root, "backup"), Path.Combine(_root, "log.jsonl"), null, CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.True(File.Exists(oldPath));
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(oldPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(oldPath)!, "*.sgtmp"));
    }

    [Fact]
    public async Task CancellationLeavesTheOldFileAndNoTemporaryFiles()
    {
        var oldPath = Path.Combine(_root, "mods", "Nami v1.0.zipmod");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        await File.WriteAllBytesAsync(oldPath, TestArchives.Zipmod(ModGuid, "1.0", "Nami", "Koikatsu"));
        var body = TestArchives.Zipmod(ModGuid, "1.2", "Nami", "Koikatsu");
        var big = new byte[2 * 1024 * 1024];
        for (var i = 0; i < big.Length; i++) big[i] = body[i % body.Length];

        using var cts = new CancellationTokenSource();
        var installer = Installer(big, out _);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.InstallAsync(
            new ModUpdateCandidate(Installed(oldPath), Remote("https://example.test/new.zipmod", "Nami v1.2.zipmod")),
            Path.Combine(_root, "backup"), Path.Combine(_root, "log.jsonl"),
            new CancelOnFirstReport(cts), cts.Token));

        Assert.True(File.Exists(oldPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(oldPath)!, "*.sgtmp"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(oldPath)!, "*.tmp"));
    }

    private sealed class CancelOnFirstReport(CancellationTokenSource source) : IProgress<double>
    {
        public void Report(double value) => source.Cancel();
    }

    [Fact]
    public async Task BoundsTheDownloadWhenServerNeverAnswers()
    {
        var oldPath = Path.Combine(_root, "mods", "[00974] Nami v1.0.zipmod");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        var oldBytes = TestArchives.Zipmod(ModGuid, "1.0", "Nami", "Koikatsu");
        await File.WriteAllBytesAsync(oldPath, oldBytes);

        using var handler = new StallingHandler();
        var installer = new ModUpdateInstaller(new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }, 50L * 1024 * 1024, TimeSpan.FromMilliseconds(150));

        var started = DateTime.UtcNow;
        var outcome = await installer.InstallAsync(
            new ModUpdateCandidate(Installed(oldPath), Remote("https://example.test/new.zipmod", "[00974] Nami v1.2.zipmod")),
            Path.Combine(_root, "backup"), Path.Combine(_root, "log.jsonl"), null, CancellationToken.None);

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
        Assert.False(outcome.Succeeded);
        Assert.True(File.Exists(oldPath));
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(oldPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(oldPath)!, "*.sgtmp"));
    }
}
