using System.Globalization;
using System.Text;
using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Selections;

/// <summary>The shape the player chose for new areas (the Area job's tiles, <c>//sel &lt;shape&gt;</c>). Box, Sphere, Ellipsoid
/// and Cylinder come from the two corner clicks; Outline is drawn point by point (<see cref="PolygonOperation"/>); Curve is
/// curve mode (s7-curve). The selection on the wire knows only <see cref="SelectionShape"/>, where a sphere is an ellipsoid
/// in an odd cube (<see cref="AreaShapes.SphereOf"/>).</summary>
public enum AreaForm : byte
{
    /// <summary>The box between the two corners.</summary>
    Box = 0,
    /// <summary>A true sphere: corner 1 is its centre, corner 2 a point on its edge (<see cref="AreaShapes.Radius"/>).</summary>
    Sphere = 1,
    /// <summary>The ellipsoid that fills the box between the two corners.</summary>
    Ellipsoid = 2,
    /// <summary>The upright (elliptical) cylinder that fills the box between the two corners.</summary>
    Cylinder = 3,
    /// <summary>An outline drawn point by point, as tall as its points reach.</summary>
    Outline = 4,
    /// <summary>Curve mode (s7-curve).</summary>
    Curve = 5,
}

/// <summary>The rules that turn corners and outline points into selections, and the shape words players type. Pure: the server's
/// operations, the client's ghost and the panel's guide all use them.</summary>
public static class AreaShapes
{
    /// <summary>The shape a typed word names, or null ("ball" is a sphere, "oval" an ellipsoid, "poly" an outline).</summary>
    public static AreaForm? Parse(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "box" or "cuboid" or "cube" => AreaForm.Box,
        "sphere" or "ball" => AreaForm.Sphere,
        "ellipsoid" or "oval" or "egg" => AreaForm.Ellipsoid,
        "cyl" or "cylinder" or "column" => AreaForm.Cylinder,
        "outline" or "poly" or "polygon" => AreaForm.Outline,
        "curve" or "curves" or "path" => AreaForm.Curve,
        _ => null,
    };

    /// <summary>The word <c>sel</c> takes for a shape (what the panel's tiles send).</summary>
    public static string Word(AreaForm shape) => shape switch
    {
        AreaForm.Sphere => "sphere",
        AreaForm.Ellipsoid => "ellipsoid",
        AreaForm.Cylinder => "cylinder",
        AreaForm.Outline => "outline",
        AreaForm.Curve => "curve",
        _ => "box",
    };

    /// <summary>The wire shape a chosen shape makes.</summary>
    public static SelectionShape SelectionOf(AreaForm shape) => shape switch
    {
        AreaForm.Sphere or AreaForm.Ellipsoid => SelectionShape.Ellipsoid,
        AreaForm.Cylinder => SelectionShape.Cylinder,
        AreaForm.Outline => SelectionShape.PolygonPrism,
        AreaForm.Curve => SelectionShape.Curve,
        _ => SelectionShape.Cuboid,
    };

    /// <summary>The chosen shape for a wire shape (an ellipsoid stays an ellipsoid: a sphere is chosen by name).</summary>
    public static AreaForm Of(SelectionShape shape) => shape switch
    {
        SelectionShape.Ellipsoid => AreaForm.Ellipsoid,
        SelectionShape.Cylinder => AreaForm.Cylinder,
        SelectionShape.PolygonPrism => AreaForm.Outline,
        SelectionShape.Curve => AreaForm.Curve,
        _ => AreaForm.Box,
    };

    /// <summary>Whether the two corner clicks make this shape (box, sphere, ellipsoid, cylinder).</summary>
    public static bool FromCorners(AreaForm shape) => shape is AreaForm.Box or AreaForm.Sphere or AreaForm.Ellipsoid or AreaForm.Cylinder;

    // ---- the sphere's rule ----

