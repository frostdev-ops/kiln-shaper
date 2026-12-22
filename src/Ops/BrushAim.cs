using System.Globalization;
using System.Numerics;
using Kiln;
using KilnShaper.Core.Ops;
using KilnShaper.Server;

namespace KilnShaper.Ops;

/// <summary>Where a brush dab lands (owner bug 12-04: past the game crosshair's 7-31 m reach a dab fell back to a point in
/// the air at the camera's distance). The client sends the view ray (<see cref="RayKey"/>, starting about at the character,
/// like the game's own trace). The server follows it to the first terrain or building voxel within <see cref="ReachMetres"/>
/// (Kiln.Queries' voxel ray) and centres the dab there: Add on the cell in front of the face it met, every other brush on the
/// cell it met. Flatten keeps the height of the first landing of a stroke (<see cref="StrokeKey"/>). Falloff and strength are
/// measured from that centre only. The crosshair's own ground cell (<c>at=</c>) is used only when the server can't cast.</summary>
public static class BrushAim
{
    /// <summary>How far a brush reaches along the view, in metres.</summary>
    public const double ReachMetres = 128;

    /// <summary>The view ray: <c>ray=x,y,z,dx,dy,dz</c> (world metres, then a direction).</summary>
    public const string RayKey = "ray";

    /// <summary>The press a dab belongs to (its repeats share it): a whole number other than 0.</summary>
    public const string StrokeKey = "stroke";

    /// <summary>A brush release, sent after its final dab's reply: closes that stroke's undo entry without shaping.</summary>
    public const string EndKey = "stroke.end";

    /// <summary>Cells to move a landed dab up (or down, negative): Q and the wheel.</summary>
    public const string LiftKey = "lift";

    /// <summary>The largest lift either way.</summary>
    public const int MaxLift = 256;

    /// <summary>The answer when the ray meets nothing within reach.</summary>
    public static string NothingHit => NothingHitIn(ShaperLocale.English);

    /// <summary><see cref="NothingHit"/> in <paramref name="language"/> (the player's).</summary>
    public static string NothingHitIn(string? language) => ShaperLocale.In(language, "ops.brush.nothing_hit");

    /// <summary>Result data of a brush dab or preview: the centre cell it landed on, "x,y,z" in whole cells (not metres; the
    /// cell's middle in metres is <c>ShaperGrid.CenterOf</c>), lift included.</summary>
    public const string LandedKey = "landed";

    /// <summary>Result data of a brush dab or preview: the brush's radius in cells (metres = radius × the grid's cell size),
    /// measured from the middle of the <see cref="LandedKey"/> cell.</summary>
    public const string RadiusKey = "radius";

    /// <summary>Result data of a brush preview: which way the ground or wall it lands on faces, over the brush's size, "x,y,z"
    /// (length 1). Left out when the server can't tell, and by a server before 1.8.1.</summary>
    public const string FacingKey = "facing";

    /// <summary>"x,y,z,dx,dy,dz" with a millimetre and a 1e-5 direction.</summary>
    public static string FormatRay(WorldPosition origin, Vector3 direction) => string.Create(CultureInfo.InvariantCulture,
        $"{origin.X:0.###},{origin.Y:0.###},{origin.Z:0.###},{direction.X:0.#####},{direction.Y:0.#####},{direction.Z:0.#####}");

    /// <summary>Reads a ray: six finite numbers and a direction with a length (returned as a unit vector).</summary>
    public static bool TryParseRay(string? text, out WorldPosition origin, out Vector3 direction)
    {
        origin = default;
        direction = default;
        if (text is null) return false;
        var parts = text.Split(',');
        if (parts.Length != 6) return false;
        var v = new double[6];
        for (int i = 0; i < 6; i++)
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !double.IsFinite(v[i]) ||
                Math.Abs(v[i]) > 1e7)
                return false;
        var d = new Vector3((float)v[3], (float)v[4], (float)v[5]);
        if (!(d.LengthSquared() > 1e-8f) || !float.IsFinite(d.LengthSquared())) return false;
        origin = new WorldPosition(v[0], v[1], v[2]);
        direction = Vector3.Normalize(d);
        return true;
    }

    /// <summary>The cell a ray from <paramref name="origin"/> entered at <paramref name="hit"/>, and the cell in front of the
    /// face it came through (the last of the cell's entry planes it crossed).</summary>
    public static (CellPos Solid, CellPos Outside) Landing(IShaperWorld world, WorldPosition origin, Vector3 direction, WorldPosition hit)
    {
        double size = world.CellSize, e = size * 0.01;
        var solid = world.CellOf(new WorldPosition(hit.X + direction.X * e, hit.Y + direction.Y * e, hit.Z + direction.Z * e));
        var low = world.CornerOf(solid);
        double[] o = [origin.X, origin.Y, origin.Z], d = [direction.X, direction.Y, direction.Z], lo = [low.X, low.Y, low.Z];
        int axis = Math.Abs(d[1]) >= Math.Abs(d[0]) && Math.Abs(d[1]) >= Math.Abs(d[2]) ? 1 : Math.Abs(d[0]) >= Math.Abs(d[2]) ? 0 : 2;
        double last = double.NegativeInfinity;
        for (int i = 0; i < 3; i++)
        {
            if (Math.Abs(d[i]) < 1e-9) continue;
            double t = ((d[i] > 0 ? lo[i] : lo[i] + size) - o[i]) / d[i];
            if (t > last) { last = t; axis = i; }
        }
        int back = d[axis] > 0 ? -1 : 1;
        var outside = axis switch
        {
            0 => new CellPos(solid.X + back, solid.Y, solid.Z),
            1 => new CellPos(solid.X, solid.Y + back, solid.Z),
            _ => new CellPos(solid.X, solid.Y, solid.Z + back),
        };
        return (solid, outside);
    }

    /// <summary>The brush's centre: Add builds on the cell in front of the face; dig, smooth, paint, replace and flatten work
    /// on the cell they met.</summary>
    public static CellPos Centre(BrushKind kind, CellPos solid, CellPos outside) => kind == BrushKind.Add ? outside : solid;
}
