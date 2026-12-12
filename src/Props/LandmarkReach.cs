using Kiln;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>1.5.1 (player report 12-11): the game's landmark pieces whose model reaches far from the point the object
/// stands on. An area edit takes an object by that point (the cell its position is in), so a copy of the top of an Elixir
/// Well's entry tower showed the crescent crown but left it out: the crown's point is 43 m below it, near the well's floor.
/// Shaper can't read a model's size from Kiln yet, so this table holds the few the game
/// ships, measured from their models (kfc model, 12-11), in metres at size 1, for an upright object: the height the model
/// spans above its point, and the farthest it reaches sideways in any turn. A copy counts the ones that reach into the
/// area from a point outside it, and says so.</summary>
internal static class LandmarkReach
{
    /// <summary>The model's span above the object's point (<paramref name="Low"/> to <paramref name="High"/>) and its
    /// reach sideways (<paramref name="Radius"/>), metres at size 1.</summary>
    internal readonly record struct Span(double Low, double High, double Radius);

    // Template name prefix -> span (models: Elixir_Well_Prop fcb4642c…, the desert statues 01 and 03, the ancient statue 01;
    // the rest of the landmark list stays within a few metres of its point).
    private static readonly (string Prefix, Span Span)[] Table =
    [
        ("Elixir_Well_Prop", new(43.4, 61.8, 11.9)),
        ("Desert_Deco_Statue_01", new(1.0, 29.4, 9.3)),
        ("Desert_Deco_Statue_03", new(2.4, 27.5, 9.3)),
        ("Ancients_Deco_Statue_01", new(0.0, 11.1, 2.9)),
    ];

    private static readonly double MaxHigh = Table.Max(t => t.Span.High);
    private static readonly double MaxRadius = Table.Max(t => t.Span.Radius);

    /// <summary>The span of a template on the table, or null.</summary>
    public static Span? Of(string templateName)
    {
        foreach (var (prefix, span) in Table)
            if (templateName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return span;
        return null;
    }

    /// <summary>The box to look for objects in so that every table entry reaching into <paramref name="bounds"/> is found:
    /// the bounds, wider by the largest reach and deeper by the largest height (a model only reaches up from its point), at
    /// size 1: a piece the game made bigger can reach farther than this looks.</summary>
    public static CellBox SearchBox(CellBox bounds, double cellSize)
    {
        int side = (int)Math.Ceiling(MaxRadius / cellSize), down = (int)Math.Ceiling(MaxHigh / cellSize);
        return new CellBox(bounds.X - side, bounds.Y - down, bounds.Z - side, bounds.SizeX + 2 * side, bounds.SizeY + down, bounds.SizeZ + 2 * side);
    }

    /// <summary>The most cells a round or outlined selection is scanned for one the model reaches; past it the piece counts
    /// (the note is only a hint, and a tick never scans more than this for one piece).</summary>
    private const int ScanLimit = 200_000;

    /// <summary>Whether the object is on the table and its model reaches into <paramref name="selection"/> (the caller
    /// knows its point is outside it). A box is reached by its bounds; a sphere, cylinder, outline or curve fills only part of
    /// its bounds, so the model has to reach a cell that is really selected.</summary>
    public static bool ReachesInto(PlacedProp prop, ISelection selection, IShaperWorld world)
    {
        if (Of(prop.TemplateName) is not { } span) return false;
        double size = Math.Max(Math.Abs(prop.Scale.X), Math.Max(Math.Abs(prop.Scale.Y), Math.Abs(prop.Scale.Z)));
        if (!(size > 0) || !double.IsFinite(size)) size = 1;
        var p = prop.Position;
        var lo = world.CellOf(new WorldPosition(p.X - span.Radius * size, p.Y + span.Low * size, p.Z - span.Radius * size));
        var hi = world.CellOf(new WorldPosition(p.X + span.Radius * size, p.Y + span.High * size, p.Z + span.Radius * size));
        // The cells both the model's box and the selection's bounds hold (half-open on the high side).
        var bounds = selection.Bounds;
        var end = bounds.End;
        int x0 = Math.Max(lo.X, bounds.X), y0 = Math.Max(lo.Y, bounds.Y), z0 = Math.Max(lo.Z, bounds.Z);
        int x1 = (int)Math.Min((long)hi.X + 1, end.X), y1 = (int)Math.Min((long)hi.Y + 1, end.Y), z1 = (int)Math.Min((long)hi.Z + 1, end.Z);
        if (x0 >= x1 || y0 >= y1 || z0 >= z1) return false;
        if (selection.Shape == SelectionShape.Cuboid) return true;
        int scanned = 0;
        for (int z = z0; z < z1; z++)
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                    if (selection.Contains(new CellPos(x, y, z)) || ++scanned >= ScanLimit) return true;
        return false;
    }
}
