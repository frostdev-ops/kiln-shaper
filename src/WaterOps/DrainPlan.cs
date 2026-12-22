using Kiln;

namespace KilnShaper.WaterOps;

/// <summary>drain-order: how <c>//drain</c> empties an area from the top down. The owner asked for water that drains "from
/// top to bottom instead of left to right": Kiln's <c>Water.Clear</c> empties one whole column at a time, x then z, so a
/// full-height call per row showed a wall of water sweeping across the area. Instead the drain cuts the area into
/// horizontal slabs and clears the highest slab across the whole area, then the next one down, so the water level drops
/// over the whole area together.
/// <para><b>What one Kiln call costs</b> (Kiln origin/main = 0.2.0-dev.32.18, managed/services/Kiln.Build/Water.cs
/// <c>Run</c>): Kiln slices the box into 1 × SizeY × 1 columns that keep the box's y range (Water.cs:143-147) and clears
/// each with the game's <c>ClearBox</c> from the column's bottom corner to its top corner (Water.cs:231), so a short box
/// clears only its own cells. Per column it pays a fixed part: three permission checks (Water.cs:179, 206, and 360 inside
/// <c>Write</c>), each reading the base list natively (WaterWorld.cs:38) and, for players, testing protected zones at
/// 4 × (ny + 1) points twice each, ny = the column's height in 4 m steps held to 1..8 (WaterWorld.cs:57-67), plus one
/// <c>Build.Keep</c> (Water.cs:209) and one native <c>ClearBox</c>. And a part per cell: it samples the water depth of
/// every cell before (Water.cs:193) and after (Water.cs:242) the clear (WaterWorld.cs:16-27, one
/// <c>Queries.WaterDepth</c> per cell, up to about 7 in-water tests in a wet cell, 1 in a dry one).</para>
/// <para><b>The slab</b> is 4 m of cells (8 at the game's 0.5 m): the zone checks step every 4 m of height, so a column
/// call up to 4 m tall pays the fewest zone points, and a thinner slab would only add calls (and their fixed part)
/// without saving any. Across a whole drain the slabs cost about 1.2× (admins with <c>-p</c>) to 1.5× (players, tall
/// areas) of one full-height pass when every slab holds water; slabs above the water are skipped (below), so a usual
/// drain, which has air over the water, does less work than before.</para>
/// <para><b>The pace</b> keeps a tick's work as it was: <see cref="Pace"/> slab columns a tick, the tier's
/// <c>WaterColumnsPerStep</c> times how much cheaper a slab column is than a full-height one (<see cref="CallCost"/>),
/// so a slab sweeps the area in a few ticks. The group setting itself is not changed and no cap is added. Kiln counts its
/// columns per step afresh in every call (Water.cs:164, 175), so a row wider than the pace would leave a part-filled tick
/// at its end and narrow rows would run past it; <see cref="Steps"/> cuts the calls to what is left of the tick instead,
/// and the drain waits a tick each time the pace is used (review fix).</para>
/// <para><b>Skipping air</b>: before the first write each column is read from the top slab down (Kiln's
/// <c>Water.Column</c>, through <see cref="IShaperWater.HasWater"/>) until a slab holds water; the slabs above it are
/// left out for that column, and a column with no water at all is left out of every slab. A read costs one depth sample
/// per cell, against two samples and the fixed part for a clear, and the search stops at the water, so it costs less
/// than the air it saves. A read Kiln answers nothing for (the step's strict read budget is spent, or the water isn't
/// ready: Water.cs:116) is asked again next tick; when that fails too, it and every later failed read count as water,
/// without more waits. The reads are paced to the same work a tick.</para>
/// <para>Water that flows into the area during the drain is cleared by the slabs still to come below its level, as
/// before; the reply still counts distinct columns and the water removed, and the whole drain is one undo entry.</para>
/// <para>In the lowest slab nothing comes after it: a pool 30 m wide kept a tenth of its water (lab, 12-22). So the drain goes over
/// what is left again (<see cref="MostAgain"/>).</para></summary>
public sealed class DrainPlan
{
    /// <summary>A slab's height in metres: Kiln's zone check samples the height in 4 m steps (WaterWorld.cs:58).</summary>
    public const double SlabMetres = 4;

