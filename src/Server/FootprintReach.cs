using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Selections;

namespace KilnShaper.Server;

/// <summary>protect-scope (Wulfhram, 12-21): which bases and protected objects an edit on a shaped selection (a curve,
/// sphere, cylinder or outline) really reaches. The pipeline used to check the selection's whole bounding box, so a Flame
/// Altar or a base inside the rectangle around a long winding curve, nowhere near the curve itself, refused the change.
/// <para>The reached cells are the selection's cells grown by the edit's border on every side, kept inside the selection's
/// bounds (a kernel writes nothing past them), plus the boxes of objects the edit takes (<see cref="FootprintScope"/>).</para>
/// <para>Every answer errs toward protecting: a test that would cost more than what is left of the budget counts as
/// reaching (so a huge shape is never worse than the box check), and an object counts by its padded body, not its centre.
/// Each test walks only the cells of the small box asked about (the object's body, a base's part of the box), never the
/// whole selection, without allocating per cell. Tick thread, one request.</para></summary>
public sealed class FootprintReach
{
    /// <summary>Cell tests one request may spend (on the tick) before every further test counts as reaching.</summary>
    public const long DefaultBudget = 8_000_000;

    /// <summary>Metres added on every side of an object's measured body (the ground it stands on, a rounding cell).</summary>
    public const double BodyPadding = 1.0;

    /// <summary>Without a measured body: metres around the object's position, sideways, below and above. A Flame Altar is
    /// about three metres across and four tall from its foot; this covers it with room to spare.</summary>
    public const double FallbackSide = 4.0, FallbackBelow = 4.0, FallbackAbove = 8.0;

    private readonly ISelection selection;
    private readonly CellBox box, bounds;
    private readonly int border, sides;
    private readonly IReadOnlyList<CellBox> extra;
    private readonly long weight;
    private long budget;
    private Dictionary<CellBox, bool>? known;

    private FootprintReach(ISelection selection, CellBox box, int border, IReadOnlyList<CellBox> extra, long budget, int sides)
    {
        this.selection = selection;
        this.box = box;
        bounds = selection.Bounds;
        this.border = border;
        this.extra = extra;
        this.budget = budget;
        this.sides = sides;
        weight = TestWeight(selection);
    }

    /// <summary>protect-review: what one cell test costs in budget units. An outline's test looks at every edge (core's
    /// <c>ScanCells</c> counts a quarter of its corners per cell), so 8M tests of a 64-corner outline would be 128M edge
    /// checks on the tick; a sphere, a cylinder and a curve (its walk skips empty buckets) cost one.</summary>
    private static long TestWeight(ISelection s)
    {
        if (s is Props.PlacedCells row) return Math.Max(1, row.Places);
        if (s is not CoreSelection { Core: { Kind: KilnShaper.Core.Selections.SelectionKind.PolygonPrism } core }) return 1;
        long cells = core.Bounds.Count;
        return cells <= 0 ? 1 : Math.Max(1, core.ScanCells / cells);
    }

    // Takes tests from the budget; false (and out of budget from then on) when they don't fit.
    private bool Spend(long tests)
    {
        if (tests > budget) return !Exhausted();
        budget -= tests;
        return true;
    }

    // Out of budget: this test and every later one count as reaching (true).
    private bool Exhausted()
    {
        budget = 0;
        OutOfBudget = true;
        return true;
    }

    /// <summary>Cell tests spent so far.</summary>
    public long Tested { get; private set; }

    /// <summary>Whether a test ran out of budget (and so counted as reaching).</summary>
    public bool OutOfBudget { get; private set; }

    /// <summary>The reach of <paramref name="footprint"/>, or null when its whole box counts (no scope, a plain box, or a
    /// scope whose selection pokes out of the box: the box check stays as it always was). <paramref name="sides"/>: how many cells
    /// on the four sides of the reached ones count as reached too, also past the box (<see cref="IWorldGuard.WaterSides"/>).</summary>
    public static FootprintReach? For(OperationFootprint footprint, long budget = DefaultBudget, int sides = 0)
    {
        if (footprint.Box is not { IsEmpty: false } box || footprint.Scope is not { } scope) return null;
        var s = scope.Selection;
        if (s.Shape == SelectionShape.Cuboid || s.Bounds.IsEmpty || Intersect(s.Bounds, box) != s.Bounds) return null;
        return new(s, Beside(box, sides), Math.Max(1, scope.Border), scope.Extra ?? [], budget, sides);
    }