    /// <summary>The sphere's radius rule: the straight-line distance, in cells, from the centre cell's centre to the edge cell's
    /// centre. Every cell whose centre is that close to the centre is in the sphere, so the clicked edge cell always is. Same
    /// cell: radius 0, the one cell.</summary>
    public static double Radius(CellPos centre, CellPos edge)
    {
        double dx = (double)edge.X - centre.X, dy = (double)edge.Y - centre.Y, dz = (double)edge.Z - centre.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>The sphere of <paramref name="radius"/> cells around <paramref name="centre"/> on the wire: an ellipsoid in the
    /// odd cube 2 × ⌈r⌉ + 1 wide, its radius scale r / ⌈r⌉ (core's <c>Selection.Sphere</c>).</summary>
    /// <exception cref="OverflowException">It reaches past the edge of the world.</exception>
    public static SelectionWire SphereWire(CellPos centre, double radius)
    {
        if (!double.IsFinite(radius) || radius < 0 || radius > int.MaxValue / 2 - 1) throw new OverflowException();
        int extent = (int)Math.Ceiling(radius);
        int side = checked(extent * 2 + 1);
        var box = new CellBox(checked(centre.X - extent), checked(centre.Y - extent), checked(centre.Z - extent), side, side, side);
        // Its far corner must be a cell too.
        _ = checked(box.X + side);
        _ = checked(box.Y + side);
        _ = checked(box.Z + side);
        return new SelectionWire(SelectionShape.Ellipsoid, box, extent == 0 ? 1 : radius / extent, []);
    }

    /// <summary>A wire that is a true sphere: its centre cell and radius in cells; null for any other shape. A sphere is an
    /// ellipsoid whose box is an odd cube.</summary>
    public static (CellPos Centre, double Radius)? SphereOf(SelectionWire? wire)
    {
        if (wire is not { Shape: SelectionShape.Ellipsoid, Bounds: var b } || b.SizeX != b.SizeY || b.SizeY != b.SizeZ || b.SizeX % 2 != 1) return null;
        int extent = b.SizeX / 2;
        double scale = double.IsFinite(wire.RadiusScale) && wire.RadiusScale > 0 ? wire.RadiusScale : 1;
        return (new CellPos(b.X + extent, b.Y + extent, b.Z + extent), extent * scale);
    }

    /// <summary>The largest sphere that fits in a box, around its middle cell, with a whole radius (so its two corners make it
    /// again): what <c>sel sphere</c> turns a held area into. Its centre and a cell on its edge (east of the centre).</summary>
    public static (CellPos Centre, CellPos Edge) SphereIn(CellBox box)
    {
        int r = (Math.Min(box.SizeX, Math.Min(box.SizeY, box.SizeZ)) - 1) / 2;
        var centre = new CellPos(box.X + (box.SizeX - 1) / 2, box.Y + (box.SizeY - 1) / 2, box.Z + (box.SizeZ - 1) / 2);
        return (centre, new CellPos(centre.X + r, centre.Y, centre.Z));
    }

    // ---- far clicks ----

    /// <summary>How far from the rest of an area, in metres, a click still goes on with it; one farther away starts a new area. The game
    /// keeps the world up to about 256 m around a player loaded, so an area twice that wide can't be changed in one go from anywhere,
    /// and a corner that far off is one from before the player travelled. Only for clicks: what is typed goes any distance.</summary>
    public const double FarMetres = 512;

    /// <summary>Answer data (1): the click started a new outline or curve because the last one was too far away. The clicks that draw
    /// are answered without a message; this one says it.</summary>
    public const string StartsOverKey = "startsOver";

    /// <summary>Whether a click at <paramref name="cell"/> is too far from <paramref name="other"/> to go on with its area. The server and the
    /// ghost both ask this.</summary>
    public static bool TooFar(CellPos cell, CellPos other, double cellSize) => Radius(cell, other) * cellSize > FarMetres;

    /// <summary>Whether a click at <paramref name="cell"/> is too far from every one of the points drawn so far (false with none).</summary>
    public static bool TooFar(CellPos cell, IReadOnlyList<CellPos> points, double cellSize)
    {
        for (int i = 0; i < points.Count; i++)
            if (!TooFar(cell, points[i], cellSize)) return false;
        return points.Count > 0;
    }

    // ---- corners ----

    /// <summary>The selection two corners make for <paramref name="shape"/>: a box, the sphere around <paramref name="a"/>
    /// through <paramref name="b"/>, or the ellipsoid or cylinder filling the box between them. Outline and curve aren't made
    /// from corners: the box.</summary>
    /// <exception cref="OverflowException">It reaches past the edge of the world.</exception>
    public static SelectionWire CornerWire(AreaForm shape, CellPos a, CellPos b) => shape switch
    {
        AreaForm.Sphere => SphereWire(a, Radius(a, b)),
        AreaForm.Ellipsoid => new SelectionWire(SelectionShape.Ellipsoid, BoxMath.Between(a, b), 1, []),
        AreaForm.Cylinder => new SelectionWire(SelectionShape.Cylinder, BoxMath.Between(a, b), 1, []),
        _ => new SelectionWire(SelectionShape.Cuboid, BoxMath.Between(a, b), 1, []),
    };

    /// <summary>Whether a shape holds no cells at all. Core's ovals and columns pass through the extreme cell centres of their
    /// box, so one 2 cells across with another even side misses every cell (2 × 2, 2 × 4, ...). A box or a sphere always holds
    /// one.</summary>
    public static bool HoldsNoCells(SelectionWire wire)
    {
        // The cell nearest the middle along a side, in the shape's units (0 in the middle, 1 at the outer cell's centre).
        static double Least(int size) => size <= 1 || size % 2 == 1 ? 0 : 1.0 / (size - 1);
        var b = wire.Bounds;
        double x = Least(b.SizeX), y = Least(b.SizeY), z = Least(b.SizeZ);
        double scale = double.IsFinite(wire.RadiusScale) && wire.RadiusScale > 0 ? wire.RadiusScale : 1;
        return wire.Shape switch
        {
            SelectionShape.Ellipsoid => x * x + y * y + z * z > scale * scale + 1e-12,
            SelectionShape.Cylinder => x * x + z * z > 1 + 1e-12,
            _ => false,
        };
    }

    /// <summary>Where the sphere's edge corner goes when a new centre is set while both corners are there: it moves along, so
    /// the sphere keeps its radius (left click moves a sphere, right click sizes it).</summary>
    public static CellPos? EdgeAfterNewCentre(CellPos? oldCentre, CellPos? edge, CellPos newCentre)
    {
        if (oldCentre is not { } c || edge is not { } e) return edge;
        try
        {
            return new CellPos(checked(e.X + (newCentre.X - c.X)), checked(e.Y + (newCentre.Y - c.Y)), checked(e.Z + (newCentre.Z - c.Z)));
        }
        catch (OverflowException) { return edge; }
    }

    // ---- outlines ----

    /// <summary>The fewest points an outline takes.</summary>
    public const int MinOutlinePoints = 3;

    /// <summary>The most points one outline takes (they travel back to the client in one argument).</summary>
    public const int MaxOutlinePoints = 64;

    /// <summary>The outline through <paramref name="points"/> on the wire: their x/z corners, as tall as the points reach (from the
    /// lowest point's cell to the highest's, both included), with <paramref name="below"/> more cells under it and
    /// <paramref name="above"/> more on top (negative: fewer; never under one cell tall). Null with fewer than
    /// <see cref="MinOutlinePoints"/>.</summary>
    /// <exception cref="OverflowException">It reaches past the edge of the world.</exception>
    public static SelectionWire? OutlineWire(IReadOnlyList<CellPos> points, int below = 0, int above = 0)
    {
        if (points.Count < MinOutlinePoints) return null;
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        var corners = new (int X, int Z)[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
            minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
            corners[i] = (p.X, p.Z);
        }
        long low = (long)minY - below, high = Math.Max(low, (long)maxY + above);
        var box = new CellBox(minX, checked((int)low), minZ, checked(maxX - minX + 1), checked((int)(high - low + 1)), checked(maxZ - minZ + 1));
        _ = checked(box.Y + box.SizeY);
        return new SelectionWire(SelectionShape.PolygonPrism, box, 1, corners);
    }

    /// <summary>Outline points as one argument: <c>x,y,z;x,y,z;…</c>.</summary>
    public static string FormatPoints(IReadOnlyList<CellPos> points)
    {
        var sb = new StringBuilder();
        foreach (var p in points)
        {
            if (sb.Length > 0) sb.Append(';');
            sb.Append(ShaperArgs.FormatCell(p));
        }
        return sb.ToString();
    }

    /// <summary>Reads <see cref="FormatPoints"/>; false when a part is not a cell or there are too many.</summary>
    public static bool TryParsePoints(string? text, out CellPos[] points)
    {
        points = [];
        if (string.IsNullOrWhiteSpace(text)) return true;
        var list = new List<CellPos>();
        foreach (var item in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!ShaperArgs.TryParseCell(item, out var c) || list.Count >= MaxOutlinePoints) return false;
            list.Add(c);
        }
        points = [.. list];
        return true;
    }