    /// <summary>The fixed part of a column call, in depth samples: three base-list reads, the kept area and the native
    /// clear (a model for the pace, not a measurement).</summary>
    public const double FixedCost = 6;

    /// <summary>The part per cell, in depth samples: the reading before (up to about 7 tests in a wet cell) and the one
    /// after (dry: 1 test).</summary>
    public const double CellCost = 4;

    private readonly IReadOnlyList<CellBox> spans;
    // Each searched column's highest slab with water; only what the search has reached, so a big area isn't listed up front.
    private readonly Dictionary<(int X, int Z), int> firstWet = [];
    private bool searched, foundWater;
    private int wetColumns;

    private DrainPlan(IReadOnlyList<CellBox> spans, int thickness, IReadOnlyList<(int Lo, int Hi)> slabs, int pace, double tickBudget)
    {
        this.spans = spans;
        Thickness = thickness;
        Slabs = slabs;
        Pace = pace;
        TickBudget = tickBudget;
    }

    /// <summary>The spans' columns from their lowest cell to their highest, in the spans' order. A column's runs of cells
    /// follow each other in the lists <see cref="WaterSpans"/> makes, and count as one.</summary>
    private IEnumerable<(int X, int Z, int Lo, int Hi)> Extents()
    {
        for (int i = 0; i < spans.Count; i++)
        {
            var s = spans[i];
            int lo = s.Y, hi = s.Y + s.SizeY;
            for (; i + 1 < spans.Count && WaterSpans.SameColumn(s, spans[i + 1]); i++)
            {
                lo = Math.Min(lo, spans[i + 1].Y);
                hi = Math.Max(hi, spans[i + 1].Y + spans[i + 1].SizeY);
            }
            for (int z = s.Z; z < s.Z + s.SizeZ; z++)
            for (int x = s.X; x < s.X + s.SizeX; x++) yield return (x, z, lo, hi);
        }
    }

    /// <summary>A pour visits the same slabs lowest first, without the drain's search for water.</summary>
    public bool BottomUp { get; private init; }

    /// <summary>A slab's height in cells.</summary>
    public int Thickness { get; }

    /// <summary>The slabs, highest first for a drain, lowest first for a pour: [Lo, Hi) in cells.</summary>
    public IReadOnlyList<(int Lo, int Hi)> Slabs { get; }

    /// <summary>Slab columns Kiln takes a tick (<c>WaterOptions.ColumnsPerStep</c>); the tier's pace with one slab.</summary>
    public int Pace { get; }

    /// <summary>A tick's work today, in depth samples: the tier's pace of full-height column calls.</summary>
    public double TickBudget { get; }

    /// <summary>What it works on.</summary>
    internal IReadOnlyList<CellBox> Spans => spans;

    /// <summary>Distinct columns.</summary>
    public int Columns => WaterSpans.Columns(spans);

    /// <summary>Whether any column takes part in a slab (false once the search found no water anywhere).</summary>
    public bool AnyWater => searched ? foundWater : spans.Count > 0 && Slabs.Count > 0;

    /// <summary>far-shapes: the columns the drain clears: those the search found water in, all of them without a search.</summary>
    internal int WetColumns => searched ? wetColumns : Columns;

