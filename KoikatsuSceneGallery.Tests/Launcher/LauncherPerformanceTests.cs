using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery.Tests;

/// <summary>
/// Performance phase 1: the launcher's first frame (load state, layered refresh that
/// does not wait on the screenshot folder, no second read for the same visit), the
/// scene wall's viewport culling, and decode sizes for big pictures.
/// </summary>
public sealed class LauncherPerformanceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("launcher-perf").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Touch(string relative, byte[]? bytes = null)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes ?? []);
        return path;
    }

    private string CreateInstallFolder()
    {
        var folder = Path.Combine(_root, "KK");
        Directory.CreateDirectory(Path.Combine(folder, "BepInEx"));
        Directory.CreateDirectory(Path.Combine(folder, "UserData"));
        File.WriteAllText(Path.Combine(folder, "Koikatu.exe"), "");
        return folder;
    }

    /// <summary>The first 24 bytes of a PNG: signature and the IHDR width and height.</summary>
    private static byte[] PngHeader(int width, int height)
    {
        var bytes = new byte[33];
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R'];
        signature.CopyTo(bytes, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    // ------------------------------------------------------------ first frame and layers

    [Fact]
    public async Task TheServiceSaysWhenItsInstallsAreRead()
    {
        var folder = CreateInstallFolder();
        using var service = new LauncherService(new LauncherStateStore(Path.Combine(_root, "launcher.json")), new NullLogger());
        var loadedWhenChanged = new List<bool>();
        service.Changed += () => loadedWhenChanged.Add(service.IsLoaded);

        Assert.False(service.IsLoaded);
        await service.LoadAsync(folder, null);

        Assert.True(service.IsLoaded);
        // The first change already finds the installs read: the page never sees "loaded, empty".
        Assert.True(loadedWhenChanged[0]);
        Assert.NotNull(service.Active);
    }

    [Fact]
    public async Task ListingScreenshotsDoesNotHoldUpTheCharacterOrTheFolders()
    {
        var folder = CreateInstallFolder();
        var chara = Touch(@"KK\BepInEx\LauncherEN\Chara.png", PngHeader(1200, 4000));
        var shot = Touch(@"KK\UserData\cap\shot.png", PngHeader(7680, 4320));
        using var gate = new ManualResetEventSlim(false);
        var listed = 0;
        using var service = new LauncherService(
            new LauncherStateStore(Path.Combine(_root, "launcher.json")),
            new NullLogger(),
            listScreenshots: (gameFolder, ct) =>
            {
                Interlocked.Increment(ref listed);
                gate.Wait(TimeSpan.FromSeconds(10), ct);
                return LauncherCustomization.ListScreenshots(gameFolder, ct);
            });
        await service.LoadAsync(folder, null);
        await service.UpdateInstallAsync(service.Active!.Id, install => install with { BackgroundMode = LauncherBackgroundMode.RandomScreenshot });
        using var vm = new LauncherViewModel(service, new NullLogger(), _ => 0);

        var charaShown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var foldersShown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LauncherViewModel.CharaImagePath)) charaShown.TrySetResult();
            if (e.PropertyName == nameof(LauncherViewModel.ActiveFolders)) foldersShown.TrySetResult();
        };

        var refresh = vm.RefreshActiveAsync([]);
        await Task.WhenAll(charaShown.Task, foldersShown.Task).WaitAsync(TimeSpan.FromSeconds(10));

        // Character and folders are in while the screenshot folder is still being listed.
        Assert.Equal(chara, vm.CharaImagePath);
        Assert.Equal(new ImagePixelSize(1200, 4000), vm.CharaImagePixelSize);
        Assert.NotEmpty(vm.ActiveFolders);
        Assert.False(refresh.IsCompleted);
        Assert.Null(vm.BackgroundImagePath);

        gate.Set();
        await refresh.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(shot, vm.BackgroundImagePath);
        Assert.Equal(new ImagePixelSize(7680, 4320), vm.BackgroundImagePixelSize);
        Assert.Equal(1, listed);

        // The same visit asks again (the load's change, the page's arrival): nothing is read again.
        await vm.RefreshActiveAsync([]);
        Assert.Equal(1, listed);

        // A new visit deals again.
        vm.ResetVisitCache();
        await vm.RefreshActiveAsync([]);
        Assert.Equal(2, listed);
    }

    [Fact]
    public async Task TheWallAndThePictureModesNeverListScreenshots()
    {
        var folder = CreateInstallFolder();
        Touch(@"KK\UserData\cap\shot.png", PngHeader(100, 100));
        var listed = 0;
        using var service = new LauncherService(
            new LauncherStateStore(Path.Combine(_root, "launcher.json")),
            new NullLogger(),
            listScreenshots: (gameFolder, ct) => { Interlocked.Increment(ref listed); return LauncherCustomization.ListScreenshots(gameFolder, ct); });
        await service.LoadAsync(folder, null);
        using var vm = new LauncherViewModel(service, new NullLogger(), _ => 0);

        await vm.RefreshActiveAsync([]);
        await service.UpdateInstallAsync(service.Active!.Id, install => install with
        {
            BackgroundMode = LauncherBackgroundMode.RandomScreenshot,
            SceneWall = true,
        });
        await vm.RefreshActiveAsync([Touch("scene.png")]);

        Assert.Equal(0, listed);
        Assert.Single(vm.SceneWallPaths);
    }

    // ------------------------------------------------------------ scene wall culling

    private static readonly SceneWallGeometry Flat = new(100, 50, 10, 0);

    [Fact]
    public void WithoutATiltTheVisibleTilesAreExactlyThoseOverlappingTheView()
    {
        const double width = 1000, height = 600;
        var visible = SceneWallLayout.VisibleTiles(width, height, Flat).Select(t => (t.Row, t.Column)).ToHashSet();

        var expected = new HashSet<(int, int)>();
        for (var row = -30; row <= 30; row++)
        {
            for (var column = -30; column <= 30; column++)
            {
                var tile = SceneWallLayout.Tile(row, column, Flat);
                if (tile.X < width / 2 && tile.X + Flat.TileWidth > -width / 2
                    && tile.Y < height / 2 && tile.Y + Flat.TileHeight > -height / 2)
                    expected.Add((row, column));
            }
        }
        Assert.Equal(expected.Order(), visible.Order());
    }

    [Theory]
    [InlineData(1920, 1080, -8)]
    [InlineData(3840, 2160, -8)]
    [InlineData(800, 1400, 25)]
    public void TiltedEveryPointOfTheViewOnATileIsOnAVisibleTile(double width, double height, double tilt)
    {
        var geometry = SceneWallGeometry.Launcher with { TiltDegrees = tilt };
        var visible = SceneWallLayout.VisibleTiles(width, height, geometry).Select(t => (t.Row, t.Column)).ToHashSet();
        var angle = tilt * Math.PI / 180;
        var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));

        // Points across the view, taken into wall space: the tile under each must be built.
        for (var sx = -width / 2 + 1; sx < width / 2; sx += 37)
        {
            for (var sy = -height / 2 + 1; sy < height / 2; sy += 29)
            {
                var wx = sx * cos + sy * sin;
                var wy = -sx * sin + sy * cos;
                var row = (int)Math.Floor((wy + geometry.TileHeight / 2) / geometry.StepY);
                var shift = (row & 1) == 0 ? 0 : geometry.StepX / 2;
                var column = (int)Math.Floor((wx - shift + geometry.TileWidth / 2) / geometry.StepX);
                var tile = SceneWallLayout.Tile(row, column, geometry);
                var onTile = wx >= tile.X && wx < tile.X + geometry.TileWidth && wy >= tile.Y && wy < tile.Y + geometry.TileHeight;
                if (onTile) Assert.Contains((row, column), visible);
            }
        }
    }

    [Fact]
    public void TheWallBuildsFarFewerTilesThanTheOldDiagonalSquareAndStartsInTheMiddle()
    {
        var geometry = SceneWallGeometry.Launcher;
        var visible = SceneWallLayout.VisibleTiles(1920, 1080, geometry);

        // The old wall: a square as large as the diagonal plus two tiles, all of it built.
        var side = Math.Sqrt(1920.0 * 1920 + 1080.0 * 1080) + geometry.TileWidth * 2;
        var old = ((int)Math.Ceiling(side / geometry.StepX) + 1) * (int)Math.Ceiling(side / geometry.StepY);
        Assert.InRange(visible.Count, 1, old * 2 / 3);

        Assert.Equal((0, 0), (visible[0].Row, visible[0].Column));
        Assert.Equal(visible, SceneWallLayout.VisibleTiles(1920, 1080, geometry));
    }

    [Fact]
    public void ATileShowsTheSameCardWhateverTheWindowSize()
    {
        Assert.Equal(-1, SceneWallLayout.CardIndex(0, 0, 0));
        foreach (var (row, column) in new[] { (0, 0), (-3, 5), (7, -11), (-20, -20) })
        {
            var index = SceneWallLayout.CardIndex(row, column, 13);
            Assert.InRange(index, 0, 12);
            Assert.Equal(index, SceneWallLayout.CardIndex(row, column, 13));
        }
        // Neighbours along a row differ.
        Assert.NotEqual(SceneWallLayout.CardIndex(2, 0, 13), SceneWallLayout.CardIndex(2, 1, 13));
    }

    [Fact]
    public void AnEmptyViewHasNoTiles()
    {
        Assert.Empty(SceneWallLayout.VisibleTiles(0, 1080, SceneWallGeometry.Launcher));
        Assert.Empty(SceneWallLayout.VisibleTiles(1920, -1, SceneWallGeometry.Launcher));
    }

    // ------------------------------------------------------------ decode sizes

    [Fact]
    public void AnEightKScreenshotIsDecodedOnlyAsLargeAsItCoversTheScreen()
    {
        var width = LauncherImageSizing.CoverDecodeWidth(new ImagePixelSize(7680, 4320), 3840, 2160);
        Assert.Equal((int)Math.Ceiling(7680 * (3840 * LauncherImageSizing.BackgroundOverscan / 7680)), width);

        // A tall, narrow picture must still cover the height.
        var tall = LauncherImageSizing.CoverDecodeWidth(new ImagePixelSize(4000, 8000), 1920, 1080)!.Value;
        Assert.True(tall * 2 >= 1080 * LauncherImageSizing.BackgroundOverscan);
        Assert.True(tall >= 1920 * LauncherImageSizing.BackgroundOverscan - 1);

        // Already small enough, or its size unknown: decoded as it is.
        Assert.Null(LauncherImageSizing.CoverDecodeWidth(new ImagePixelSize(1920, 1080), 1920, 1080));
        Assert.Null(LauncherImageSizing.CoverDecodeWidth(null, 1920, 1080));
    }

    [Fact]
    public void ATallCharacterIsDecodedNoTallerThanTheScreen()
    {
        Assert.Equal(2160, LauncherImageSizing.FitDecodeHeight(new ImagePixelSize(2000, 6000), 2160));
        Assert.Null(LauncherImageSizing.FitDecodeHeight(new ImagePixelSize(800, 1000), 2160));
        Assert.Equal(1440, LauncherImageSizing.FitDecodeHeight(null, 1440));
    }

    [Fact]
    public void PictureSizesAreReadFromTheHeaderAlone()
    {
        Assert.Equal(new ImagePixelSize(1920, 1080), LauncherImageSizing.ReadPixelSize(Touch("a.png", PngHeader(1920, 1080))));

        byte[] jpeg =
        [
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0,
            0xFF, 0xC2, 0x00, 0x11, 0x08, 0x10, 0xE0, 0x1E, 0x00, 0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01,
        ];
        Assert.Equal(new ImagePixelSize(7680, 4320), LauncherImageSizing.ReadPixelSize(Touch("b.jpg", jpeg)));

        var bmp = new byte[30];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), 640);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), -480);
        Assert.Equal(new ImagePixelSize(640, 480), LauncherImageSizing.ReadPixelSize(Touch("c.bmp", bmp)));

        var webp = new byte[30];
        "RIFF"u8.CopyTo(webp);
        "WEBPVP8X"u8.CopyTo(webp.AsSpan(8));
        webp[24] = 0x7F; webp[25] = 0x07; // width - 1 = 1919
        webp[27] = 0x37; webp[28] = 0x04; // height - 1 = 1079
        Assert.Equal(new ImagePixelSize(1920, 1080), LauncherImageSizing.ReadPixelSize(Touch("d.webp", webp)));

        Assert.Null(LauncherImageSizing.ReadPixelSize(Touch("e.txt", "not a picture at all, no"u8.ToArray())));
        Assert.Null(LauncherImageSizing.ReadPixelSize(Path.Combine(_root, "missing.png")));
    }

    private sealed class NullLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? path = null) { }
    }
}
