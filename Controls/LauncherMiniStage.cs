using System.Numerics;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KoikatsuSceneGallery.Controls;

/// <summary>What the launcher would show for one install, as the settings' preview draws it.</summary>
/// <param name="Key">The install the preview is of: a new one plays the wall's entrance again.</param>
/// <param name="Wall">The scene wall, on the plain background.</param>
/// <param name="BackgroundPath">The picture or screenshot behind the launcher; null for the gradient (or the plain colour under the wall).</param>
/// <param name="WallThumbnails">Scene card thumbnails for the wall; empty shows its placeholders.</param>
/// <param name="CharaPath">The character, or null for none.</param>
public sealed record LauncherMiniStageState(
    string Key,
    bool Wall,
    string? BackgroundPath,
    IReadOnlyList<string> WallThumbnails,
    SceneWallTuning Tuning,
    string? CharaPath);

/// <summary>
/// A small, live copy of the launcher's backdrop for the settings (user request
/// 2026-12-03: a what-you-see-is-what-you-get preview under the install tabs): the
/// picture or the scene wall with its three depth layers, its float and entrance
/// (the same <see cref="SceneWallMotion"/> the launcher page uses), the dim and the
/// character. The wall moves on <see cref="CompositionTarget.Rendering"/>, hooked
/// only while it is loaded, laid out and has something to move, and unhooked on
/// <see cref="FrameworkElement.Unloaded"/>, when it is hidden (its size drops to 0) or
/// on <see cref="Stop"/>.
/// </summary>
public sealed class LauncherMiniStage : UserControl
{
    /// <summary>The launcher width the preview stands for: its tiles are the launcher's at this scale.</summary>
    private const double ReferenceWidth = 1600;
    private const double DriftMargin = 80;

    private static readonly SceneWallGeometry FullGeometry = SceneWallGeometry.Launcher;