    /// <summary>The plan for <paramref name="spans"/> at <paramref name="perStep"/> full-height columns a tick.</summary>
    /// <param name="spans">The drain's spans (<see cref="WaterSpans"/>).</param>
    /// <param name="cellSize">The grid's cell size in metres.</param>
    /// <param name="zones">Whether Kiln checks protected zones (players; admins unless <c>-p</c>).</param>
    /// <param name="perStep">The tier's <c>WaterColumnsPerStep</c>.</param>
    /// <param name="bottomUp">Pour: visit the lowest slab first; do not call the drain's wet-column scan.</param>
    public static DrainPlan Of(IReadOnlyList<CellBox> spans, double cellSize, bool zones, int perStep, bool bottomUp = false)
    {
        int thickness = SlabCells(cellSize);
        var bounds = WaterSpans.Bounds(spans);
        var slabs = SlabsOf(bounds.Y, bounds.Y + bounds.SizeY, thickness);
        double calls = 0, cost = 0;
        foreach (var s in WaterSpans.InTurn(spans))
        {
            double n = (double)s.SizeX * s.SizeZ;
            calls += n;
            cost += n * CallCost(s.SizeY, cellSize, zones);
        }
        double full = calls > 0 ? cost / calls : CallCost(Math.Max(1, bounds.SizeY), cellSize, zones);
        double slab = CallCost(Math.Min(thickness, Math.Max(1, bounds.SizeY)), cellSize, zones);
        int pace = slabs.Count <= 1 ? perStep : (int)Math.Clamp(Math.Floor(perStep * full / slab), perStep, int.MaxValue);
        if (bottomUp) slabs.Reverse();
        return new DrainPlan(spans, thickness, slabs, pace, perStep * full) { BottomUp = bottomUp };
    }

    /// <summary>A slab's height in cells: <see cref="SlabMetres"/> of them, at least one (8 when the grid is unknown).</summary>
    public static int SlabCells(double cellSize) =>
        cellSize > 0 && double.IsFinite(cellSize) ? Math.Max(1, (int)Math.Floor(SlabMetres / cellSize + 1e-9)) : 8;

    /// <summary>What one Kiln column call <paramref name="height"/> cells tall costs, in depth samples: the fixed part, the
    /// zone points when <paramref name="zones"/> (three checks × 4 × (ny + 1) points × 2 tests), and the cells.</summary>
    public static double CallCost(int height, double cellSize, bool zones)
    {
        double zone = 0;
        if (zones)
        {
            int ny = (int)Math.Clamp(Math.Ceiling(height * Math.Max(cellSize, 0) / SlabMetres), 1, 8);
            zone = 3 * 4 * (ny + 1) * 2;
        }
        return FixedCost + zone + CellCost * height;
    }

    /// <summary>What reading a column <paramref name="height"/> cells tall costs, in depth samples.</summary>
    public static double ReadCost(int height) => 1 + 2.0 * height;

    /// <summary>The slabs over [<paramref name="bottom"/>, <paramref name="top"/>), highest first; the lowest takes the rest.</summary>
    public static List<(int Lo, int Hi)> SlabsOf(int bottom, int top, int thickness)
    {
        var slabs = new List<(int, int)>();
        thickness = Math.Max(1, thickness);
        for (long hi = top; hi > bottom; hi -= thickness)
            slabs.Add(((int)Math.Max(bottom, hi - thickness), (int)hi));
        return slabs;
    }

    /// <summary>The spans cut to [<paramref name="lo"/>, <paramref name="hi"/>), keeping only the columns
    /// <paramref name="active"/> lets in: one box per run of such columns in a row, in the spans' order.</summary>
    public static List<CellBox> Cut(IReadOnlyList<CellBox> spans, int lo, int hi, Func<int, int, bool> active) =>
        CutLazily(spans, lo, hi, active).ToList();

    private static IEnumerable<CellBox> CutLazily(IReadOnlyList<CellBox> spans, int lo, int hi, Func<int, int, bool> active)
    {
        foreach (var s in spans)
        {
            int y0 = Math.Max(s.Y, lo), y1 = Math.Min(s.Y + s.SizeY, hi);
            if (y1 <= y0) continue;
            for (int z = s.Z; z < s.Z + s.SizeZ; z++)
            {
                int? start = null; // cells may be negative (tests): no -1 sentinel
                for (int x = s.X; x <= s.X + s.SizeX; x++)
                {
                    bool on = x < s.X + s.SizeX && active(x, z);
                    if (on) start ??= x;
                    else if (start is { } from)
                    {
                        yield return new CellBox(from, y0, z, x - from, y1 - y0, 1);
                        start = null;
                    }
                }
            }
        }
    }

    /// <summary>The Kiln calls for slab <paramref name="slab"/> (0 is the highest).</summary>
    public List<CellBox> Calls(int slab) => CallsLazily(slab).ToList();

    private IEnumerable<CellBox> CallsLazily(int slab) =>
        CutLazily(spans, Slabs[slab].Lo, Slabs[slab].Hi, (x, z) => firstWet.GetValueOrDefault((x, z)) <= slab);