    /// <summary>A box with <paramref name="sides"/> more cells to the north, south, east and west, none above or below.</summary>
    internal static CellBox Beside(CellBox b, int sides) => sides == 0 || b.IsEmpty ? b
        : new(b.X - sides, b.Y, b.Z - sides, b.SizeX + 2 * sides, b.SizeY, b.SizeZ + 2 * sides);

    /// <summary>Whether any reached cell lies in <paramref name="area"/> (true when the budget runs out). <paramref name="written"/>:
    /// without the border, which an edit only reads. For a base, whose area has the row that touches it already.</summary>
    public bool Reaches(CellBox area, bool written = false)
    {
        if (Intersect(area, box) is not { } clip) return false;
        // protect-review: the boxes of objects the edit takes are tests too (one each), so many protected objects or base
        // pieces times many taken objects stay inside the budget.
        if (extra.Count > 0)
        {
            if (!Spend(extra.Count)) return true;
            foreach (var e in extra)
                if (BoxMath.Overlaps(e, clip)) return true;
        }
        if (Intersect(Beside(clip, sides), bounds) is not { } inside) return false;
        // A selected cell within the border of the part inside the bounds reaches it.
        var search = Intersect(Grow(inside, written ? 0 : border), bounds)!.Value;
        if (selection is TwoPlaces places) return places.Meets(search);
        // a look at each place of the row
        if (selection is Props.PlacedCells row) return !Spend(row.Places) || row.Meets(search);
        if (selection is ChangedCells changed)
        {
            // A look a column: a base is as wide as the hill it stands on, and its box as tall.
            long columns = changed.ColumnsIn(search);
            if (columns > budget) return Exhausted();
            budget -= columns;
            Tested += columns;
            return changed.Meets(search);
        }
        long cost = search.Count;
        if (cost > budget / weight) return Exhausted();
        budget -= cost * weight;
        if (selection is CoreSelection core)
        {
            // Core's walk skips the empty parts of a curve's box and allocates nothing per cell.
            Tested += cost;
            foreach (var _ in core.Core.Cells(search.ToCore())) return true;
            return false;
        }
        var end = search.End;
        for (int z = search.Z; z < end.Z; z++)
            for (int y = search.Y; y < end.Y; y++)
                for (int x = search.X; x < end.X; x++)
                {
                    Tested++;
                    if (selection.Contains(new CellPos(x, y, z))) return true;
                }
        return false;
    }

    /// <summary><see cref="Reaches(CellBox)"/>, worked out once for each area: for one asked about again and again.</summary>
    public bool ReachesOnce(CellBox area)
    {
        known ??= [];
        if (!known.TryGetValue(area, out bool reaches)) known[area] = reaches = Reaches(area);
        return reaches;
    }

    /// <summary>The bounds of the reached cells in <paramref name="area"/>, or null when there are none. Out of budget: all of
    /// the area that is in the box. For a small area: it looks at every cell.</summary>
    public CellBox? Within(CellBox area)
    {
        if (Intersect(area, box) is not { } clip) return null;
        CellBox? found = null;
        if (extra.Count > 0 && !Spend(extra.Count)) return clip;
        foreach (var e in extra)
            if (Intersect(e, clip) is { } part) Add(part);
        if (Intersect(Beside(clip, sides), bounds) is not { } inside) return found;
        if (selection is TwoPlaces places)
        {
            foreach (var place in new[] { places.From, places.To })
                if (Intersect(Grow(place, border), inside) is { } near && Intersect(Beside(near, sides), clip) is { } part) Add(part);
            return found;
        }
        var search = Intersect(Grow(inside, border), bounds)!.Value;
        long cost = search.Count;
        if (cost > budget / weight) { Exhausted(); return clip; }
        budget -= cost * weight;
        Tested += cost;
        var end = search.End;
        for (int z = search.Z; z < end.Z; z++)
            for (int y = search.Y; y < end.Y; y++)
                for (int x = search.X; x < end.X; x++)
                    if (selection.Contains(new CellPos(x, y, z)) && Intersect(Grow(new CellBox(x, y, z, 1, 1, 1), border), inside) is { } cells &&
                        Intersect(Beside(cells, sides), clip) is { } part) Add(part);
        return found;

        void Add(CellBox some) => found = found is { } so ? BoxMath.Union(so, some) : some;
    }

