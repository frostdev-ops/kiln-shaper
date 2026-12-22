using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

/// <summary>What Raise, Lower and Level area are sent with: the marked area's footprint, made taller than it was marked. The server
/// changes only cells inside the area, so a flat area would raise nothing above itself, and ground that runs over or under it would
/// stay. Pure, for the host tests.</summary>
internal static class AreaReach
{
    /// <summary>The least and the most cells they reach above and below the marked area.</summary>
    public const int Least = 8, Most = 64;

    /// <summary>The tools that reach.</summary>
    public static bool Reaches(string operation) => operation is "raise" or "lower" or "flatten";

    /// <summary><paramref name="area"/> for <paramref name="operation"/>. A box, a cylinder and an outline keep their footprint; a ball
    /// and an oval become an upright cylinder over the same ground; a curve stays as it is (its cells follow its points).</summary>
    /// <param name="cells">How many cells the ground moves (Raise, Lower).</param>
    /// <param name="level">The height Level goes to.</param>
    /// <param name="most">The most cells the player's group may change at once (0: any): the reach shrinks to it, never the
    /// marked area.</param>
    /// <param name="follows">The server follows the ground from the marked heights (<see cref="ServerCan.FollowsGround"/>). One that
    /// doesn't would fill every hollow and cut every rock in a taller area, so it gets only the cells the change itself needs.</param>
    public static SelectionWire Of(string operation, SelectionWire area, int cells, int level, long most, bool follows = true)
    {
        if (area.Shape == SelectionShape.Curve || !Reaches(operation)) return area;
        var b = area.Bounds;
        long low = b.Y, high = (long)b.Y + b.SizeY - 1;
        switch (operation)
        {
            case "raise": high += cells; break;
            case "lower": low -= cells; break;
            default: low = Math.Min(low, level); high = Math.Max(high, level); break;
        }
        long reach = follows ? Math.Clamp(Math.Max(b.SizeX, b.SizeZ) / 2, Least, Most) : 0, column = Math.Max(1, (long)b.SizeX * b.SizeZ);
        if (most > 0) reach = Math.Clamp((most / column - (high - low + 1)) / 2, 0, reach);
        if (most > 0 && column * (high - low + 1) > most) (low, high) = (b.Y, (long)b.Y + b.SizeY - 1); // no room even for the change: the server says so
        low -= reach; high += reach;
        if (low < int.MinValue / 2 || high > int.MaxValue / 2) return area;
        var tall = new Kiln.CellBox(b.X, (int)low, b.Z, b.SizeX, (int)(high - low + 1), b.SizeZ);
        return area with
        {
            Shape = area.Shape == SelectionShape.Ellipsoid ? SelectionShape.Cylinder : area.Shape, Bounds = tall,
            RadiusScale = area.Shape == SelectionShape.Ellipsoid ? 1 : area.RadiusScale,
        };
    }

    /// <summary>The height of the area's first corner after it changed: a new corner's own; when the player only made the area taller,
    /// moved or resized it, the old one (moved along).</summary>
    /// <param name="resized">The change was a grow, shrink or move of the area marked before.</param>
    public static int? FirstCorner(int? before, Kiln.CellBox? was, SelectionWire? now, int? corner, bool resized)
    {
        if (now is null) return null;
        if (resized && before is { } kept && was is { } old) return old.SizeY == now.Bounds.SizeY ? kept + (now.Bounds.Y - old.Y) : kept;
        if (now is { Shape: SelectionShape.Curve, Curve.Points: { Count: > 0 } points }) return points[0].Cell.Y;
        // an outline has no corners: its lowest point
        return corner ?? now.Bounds.Y;
    }
}