    /// <summary>The drain's Kiln calls, slab by slab from the highest, each cut to what is left of the tick's
    /// <see cref="Pace"/>; <c>TickAfter</c> is true when the pace is used and the drain waits a tick. A call is never wider
    /// than the pace, so Kiln never waits inside one and every tick clears the pace (the last one the rest). Lazy: a row is
    /// cut when the drain reaches it, so a huge area never holds a slab's calls at once, nor cuts them all in one tick.</summary>
    public IEnumerable<(CellBox Box, bool TickAfter)> Steps()
    {
        int used = 0;
        for (int slab = 0; slab < Slabs.Count; slab++)
        foreach (var box in CallsLazily(slab))
        for (int z = box.Z; z < box.Z + box.SizeZ; z++) // a cut is one row (SizeZ 1)
        for (int x = box.X, end = box.X + box.SizeX; x < end;)
        {
            int n = Math.Min(end - x, Pace - used);
            used += n;
            bool full = used >= Pace;
            if (full) used = 0;
            yield return (new CellBox(x, box.Y, z, n, box.SizeY, 1), full);
            x += n;
        }
    }

    /// <summary>How many slab columns the drain clears in all (for its progress): per column of a span, the slabs the span
    /// reaches from the column's first wet one down. Counted without cutting the slabs; a drain looks at every column, so it
    /// counts off the tick.</summary>
    public long Work(CancellationToken cancel = default)
    {
        if (Slabs.Count == 0) return 0;
        int passed = 0;
        long top = BottomUp ? Slabs[^1].Hi : Slabs[0].Hi, work = 0;
        // Slabs run down from the top in whole thicknesses; the lowest takes the rest, so a cell's slab is a division.
        int SlabOf(long y) => (int)((top - 1 - y) / Thickness);
        foreach (var s in WaterSpans.InTurn(spans))
        {
            Core.LongWork.Row(ref passed, 1, cancel);
            if (s.SizeY <= 0) continue;
            int first = SlabOf((long)s.Y + s.SizeY - 1), last = SlabOf(s.Y);
            if (firstWet.Count == 0) // nothing was searched: every column takes part in every slab
            {
                work += (long)s.SizeX * s.SizeZ * (last - first + 1);
                continue;
            }
            for (int z = s.Z; z < s.Z + s.SizeZ; z++)
            {
                Core.LongWork.Row(ref passed, s.SizeX, cancel);
                for (int x = s.X; x < s.X + s.SizeX; x++)
                    work += Math.Max(0, last - Math.Max(first, firstWet.GetValueOrDefault((x, z))) + 1);
            }
        }
        return work;
    }

    /// <summary>Finds each column's highest slab with water, reading from the top down and stopping there, at
    /// <see cref="TickBudget"/> a tick. Without a search (one slab) every column takes part in every slab. False when
    /// canceled.</summary>
    /// <param name="wet">The read: true with water, false without, null unknown (counts as water).</param>
    /// <param name="nextTick">Waits a server tick.</param>
    /// <param name="cancel">The player's cancel.</param>
    /// <param name="again">It was drained once: look at every column with one slab too, and leave out what can't be read now.</param>
    public async Task<bool> Scan(Func<CellBox, bool?> wet, Func<Task> nextTick, CancellationToken cancel, bool again = false)
    {
        firstWet.Clear();
        wetColumns = 0;
        searched = foundWater = false;
        if (Slabs.Count <= 1 && !again) return !cancel.IsCancellationRequested;
        searched = true;
        double spent = 0;
        bool retry = true;
        foreach (var (columnX, columnZ, lo, hi) in Extents())
        {
            int found = Slabs.Count;
            for (int i = 0; i < Slabs.Count; i++)
            {
                int y0 = Math.Max(lo, Slabs[i].Lo), y1 = Math.Min(hi, Slabs[i].Hi);
                if (y1 <= y0) continue;
                if (cancel.IsCancellationRequested) return false;
                var read = new CellBox(columnX, y0, columnZ, 1, y1 - y0, 1);
                bool? water = wet(read);
                if (water is null && retry)
                {
                    // Review fix: Kiln answers nothing when this step's strict read budget is spent or the water isn't ready
                    // yet; both pass with the tick. Still nothing a tick later is something else: stop waiting for it.
                    spent = 0;
                    await nextTick();
                    if (cancel.IsCancellationRequested) return false;
                    water = wet(read);
                    retry = water is not null;
                }
                if ((spent += ReadCost(y1 - y0)) >= TickBudget)
                {
                    spent = 0;
                    await nextTick();
                }
                if (water ?? !again) { found = i; foundWater = true; break; }
            }
            int earlier = firstWet.GetValueOrDefault((columnX, columnZ), Slabs.Count);
            if (found < earlier && earlier == Slabs.Count) wetColumns++;
            firstWet[(columnX, columnZ)] = Math.Min(earlier, found);
        }
        return !cancel.IsCancellationRequested;
    }