    /// <summary>Whether the edit reaches <paramref name="o"/>'s body (<see cref="BodyCells"/>).</summary>
    public bool Reaches(GuardedObject o, IShaperWorld world) => Reaches(BodyCells(o, world));

    /// <summary>Whether <paramref name="areas"/> together cover every cell the edit writes: none lies in the part of the box they
    /// leave uncovered. Out of budget: not covered.</summary>
    public bool Covered(IReadOnlyList<CellBox> areas)
    {
        foreach (var piece in RequestPipeline.Uncovered(box, areas))
            if (Reaches(piece, written: true)) return false;
        return true;
    }

    /// <summary>The cells of an object's body: its measured collider padded by <see cref="BodyPadding"/> (and holding its
    /// position), else a fixed reach around its position (<see cref="FallbackSide"/>, <see cref="FallbackBelow"/>,
    /// <see cref="FallbackAbove"/>).</summary>
    public static CellBox BodyCells(GuardedObject o, IShaperWorld world)
    {
        var p = o.Position;
        WorldPosition lo, hi;
        if (Measured(o) is { } e)
        {
            lo = new(Math.Min(e.Min.X, p.X) - BodyPadding, Math.Min(e.Min.Y, p.Y) - BodyPadding, Math.Min(e.Min.Z, p.Z) - BodyPadding);
            hi = new(Math.Max(e.Max.X, p.X) + BodyPadding, Math.Max(e.Max.Y, p.Y) + BodyPadding, Math.Max(e.Max.Z, p.Z) + BodyPadding);
        }
        else
        {
            lo = new(p.X - FallbackSide, p.Y - FallbackBelow, p.Z - FallbackSide);
            hi = new(p.X + FallbackSide, p.Y + FallbackAbove, p.Z + FallbackSide);
        }
        return CellBox.FromCorners(world.CellOf(lo), world.CellOf(hi));
    }

    /// <summary>An object's measured collider, or null when it isn't known (or makes no sense).</summary>
    internal static WorldAabb? Measured(GuardedObject o)
    {
        return o.Extent is { } e && Finite(e.Min) && Finite(e.Max) && e.Min.X <= e.Max.X && e.Min.Y <= e.Max.Y && e.Min.Z <= e.Max.Z ? e : null;

        static bool Finite(WorldPosition w) => double.IsFinite(w.X) && double.IsFinite(w.Y) && double.IsFinite(w.Z);
    }

    private static CellBox? Intersect(CellBox a, CellBox b)
    {
        if (!BoxMath.Overlaps(a, b)) return null;
        int x0 = Math.Max(a.X, b.X), y0 = Math.Max(a.Y, b.Y), z0 = Math.Max(a.Z, b.Z);
        long x1 = Math.Min((long)a.X + a.SizeX, (long)b.X + b.SizeX), y1 = Math.Min((long)a.Y + a.SizeY, (long)b.Y + b.SizeY),
            z1 = Math.Min((long)a.Z + a.SizeZ, (long)b.Z + b.SizeZ);
        return new CellBox(x0, y0, z0, (int)(x1 - x0), (int)(y1 - y0), (int)(z1 - z0));
    }

    // Grown and clamped to the grid; only ever intersected with the bounds afterwards.
    private static CellBox Grow(CellBox b, int n)
    {
        long x0 = Math.Max(int.MinValue, (long)b.X - n), y0 = Math.Max(int.MinValue, (long)b.Y - n), z0 = Math.Max(int.MinValue, (long)b.Z - n);
        long x1 = Math.Min(int.MaxValue, (long)b.X + b.SizeX + n), y1 = Math.Min(int.MaxValue, (long)b.Y + b.SizeY + n),
            z1 = Math.Min(int.MaxValue, (long)b.Z + b.SizeZ + n);
        return new CellBox((int)x0, (int)y0, (int)z0, Size(x1 - x0), Size(y1 - y0), Size(z1 - z0));

        static int Size(long n) => (int)Math.Min(int.MaxValue, n);
    }
}
