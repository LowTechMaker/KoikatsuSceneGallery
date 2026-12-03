using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KoikatsuSceneGallery.Pages;

/// <summary>
/// The appearance profile's live preview (<see cref="LauncherMiniStage"/>) and the
/// scene wall's look: three one-click presets and the depth, drift and dim sliders
/// (user request 2026-12-03). The preview follows the tab, the background, the wall's
/// look and the character as they change; the paths it shows are read off the UI
/// thread (<see cref="LauncherService.ResolveVisualPathsAsync"/>), and a newer change
/// cancels an older read.
/// </summary>
public sealed partial class SettingsPage
{
    /// <summary>At most this many of the library's cached scene thumbnails go on the preview's wall.</summary>
    private const int PreviewWallCards = 60;
    private static readonly TimeSpan WallTuningSaveDelay = TimeSpan.FromMilliseconds(300);

    private CancellationTokenSource? _previewCts;
    /// <summary>One screenshot per install and folder, so the preview does not change picture on every edit.</summary>
    private readonly Dictionary<string, string?> _previewScreenshots = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string> _previewWallThumbnails = [];
    private int _previewWallCardCount = -1;
    private DispatcherQueueTimer? _wallTuningTimer;
    /// <summary>A slider's look not saved yet; the sliders are not reset under the user's hand while it is pending.</summary>
    private SceneWallTuning? _pendingWallTuning;

    private static readonly SceneWallPreset[] WallPresets = [SceneWallPreset.Classic, SceneWallPreset.DepthPulse, SceneWallPreset.Immersive];

    // ------------------------------------------------------------ the wall's look

    private void ShowWallTuning(SceneWallTuning tuning)
    {
        // Never under a drag: the saved value is a step behind the slider.
        if (_pendingWallTuning is not null) return;
        tuning = tuning.Clamped();
        LauncherWallDepthSlider.Value = Math.Round(tuning.Depth * 100);
        LauncherWallMotionSlider.Value = Math.Round(tuning.Motion * 100);
        LauncherWallDimSlider.Value = Math.Round(tuning.Dim * 100);
        var preset = SceneWallMotion.MatchPreset(tuning);
        LauncherWallPresetPicker.SelectedIndex = preset is { } match ? Array.IndexOf(WallPresets, match) : -1;
    }

    private SceneWallTuning SliderTuning() => new SceneWallTuning
    {
        Depth = LauncherWallDepthSlider.Value / 100,
        Motion = LauncherWallMotionSlider.Value / 100,
        Dim = LauncherWallDimSlider.Value / 100,
    }.Clamped();