    /// <summary>How often a drain may go over its area again for the water that flowed back behind it, and how many columns it may
    /// clear in all of that: a pool until it is empty, but never for minutes, nor with an undo step many times as big (Kiln notes every
    /// column it clears each time). The answer tells what is left of a wide lake.</summary>
    internal const int MostAgain = 8, ColumnsAgain = 25_000;

    /// <summary>The part of clearing a column that looking at a dry one takes, about.</summary>
    internal const double LookCost = .25;

    /// <summary>How many columns <see cref="Left"/> looks at, at most.</summary>
    internal const int Samples = 400;

    /// <summary>Columns spread evenly over the area, for <see cref="Left"/>, and how many it has in all. The rows take turns, and
    /// each time another place in the row: with every 400th column, all of them stood on one edge of a lake 400 wide (lab, 12-22: it said
    /// a quarter too little).</summary>
    public (IReadOnlyList<CellBox> Columns, long All) Spread()
    {
        long all = 0;
        foreach (var s in WaterSpans.InTurn(spans)) all += (long)s.SizeX * s.SizeZ;
        long count = Math.Min(all, Samples), passed = 0, next = 0;
        const double golden = 0.6180339887498949; // its multiples fill 0 to 1 evenly, however many there are
        var columns = new List<CellBox>((int)count);
        for (int from = 0, to = 0; from < spans.Count; from = to)
        {
            // A row as a whole: an outline or a round area lists it column by column.
            var first = spans[from];
            long width = 0;
            for (; to < spans.Count && spans[to] is var s && s.Z == first.Z && s.SizeZ == first.SizeZ; to++)
            {
                if ((to & 63) == 63) Core.LongWork.Step();
                width += s.SizeX;
            }
            long end = passed + width * first.SizeZ;
            for (; next < count && (2 * next + 1) * all / (2 * count) is var at && at < end; next++)
            {
                var (row, place) = Math.DivRem(at - passed, width);
                if (count < all) place = (long)(next * golden % 1 * width); // else every column once
                int i = from;
                for (; place >= spans[i].SizeX; i++) place -= spans[i].SizeX;
                var s = spans[i];
                columns.Add(new(s.X + (int)place, s.Y, s.Z + (int)row, 1, s.SizeY, 1));
            }
            passed = end;
        }
        return (columns, all);
    }

    /// <summary>About how much water the area holds now, in cells, from the columns of <see cref="Spread"/>; null when it can't be
    /// told. Paced like the search.</summary>
    public async Task<double?> Left((IReadOnlyList<CellBox> Columns, long All) spread, Func<CellBox, double?> water,
        Func<Task> nextTick, CancellationToken cancel)
    {
        if (spread.Columns.Count == 0) return null;
        double found = 0, spent = 0;
        foreach (var column in spread.Columns)
        {
            if (cancel.IsCancellationRequested) return null;
            if ((spent += ReadCost(column.SizeY)) > TickBudget)
            {
                spent = ReadCost(column.SizeY);
                await nextTick();
            }
            if (water(column) is not { } amount)
            {
                spent = 0;
                await nextTick();
                if (water(column) is not { } again) return null;
                amount = again;
            }
            found += amount;
        }
        return found * spread.All / spread.Columns.Count;
    }
}
