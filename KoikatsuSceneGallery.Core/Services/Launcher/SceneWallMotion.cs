namespace KoikatsuSceneGallery.Services;

/// <summary>
/// The scene wall's look, per install (user request 2026-12-03): how far apart its
/// three depth layers sit, how much they drift, and how dark the wall is. Each runs
/// from 0 to 1; all three at 0 is the flat, still wall it has always been.
/// </summary>
public sealed record SceneWallTuning
{
    /// <summary>How far apart the three layers sit: 0 one flat wall, 1 the back layer much smaller and darker.</summary>
    public double Depth { get; init; }
    /// <summary>How much the layers drift (the slow float, and how far they follow the pointer).</summary>
    public double Motion { get; init; }
    /// <summary>How dark the wall is under the launcher's buttons and logo.</summary>
    public double Dim { get; init; } = 0.45;

    public SceneWallTuning Clamped() => this with
    {
        Depth = Math.Clamp(Depth, 0, 1),
        Motion = Math.Clamp(Motion, 0, 1),
        Dim = Math.Clamp(Dim, 0, 1),
    };
}

/// <summary>The wall's one-click looks (user request: three presets, then fine tuning).</summary>
public enum SceneWallPreset
{
    /// <summary>One flat, still wall.</summary>
    Classic,
    /// <summary>Three layers apart in depth that float slowly, like a PS2 menu backdrop.</summary>
    DepthPulse,
    /// <summary>Layers far apart that drift more and follow the pointer more.</summary>
    Immersive,
}

/// <summary>Where one depth layer is on a frame: scale about the view's centre, offset, opacity.</summary>
public readonly record struct SceneWallLayerPose(double Scale, double OffsetX, double OffsetY, double Opacity);

/// <summary>
/// The scene wall's depth and motion, as numbers: which layer a tile is on, where
/// each layer is at a moment, and the entrance's progress. Pure .NET so it is unit
/// tested; the launcher page and the settings' preview both draw from it.
/// </summary>
public static class SceneWallMotion
{
    /// <summary>The wall's layers, back to front.</summary>
    public const int LayerCount = 3;

    /// <summary>How long the entrance's spotlight takes to open and the layers to settle.</summary>
    public static readonly TimeSpan EntranceDuration = TimeSpan.FromMilliseconds(600);

    /// <summary>One slow float takes this long: slow enough to sit behind the buttons.</summary>
    public const double FloatPeriodSeconds = 9;

    public static SceneWallTuning Preset(SceneWallPreset preset) => preset switch
    {
        SceneWallPreset.DepthPulse => new SceneWallTuning { Depth = 0.55, Motion = 0.45, Dim = 0.45 },
        SceneWallPreset.Immersive => new SceneWallTuning { Depth = 1, Motion = 1, Dim = 0.35 },
        _ => new SceneWallTuning { Depth = 0, Motion = 0, Dim = 0.45 },
    };

    /// <summary>The preset <paramref name="tuning"/> is, or null once it was tuned away from all of them.</summary>
    public static SceneWallPreset? MatchPreset(SceneWallTuning tuning)
    {
        foreach (var preset in Enum.GetValues<SceneWallPreset>())
        {
            var p = Preset(preset);
            if (Near(p.Depth, tuning.Depth) && Near(p.Motion, tuning.Motion) && Near(p.Dim, tuning.Dim)) return preset;
        }
        return null;

        static bool Near(double a, double b) => Math.Abs(a - b) < 0.005;
    }

    /// <summary>
    /// The layer a tile is on, fixed by its place so a resize never moves a tile to
    /// another layer; spread so neighbours rarely share one (0 back, 2 front).
    /// </summary>
    public static int Layer(int row, int column)
    {
        // Along a row the layers take turns; the next row starts two along, so a tile
        // and the ones above and below it (bricks, half a tile over) differ as well.
        var mixed = (long)row * 2 + column;
        var layer = mixed % LayerCount;
        return (int)(layer < 0 ? layer + LayerCount : layer);
    }

    /// <summary>A layer's scale at rest: the front one full size, the back one smallest.</summary>
    public static double LayerScale(int layer, double depth)
    {
        var behind = LayerCount - 1 - Math.Clamp(layer, 0, LayerCount - 1);
        return 1 - Math.Clamp(depth, 0, 1) * 0.14 * behind;
    }

    /// <summary>
    /// Where <paramref name="layer"/> is <paramref name="seconds"/> into the visit,
    /// with the pointer at <paramref name="pointerX"/>, <paramref name="pointerY"/>
    /// (-1 to 1, 0 at rest) and the entrance <paramref name="entrance"/> of the way in
    /// (0 to 1). Farther layers drift less and follow the pointer less, which is what
    /// makes them read as farther away.
    /// </summary>
    public static SceneWallLayerPose Pose(
        int layer, SceneWallTuning tuning, double seconds, double pointerX, double pointerY, double entrance)
    {
        tuning = tuning.Clamped();
        layer = Math.Clamp(layer, 0, LayerCount - 1);
        var nearness = (layer + 1) / (double)LayerCount;
        var behind = LayerCount - 1 - layer;

        var phase = 2 * Math.PI * seconds / FloatPeriodSeconds + layer * 2.1;
        var drift = tuning.Motion * 14 * nearness;
        var follow = tuning.Motion * 18 * nearness;
        var offsetX = Math.Sin(phase) * drift + pointerX * follow;
        var offsetY = Math.Cos(phase * 0.8) * drift * 0.6 + pointerY * follow * 0.6;
        var breathe = 1 + tuning.Motion * 0.012 * Math.Sin(phase * 0.5);

        var settle = EaseOut(Math.Clamp(entrance, 0, 1));
        // The entrance: the layers come in from a little larger and converge on their places.
        var arrive = 1 + (1 - settle) * (0.06 + 0.03 * behind);
        var scale = LayerScale(layer, tuning.Depth) * breathe * arrive;
        var opacity = (1 - tuning.Depth * 0.22 * behind) * settle;
        return new SceneWallLayerPose(scale, offsetX * settle, offsetY * settle, Math.Clamp(opacity, 0, 1));
    }

    /// <summary>The entrance's progress after <paramref name="elapsed"/>, 0 to 1.</summary>
    public static double EntranceProgress(TimeSpan elapsed)
        => Math.Clamp(elapsed.TotalMilliseconds / EntranceDuration.TotalMilliseconds, 0, 1);

    /// <summary>Whether the wall needs a frame every display refresh after its entrance.</summary>
    public static bool Moves(SceneWallTuning tuning) => tuning.Clamped().Motion > 0;

    /// <summary>
    /// How much bigger a layer's view must be to cover the window once it is scaled
    /// down: its tiles are picked for the window divided by its scale, plus the drift.
    /// </summary>
    public static double CoverageScale(int layer, SceneWallTuning tuning)
    {
        var scale = Math.Max(0.2, LayerScale(layer, tuning.Clamped().Depth));
        return 1 / scale;
    }

    private static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);
}