    private void LauncherWallPresetPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingLauncher) return;
        var index = LauncherWallPresetPicker.SelectedIndex;
        if (index < 0 || index >= WallPresets.Length) return;
        var tuning = SceneWallMotion.Preset(WallPresets[index]);
        CancelPendingWallTuning();
        _fillingLauncher = true;
        try { ShowWallTuning(tuning); }
        finally { _fillingLauncher = false; }
        LauncherPreview.PreviewTuning(tuning);
        LauncherPreview.ReplayEntrance();
        ChangeAppearance("Settings.LauncherWallPreset", install => install with { WallTuning = tuning });
    }

    /// <summary>A slider moved: the preview follows at once, the save waits for the drag to settle.</summary>
    private void LauncherWallTuning_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_fillingLauncher || _launcherSettings is null) return;
        var tuning = SliderTuning();
        _pendingWallTuning = tuning;
        LauncherPreview.PreviewTuning(tuning);
        var preset = SceneWallMotion.MatchPreset(tuning);
        _fillingLauncher = true;
        try { LauncherWallPresetPicker.SelectedIndex = preset is { } match ? Array.IndexOf(WallPresets, match) : -1; }
        finally { _fillingLauncher = false; }

        if (_wallTuningTimer is null)
        {
            _wallTuningTimer = DispatcherQueue.CreateTimer();
            _wallTuningTimer.IsRepeating = false;
            _wallTuningTimer.Interval = WallTuningSaveDelay;
            _wallTuningTimer.Tick += (_, _) => SavePendingWallTuning();
        }
        _wallTuningTimer.Stop();
        _wallTuningTimer.Start();
    }

    private void SavePendingWallTuning()
    {
        if (_pendingWallTuning is not { } tuning) return;
        _pendingWallTuning = null;
        ChangeAppearance("Settings.LauncherWallTuning", install => install with { WallTuning = tuning });
    }

    private void CancelPendingWallTuning()
    {
        _wallTuningTimer?.Stop();
        _pendingWallTuning = null;
    }

    // ------------------------------------------------------------ the preview

    /// <summary>
    /// Shows <paramref name="install"/>'s launcher in the preview: what needs no disk
    /// at once, the character and the picture once they are read. The wall's cards are
    /// the library's thumbnails already cached; nothing is generated for the preview.
    /// </summary>
    private void UpdateLauncherPreview(GameInstallation install)
    {
        if (_launcherSettings is not { } launcher) return;
        LauncherPreview.PictureSource ??= PreviewWallPicture;

        var previous = Interlocked.Exchange(ref _previewCts, new CancellationTokenSource());
        previous?.Cancel();
        previous?.Dispose();
        var ct = _previewCts!.Token;
        var logger = App.Services.GetRequiredService<IAppLogger>();
        UpdateLauncherPreviewAsync(launcher, install, ct).Observe(logger, "Settings.LauncherPreview");
    }

    private async Task UpdateLauncherPreviewAsync(LauncherService launcher, GameInstallation install, CancellationToken ct)
    {
        var wall = LauncherCustomization.UsesSceneWall(install);
        var tuning = _pendingWallTuning ?? install.WallTuning;
        try
        {
            var visuals = await launcher.ResolveVisualPathsAsync(install, ct);
            string? background = visuals.CustomBackgroundPath;
            if (!wall && install.BackgroundMode == LauncherBackgroundMode.RandomScreenshot)
            {
                var folder = LauncherCustomization.ResolveScreenshotFolder(install);
                var key = $"{install.Id}|{folder}";
                if (!_previewScreenshots.TryGetValue(key, out var shot))
                {
                    var shots = await launcher.ListScreenshotsAsync(install, ct);
                    shot = shots.Count > 0 ? shots[Random.Shared.Next(shots.Count)] : null;
                    _previewScreenshots[key] = shot;
                }
                background = shot ?? background;
            }
            if (ct.IsCancellationRequested || _appearanceId != install.Id) return;
            LauncherPreview.Show(new LauncherMiniStageState(
                install.Id,
                wall,
                wall ? null : background,
                wall ? PreviewWallThumbnails() : [],
                tuning,
                visuals.CharaImagePath));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>The library's scene cards that already have a thumbnail; the same list while the count holds.</summary>
    private IReadOnlyList<string> PreviewWallThumbnails()
    {
        var gallery = App.Services.GetRequiredService<GalleryViewModel>();
        if (gallery.Cards.Count == _previewWallCardCount && _previewWallThumbnails.Count > 0) return _previewWallThumbnails;
        _previewWallCardCount = gallery.Cards.Count;
        _previewWallThumbnails = [.. gallery.Cards
            .Select(card => card.ThumbnailPath)
            .OfType<string>()
            .Take(PreviewWallCards)];
        return _previewWallThumbnails;
    }

    private static Microsoft.UI.Xaml.Media.ImageSource? PreviewWallPicture(string thumbnail, int decodeWidth)
        => App.Services.GetRequiredService<ThumbnailBitmapCache>()
            .GetOrCreate(thumbnail, decodeWidth, DecodePixelType.Logical, "Settings.LauncherPreviewWall");

    /// <summary>Leaving the page: no read, timer or frame hook outlives it; a slider change still pending is saved.</summary>
    private void StopLauncherPreview()
    {
        var previous = Interlocked.Exchange(ref _previewCts, null);
        previous?.Cancel();
        previous?.Dispose();
        _wallTuningTimer?.Stop();
        SavePendingWallTuning();
        LauncherPreview?.Stop();
    }
}
