using Kiln;

namespace KilnShaper.PlanView;

/// <summary>Client settings for Kiln Shaper's optional overhead Plan View (<c>kiln-shaper-plan-view-client.json</c>).
/// Stored independently from shared client settings so camera feel and optional edge-pan controls stay self-contained.</summary>
public sealed class PlanViewSettings
{
    /// <summary>Config suffix registered with <see cref="Config.Register{T}(ConfigKind, string?)"/>.</summary>
    public const string ConfigName = "plan-view";

    /// <summary>The settings file's key for <see cref="EdgePanEnabled"/> (the bar's button writes it).</summary>
    internal const string EdgePanKey = "edgePanEnabled";

    /// <summary>Pan the overhead camera when the pointer approaches an unobstructed viewport edge. Off by default.</summary>
    [Comment("Pan the overhead camera when the cursor nears an unobstructed edge of the game picture. Off by default.")]
    public bool EdgePanEnabled { get; set; }

    /// <summary>Edge-pan activation band width at UI scale 1, in pixels.</summary>
    [Comment("Width of the screen-edge pan strip in pixels at UI scale 1."), Range(8, 120)]
    public int EdgePanMarginPixels { get; set; } = 28;

    /// <summary>Base horizontal speed for edge panning at reference distance (24 m), in metres per second.</summary>
    [Comment("Base speed of edge panning in metres per second (scales smoothly with zoom height)."), Range(4, 120)]
    public double EdgePanSpeed { get; set; } = 24.0;

    /// <summary>Base horizontal speed for keyboard panning at reference distance (24 m), in metres per second.</summary>
    [Comment("Base speed of keyboard panning in metres per second (scales smoothly with zoom height)."), Range(4, 120)]
    public double PanSpeed { get; set; } = 28.0;

    /// <summary>Camera yaw turn speed when holding the Turn Left or Turn Right keys, in degrees per second.</summary>
    [Comment("Camera turn speed in degrees per second while holding Turn Left or Turn Right."), Range(15, 270)]
    public double TurnSpeedDegrees { get; set; } = 90.0;

    /// <summary>Starting camera distance from the focal point when entering Plan View without a sized selection.</summary>
    [Comment("Default camera distance from the focal point in metres."), Range(6, 240)]
    public double DefaultDistance { get; set; } = 32.0;

    /// <summary>Closest zoom distance from the focal point, in metres.</summary>
    [Comment("Closest camera zoom distance in metres."), Range(3, 64)]
    public double MinDistance { get; set; } = 6.0;

    /// <summary>Farthest zoom distance from the focal point, in metres (never expands server reach or chunk streaming).</summary>
    [Comment("Farthest camera zoom distance in metres. Zooming out never expands server build reach or terrain loading."), Range(24, 300)]
    public double MaxDistance { get; set; } = 240.0;

    /// <summary>Downward pitch angle of the overhead camera, in degrees below horizontal (35 to 85).</summary>
    [Comment("Downward viewing angle in degrees below horizontal (higher is closer to straight top-down)."), Range(35, 85)]
    public double PitchDegrees { get; set; } = 68.0;

    /// <summary>Vertical field of view of the overhead camera, in degrees (30 to 90).</summary>
    [Comment("Vertical field of view of the overhead camera in degrees."), Range(30, 90)]
    public float FieldOfViewDegrees { get; set; } = 60.0f;

    /// <summary>Show the overhead Plan View header bar and exit/center controls.</summary>
    [Comment("Show the Plan View banner and exit controls while Plan View is active.")]
    public bool ShowHud { get; set; } = true;

    /// <summary>Returns a validated copy with finite, ordered values.</summary>
    public PlanViewSettings Normalized()
    {
        double min = double.IsFinite(MinDistance) ? Math.Clamp(MinDistance, 3, 64) : 6;
        double max = double.IsFinite(MaxDistance) ? Math.Clamp(MaxDistance, Math.Max(min + 2, 24), 300) : 240;
        double def = double.IsFinite(DefaultDistance) ? Math.Clamp(DefaultDistance, min, max) : Math.Clamp(32, min, max);
        return new PlanViewSettings
        {
            EdgePanEnabled = EdgePanEnabled,
            EdgePanMarginPixels = Math.Clamp(EdgePanMarginPixels, 8, 120),
            EdgePanSpeed = double.IsFinite(EdgePanSpeed) ? Math.Clamp(EdgePanSpeed, 4, 120) : 24,
            PanSpeed = double.IsFinite(PanSpeed) ? Math.Clamp(PanSpeed, 4, 120) : 28,
            TurnSpeedDegrees = double.IsFinite(TurnSpeedDegrees) ? Math.Clamp(TurnSpeedDegrees, 15, 270) : 90,
            DefaultDistance = def,
            MinDistance = min,
            MaxDistance = max,
            PitchDegrees = double.IsFinite(PitchDegrees) ? Math.Clamp(PitchDegrees, 35, 85) : 68,
            FieldOfViewDegrees = float.IsFinite(FieldOfViewDegrees) ? Math.Clamp(FieldOfViewDegrees, 30f, 90f) : 60f,
            ShowHud = ShowHud,
        };
    }
}