    // ---- words ----

    /// <summary>A chosen shape as a word inside a sentence, in <paramref name="language"/> ("sphere").</summary>
    public static string WordIn(string? language, AreaForm shape) =>
        ShaperLocale.In(language, "ops.words.area." + Word(shape)); // text-keys: ops.words.area.*

    /// <summary>Metres for a radius in cells ("3"), for sentences.</summary>
    public static string Metres(double cells, double cellSize) => (cells * cellSize).ToString("0.#", CultureInfo.InvariantCulture);
}

/// <summary>The outline a player is drawing (kept for the session in <see cref="Server.PlayerShaperState.Extra"/>): its points in
/// order, and the selection revision it last made, so an outline moved, widened or replaced since is finished. Making it taller
/// or shorter keeps it open (<see cref="AfterHeight"/>).</summary>
/// <param name="Points">The points so far.</param>
/// <param name="Revision">The player's selection revision after this outline's last change.</param>
/// <param name="Below">Cells added under the lowest point (negative: taken off).</param>
/// <param name="Above">Cells added over the highest point (negative: taken off).</param>
public sealed record OutlineDraft(IReadOnlyList<CellPos> Points, uint Revision, int Below = 0, int Above = 0)
{
    /// <summary>The key in <see cref="Server.PlayerShaperState.Extra"/>.</summary>
    public const string Key = "area.outline";