    private readonly Border _gradient;
    private readonly Border _plain;
    private readonly Image _background = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _wallHost = new() { Visibility = Visibility.Collapsed };
    private readonly Canvas _wall = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly Canvas[] _layers = new Canvas[SceneWallMotion.LayerCount];
    private readonly CompositeTransform[] _layerTransforms = new CompositeTransform[SceneWallMotion.LayerCount];
    private readonly Border _dim = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
    private readonly Border _spotlight = new() { Opacity = 0, IsHitTestVisible = false };
    private readonly RadialGradientBrush _spotlightBrush;
    private readonly Image _chara = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };

    private LauncherMiniStageState? _state;
    private string? _shownBackground;
    private string? _shownChara;
    private bool _hooked;
    private bool _entranceRunning;
    private TimeSpan? _entranceStart;
    private double _entrance = 1;
    private TimeSpan? _clockStart;
    private Vector2 _pointerTarget;
    private Vector2 _pointerNow;
    private TimeSpan? _lastFrame;

    public LauncherMiniStage()
    {
        // The launcher is always dark; so is its preview.
        RequestedTheme = ElementTheme.Dark;
        IsTabStop = false;

        _gradient = new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x2B, 0x22, 0x40) },
                    new GradientStop { Offset = 1, Color = Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x0F, 0x1A, 0x2E) },
                },
            },
        };
        // SolidBackgroundFillColorBase in the dark theme, which the launcher's plain
        // backdrop resolves to. Looked up in code a theme brush follows the app's
        // theme, not this control's, so the colour is given as is.
        _plain = new Border
        {
            Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x20, 0x20, 0x20)),
        };

        for (var layer = 0; layer < SceneWallMotion.LayerCount; layer++)
        {
            var transform = new CompositeTransform();
            _layerTransforms[layer] = transform;
            _layers[layer] = new Canvas { RenderTransform = transform };
            _wall.Children.Add(_layers[layer]);
        }
        _wall.RenderTransform = new RotateTransform { Angle = FullGeometry.TiltDegrees };
        _spotlightBrush = new RadialGradientBrush
        {
            Center = new Windows.Foundation.Point(0.5, 0.5),
            GradientOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RadiusX = 0.3,
            RadiusY = 0.3,
            GradientStops =
            {
                new GradientStop { Offset = 0, Color = Microsoft.UI.ColorHelper.FromArgb(0x00, 0, 0, 0) },
                new GradientStop { Offset = 0.55, Color = Microsoft.UI.ColorHelper.FromArgb(0x66, 0, 0, 0) },
                new GradientStop { Offset = 1, Color = Microsoft.UI.ColorHelper.FromArgb(0xF2, 0, 0, 0) },
            },
        };
        _spotlight.Background = _spotlightBrush;
        _wallHost.Children.Add(_wall);
        _wallHost.Children.Add(_dim);
        _wallHost.Children.Add(_spotlight);

        // Darker at the top and the bottom, as on the launcher.
        var shade = new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Microsoft.UI.ColorHelper.FromArgb(0x80, 0, 0, 0) },
                    new GradientStop { Offset = 0.12, Color = Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0) },
                    new GradientStop { Offset = 0.6, Color = Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0) },
                    new GradientStop { Offset = 1, Color = Microsoft.UI.ColorHelper.FromArgb(0xA0, 0, 0, 0) },
                },
            },
        };

        var stage = new Grid();
        stage.Children.Add(_gradient);
        stage.Children.Add(_plain);
        stage.Children.Add(_background);
        stage.Children.Add(_wallHost);
        stage.Children.Add(shade);
        stage.Children.Add(_chara);
        Content = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            Child = stage,
        };

        SizeChanged += (_, _) => { Relayout(); UpdateHook(); };
        Loaded += (_, _) => { Relayout(); UpdateHook(); };
        Unloaded += (_, _) => Unhook();
        PointerMoved += OnPointerMoved;
        PointerExited += (_, _) => _pointerTarget = Vector2.Zero;
    }

    /// <summary>Gives a scene card thumbnail at a decode width; the page passes the app's shared bitmap cache.</summary>
    public Func<string, int, ImageSource?>? PictureSource { get; set; }

    /// <summary>Shows <paramref name="state"/>; a different install, or the wall coming on, plays the entrance again.</summary>
    public void Show(LauncherMiniStageState state)
    {
        var previous = _state;
        _state = state;

        _plain.Visibility = state.Wall ? Visibility.Visible : Visibility.Collapsed;
        _gradient.Visibility = state.Wall ? Visibility.Collapsed : Visibility.Visible;
        SetBackground(state.Wall ? null : state.BackgroundPath);
        SetChara(state.CharaPath);

        _wallHost.Visibility = state.Wall ? Visibility.Visible : Visibility.Collapsed;
        _dim.Opacity = state.Tuning.Clamped().Dim;
        var wallChanged = previous is null || previous.Key != state.Key || previous.Wall != state.Wall
            || !ReferenceEquals(previous.WallThumbnails, state.WallThumbnails)
            || previous.Tuning.Depth != state.Tuning.Depth;
        if (wallChanged) Relayout();
        if (state.Wall && (previous is null || previous.Key != state.Key || !previous.Wall)) ReplayEntrance();
        ApplyPoses(null);
        UpdateHook();
    }

    /// <summary>The wall's look while a slider moves, before it is saved.</summary>
    public void PreviewTuning(SceneWallTuning tuning)
    {
        if (_state is null) return;
        Show(_state with { Tuning = tuning });
    }

    /// <summary>Plays the wall's entrance again (a style was picked).</summary>
    public void ReplayEntrance()
    {
        _entranceStart = null;
        _entranceRunning = CardMotion.AnimationsEnabled;
        _entrance = _entranceRunning ? 0 : 1;
        _clockStart = null;
        ApplyPoses(null);
        UpdateHook();
    }

    /// <summary>Leaving the page: the frame hook goes, whatever else is still true.</summary>
    public void Stop() => Unhook();

    private void SetBackground(string? path)
    {
        if (path == _shownBackground) return;
        _shownBackground = path;
        _background.Source = Picture(path, decodeWidth: 720, decodeHeight: 0);
    }

    private void SetChara(string? path)
    {
        if (path == _shownChara) return;
        _shownChara = path;
        _chara.Source = Picture(path, decodeWidth: 0, decodeHeight: 480);
        _chara.Visibility = _chara.Source is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static BitmapImage? Picture(string? path, int decodeWidth, int decodeHeight)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            var picture = new BitmapImage { DecodePixelType = DecodePixelType.Physical };
            if (decodeWidth > 0) picture.DecodePixelWidth = decodeWidth;
            if (decodeHeight > 0) picture.DecodePixelHeight = decodeHeight;
            picture.UriSource = new Uri(path);
            return picture;
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The character's height and place, and the wall's tiles, for the preview's size.</summary>
    private void Relayout()
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        _chara.Height = height * 0.94;
        _chara.Margin = new Thickness(0, 0, Math.Max(width * 0.1, 260 * width / ReferenceWidth), 0);

        foreach (var layer in _layers) layer.Children.Clear();
        if (_state is not { Wall: true } state) return;

        var scale = width / ReferenceWidth;
        var geometry = new SceneWallGeometry(FullGeometry.TileWidth * scale, FullGeometry.TileHeight * scale, FullGeometry.Gap * scale, FullGeometry.TiltDegrees);
        _wall.Margin = new Thickness(width / 2, height / 2, 0, 0);
        var decode = (int)Math.Ceiling(geometry.TileWidth * 2);
        var placeholder = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        var tuning = state.Tuning.Clamped();
        for (var layer = 0; layer < SceneWallMotion.LayerCount; layer++)
        {
            var coverage = SceneWallMotion.CoverageScale(layer, tuning);
            var reach = DriftMargin * scale * coverage;
            foreach (var tile in SceneWallLayout.VisibleTiles(width * coverage + reach, height * coverage + reach, geometry))
            {
                if (SceneWallMotion.Layer(tile.Row, tile.Column) != layer) continue;
                var index = SceneWallLayout.CardIndex(tile.Row, tile.Column, state.WallThumbnails.Count);
                var frame = new Border
                {
                    Width = geometry.TileWidth,
                    Height = geometry.TileHeight,
                    CornerRadius = new CornerRadius(Math.Max(1, 6 * scale)),
                    Background = placeholder,
                    Child = index >= 0 && PictureSource is { } source
                        ? new Image { Stretch = Stretch.UniformToFill, Source = source(state.WallThumbnails[index], decode) }
                        : null,
                };
                Canvas.SetLeft(frame, tile.X);
                Canvas.SetTop(frame, tile.Y);
                _layers[layer].Children.Add(frame);
            }
        }
        ApplyPoses(null);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var point = e.GetCurrentPoint(this).Position;
        _pointerTarget = new Vector2((float)(point.X / ActualWidth * 2 - 1), (float)(point.Y / ActualHeight * 2 - 1));
    }

    private SceneWallTuning EffectiveTuning
    {
        get
        {
            var tuning = (_state?.Tuning ?? new SceneWallTuning()).Clamped();
            return CardMotion.AnimationsEnabled ? tuning : tuning with { Motion = 0 };
        }
    }

    private bool NeedsFrames =>
        IsLoaded && ActualWidth > 0 && _state is { Wall: true }
        && (_entranceRunning || SceneWallMotion.Moves(EffectiveTuning));

    private void UpdateHook()
    {
        if (NeedsFrames == _hooked) return;
        if (_hooked) Unhook();
        else
        {
            _hooked = true;
            _lastFrame = null;
            CompositionTarget.Rendering += OnFrame;
        }
    }

    private void Unhook()
    {
        if (!_hooked) return;
        _hooked = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        if (!NeedsFrames)
        {
            Unhook();
            return;
        }
        var now = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
        var dt = _lastFrame is { } last ? Math.Clamp((now - last).TotalSeconds, 0, 0.05) : 1.0 / 60;
        _lastFrame = now;
        // The pointer eases in, as on the launcher, frame-rate independent.
        _pointerNow += (_pointerTarget - _pointerNow) * (float)(1 - Math.Exp(-dt / 0.12));
        ApplyPoses(now);
    }

    private void ApplyPoses(TimeSpan? now)
    {
        if (_state is not { Wall: true }) return;
        var tuning = EffectiveTuning;
        if (!_entranceRunning)
        {
            _entrance = 1;
        }
        else if (now is { } frame)
        {
            _entranceStart ??= frame;
            _entrance = SceneWallMotion.EntranceProgress(frame - _entranceStart.Value);
            if (_entrance >= 1) _entranceRunning = false;
        }

        var seconds = 0.0;
        if (now is { } time && SceneWallMotion.Moves(tuning))
        {
            _clockStart ??= time;
            seconds = (time - _clockStart.Value).TotalSeconds;
        }

        // Offsets are the launcher's, in its pixels: scaled down with the tiles.
        var scale = ActualWidth > 0 ? ActualWidth / ReferenceWidth : 0.25;
        for (var layer = 0; layer < SceneWallMotion.LayerCount; layer++)
        {
            var pose = SceneWallMotion.Pose(layer, tuning, seconds, _pointerNow.X, _pointerNow.Y, _entrance);
            var transform = _layerTransforms[layer];
            transform.ScaleX = pose.Scale;
            transform.ScaleY = pose.Scale;
            transform.TranslateX = pose.OffsetX * scale;
            transform.TranslateY = pose.OffsetY * scale;
            _layers[layer].Opacity = pose.Opacity;
        }
        _spotlight.Opacity = 1 - _entrance;
        _spotlightBrush.RadiusX = 0.3 + 0.9 * _entrance;
        _spotlightBrush.RadiusY = 0.3 + 0.9 * _entrance;
    }
}