    /// <summary>The outline the player is drawing now, or null: none, or the selection changed some other way since.</summary>
    public static OutlineDraft? Open(Server.PlayerShaperState state) =>
        state.Extra.TryGetValue(Key, out var v) && v is OutlineDraft d && d.Revision == state.Revision ? d : null;

    /// <summary>Finishes the outline being drawn (the next point starts a new one).</summary>
    public static void Close(Server.PlayerShaperState state) => state.Extra.Remove(Key);

    /// <summary>The outline being drawn was made taller or shorter (<paramref name="changed"/>, grown or shrunk up or down): it
    /// stays open with that height, so the next point keeps it. Null when the change was anything else (the outline is
    /// finished).</summary>
    public static OutlineDraft? AfterHeight(Server.PlayerShaperState state, OutlineDraft draft, ShaperFace? face, ISelection changed)
    {
        if (face is not (ShaperFace.Up or ShaperFace.Down) || changed.Shape != SelectionShape.PolygonPrism ||
            draft.Points.Count < AreaShapes.MinOutlinePoints)
            return null;
        long low = long.MaxValue, high = long.MinValue;
        foreach (var p in draft.Points)
        {
            low = Math.Min(low, p.Y);
            high = Math.Max(high, p.Y);
        }
        var b = changed.Bounds;
        long below = low - b.Y, above = (long)b.Y + b.SizeY - 1 - high;
        if (below is < int.MinValue or > int.MaxValue || above is < int.MinValue or > int.MaxValue) return null;
        var kept = draft with { Revision = state.Revision, Below = (int)below, Above = (int)above };
        state.Extra[Key] = kept;
        return kept;
    }
}
