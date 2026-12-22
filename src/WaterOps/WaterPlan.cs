using System.Globalization;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core;
using KilnShaper.Core.Selections;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using CellBox = Kiln.CellBox;
using CellPos = Kiln.CellPos;
using CoreSel = KilnShaper.Core.Selections.Selection;

namespace KilnShaper.WaterOps;

/// <summary>The columns a water edit works on, as the boxes it hands Kiln: a cuboid selection is one box per row (Kiln
/// slices it by column itself; a row longer than one Kiln call takes goes in pieces), any other shape one box per run of
/// selected cells in a column. How tall an area may be
/// is the player's tier's <c>WaterMaxHeight</c> (checked by the operations), not a Kiln constant.</summary>
public static class WaterSpans
{
    /// <summary>The selection's spans, row by row. A round area has millions of columns, so the operations do it off the
    /// tick; a box's rows are worked out one at a time as they are asked for.</summary>
    public static IReadOnlyList<CellBox> OfSelection(ISelection s, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(s);
        var b = s.Bounds;
        if (s.CellCount == SafeCells.Count(b))
        {
            // s8-1218: a row longer than one Kiln call takes (4,096 cells across, 4,194,304 in all) goes in pieces.
            int piece = (int)Math.Clamp(Ops.CellIo.KilnBoxCells / Math.Max(1, b.SizeY), 1, Ops.CellIo.KilnAxisCells);
            int pieces = b.IsEmpty ? 0 : (b.SizeX - 1) / piece + 1;
            return new Rows(checked(pieces * b.SizeZ), i =>
            {
                int x = i % pieces * piece;
                return new CellBox(b.X + x, b.Y, b.Z + i / pieces, Math.Min(piece, b.SizeX - x), b.SizeY, 1);
            });
        }
        if (s is CoreSelection { Core: var core }) return core.Kind == SelectionKind.Curve ? OfCurve(core, cancel) : OfRound(core, cancel);
        var spans = new List<CellBox>();
        int passed = 0;
        for (int z = b.Z; z < b.Z + b.SizeZ; z++)
        for (int x = b.X; x < b.X + b.SizeX; x++)
        {
            Core.LongWork.Row(ref passed, b.SizeY, cancel, Core.LongWork.SlowCells);
            int? start = null; // cells may be below zero: no -1 sentinel
            for (int y = b.Y; y <= b.Y + b.SizeY; y++)
            {
                bool inside = y < b.Y + b.SizeY && s.Contains(new CellPos(x, y, z));
                if (inside) start ??= y;
                else if (start is { } from)
                {
                    spans.Add(new CellBox(x, from, z, 1, y - from, 1));
                    start = null;
                }
            }
        }
        return spans;
    }

    // far-shapes: a rounded shape or an outline has one stretch of cells in a column, and only its ends are asked about.
    private static List<CellBox> OfRound(CoreSel core, CancellationToken cancel)
    {
        var spans = new List<CellBox>();
        var b = core.Bounds;
        for (int z = b.Z; z < b.Z + b.SizeZ; z++)
        for (int x = b.X; x < b.X + b.SizeX; x++)
        {
            if (((x - b.X) & 1023) == 0) LongWork.Step(cancel);
            if (core.Column(x, z) is var (low, high)) spans.Add(new CellBox(x, low, z, 1, high - low + 1, 1));
        }
        return spans;
    }

    // A curve can cross a column more than once. Its walk leaves out the empty parts of its box (most of it), slice by slice.
    private static List<CellBox> OfCurve(CoreSel core, CancellationToken cancel)
    {
        var spans = new List<CellBox>();
        var b = core.Bounds;
        var open = new (int From, int Last)?[b.SizeX];
        for (int z = b.Z; z < b.Z + b.SizeZ; z++)
        {
            int first = spans.Count, n = 0;
            foreach (var c in core.Cells(new Core.CellBox(b.X, b.Y, z, b.SizeX, b.SizeY, 1)))
            {
                if ((++n & 4095) == 0) LongWork.Step(cancel);
                ref var run = ref open[c.X - b.X];
                if (run is { } goes && goes.Last == c.Y - 1) { run = (goes.From, c.Y); continue; }
                Close(c.X);
                run = (c.Y, c.Y);
            }
            for (int x = b.X; n > 0 && x < b.X + b.SizeX; x++) Close(x);
            // A column's runs follow each other in every list of spans.
            spans.Sort(first, spans.Count - first, Comparer<CellBox>.Create((p, q) => (p.X, p.Y).CompareTo((q.X, q.Y))));
            LongWork.Step(cancel);

            void Close(int x)
            {
                if (open[x - b.X] is { } run) spans.Add(new CellBox(x, run.From, z, 1, run.Last - run.From + 1, 1));
                open[x - b.X] = null;
            }
        }
        return spans;
    }

    /// <summary>One span per run of cells in a column, from a set of cells (a flood fill's).</summary>
    public static List<CellBox> OfCells(IEnumerable<CellPos> cells, CancellationToken cancel = default)
    {
        var sorted = new List<CellPos>();
        int passed = 0;
        foreach (var c in cells)
        {
            Core.LongWork.Row(ref passed, 1, cancel);
            sorted.Add(c);
        }
        Core.LongWork.Sort(sorted, (a, b) => (a.Z, a.X, a.Y).CompareTo((b.Z, b.X, b.Y)), cancel);
        var spans = new List<CellBox>();
        for (int i = 0, start = 0; i < sorted.Count; i++)
        {
            Core.LongWork.Row(ref passed, 1, cancel);
            var (from, at) = (sorted[start], sorted[i]);
            // The run goes on while the next cell is this one again or the one above it.
            if (i + 1 < sorted.Count && sorted[i + 1] is var next && next.X == at.X && next.Z == at.Z && next.Y - at.Y <= 1) continue;
            spans.Add(new CellBox(at.X, from.Y, at.Z, 1, at.Y - from.Y + 1, 1));
            start = i + 1;
        }
        return spans;
    }

    /// <summary>The widest a water area may be in cells: 26 km, far more than the whole world (10 km across). Anything wider
    /// is past the world's edge on some side.</summary>
    public const int MaxAcross = 52_001;

    /// <summary>The largest radius of a <see cref="Disc"/> in cells (<see cref="MaxAcross"/>).</summary>
    public const int MaxDiscRadius = (MaxAcross - 1) / 2;

    /// <summary>Whether <paramref name="box"/> is wider or taller than any world.</summary>
    public static bool WiderThanTheWorld(CellBox box) => box.SizeX > MaxAcross || box.SizeY > MaxAcross || box.SizeZ > MaxAcross;

    /// <summary>The box around a <see cref="Disc"/>.</summary>
    public static CellBox DiscBounds(CellPos centre, int radius)
    {
        int size = checked(2 * radius + 1);
        _ = checked(centre.X + radius + 1);
        _ = checked(centre.Z + radius + 1);
        int bottom = Bottom(centre.Y, radius);
        return new CellBox(checked(centre.X - radius), bottom, checked(centre.Z - radius), size, checked(centre.Y + radius + 1 - bottom), size);
    }

    /// <summary>The lowest cell <paramref name="depth"/> levels below <paramref name="y"/>. The world's cells begin at 0 and
    /// Kiln refuses a whole column that reaches lower, so a deep area ends there.</summary>
    internal static int Bottom(int y, int depth) => y > 0 ? Math.Max(0, y - depth) : checked(y - depth);

    /// <summary>A round area around <paramref name="centre"/>: the columns within <paramref name="radius"/> cells (as
    /// <c>//fill</c> counts them), from <paramref name="radius"/> cells below the centre (not below the world) to as many
    /// above. One span per row, worked out when it is asked for.</summary>
    public static IReadOnlyList<CellBox> Disc(CellPos centre, int radius)
    {
        var box = DiscBounds(centre, radius);
        return new Rows(box.SizeZ, i =>
        {
            int dz = i - radius;
            // The square root lands on the row's last column or next to it; the shared test decides.
            int dx = (int)Math.Sqrt((double)radius * radius + radius - (double)dz * dz);
            while (dx < radius && Tools.FloodFill.InRadius(dx + 1, dz, radius)) dx++;
            while (dx > 0 && !Tools.FloodFill.InRadius(dx, dz, radius)) dx--;
            return new CellBox(centre.X - dx, box.Y, centre.Z + dz, 2 * dx + 1, box.SizeY, 1);
        });
    }

    /// <summary>Spans worked out from their number, so an area with very many rows is never listed.</summary>
    private sealed class Rows(int count, Func<int, CellBox> at) : IReadOnlyList<CellBox>
    {
        public int Count => count;

        public CellBox this[int index] => (uint)index < (uint)count ? at(index) : throw new ArgumentOutOfRangeException(nameof(index));

        public IEnumerator<CellBox> GetEnumerator()
        {
            for (int i = 0; i < count; i++) yield return at(i);
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>How many columns the spans cover, each counted once. Spans listed row by row (all of this class's are) are
    /// counted in one pass.</summary>
    public static int Columns(IReadOnlyList<CellBox> spans)
    {
        long columns = 0;
        for (int i = 0; i < spans.Count; i++)
        {
            if ((i & 63) == 63) LongWork.Step();
            var s = spans[i];
            if (i > 0)
            {
                var last = spans[i - 1];
                if (SameColumn(last, s)) continue; // another run of cells in the same column
                bool after = last.SizeZ == 1 && s.SizeZ == 1 && (s.Z > last.Z || (s.Z == last.Z && s.X >= last.X + last.SizeX));
                if (!after) return Distinct(spans);
            }
            columns += (long)s.SizeX * s.SizeZ;
        }
        return (int)Math.Min(columns, int.MaxValue);
    }

    /// <summary>Whether two spans are runs of cells in one and the same column.</summary>
    internal static bool SameColumn(CellBox a, CellBox b) =>
        a.X == b.X && a.Z == b.Z && a is { SizeX: 1, SizeZ: 1 } && b is { SizeX: 1, SizeZ: 1 };

    private static int Distinct(IReadOnlyList<CellBox> spans)
    {
        var columns = new HashSet<(int X, int Z)>();
        int passed = 0;
        foreach (var s in InTurn(spans))
            for (int z = s.Z; z < s.Z + s.SizeZ; z++, LongWork.Row(ref passed, s.SizeX))
            for (int x = s.X; x < s.X + s.SizeX; x++) columns.Add((x, z));
        return columns.Count;
    }

    /// <summary>The bounds of the spans (an empty box when there are none).</summary>
    public static CellBox Bounds(IReadOnlyList<CellBox> spans)
    {
        if (spans.Count == 0) return default;
        int x0 = int.MaxValue, y0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue, z1 = int.MinValue;
        foreach (var s in InTurn(spans))
        {
            x0 = Math.Min(x0, s.X); y0 = Math.Min(y0, s.Y); z0 = Math.Min(z0, s.Z);
            x1 = Math.Max(x1, s.X + s.SizeX); y1 = Math.Max(y1, s.Y + s.SizeY); z1 = Math.Max(z1, s.Z + s.SizeZ);
        }
        return new CellBox(x0, y0, z0, x1 - x0, y1 - y0, z1 - z0);
    }

    /// <summary>What the checks go by when the spans don't fill their bounds (a round area, a hole), else null. The spans are
    /// in this class's order: by z, then x, then y.</summary>
    public static FootprintScope? ScopeOf(IReadOnlyList<CellBox> spans)
    {
        var bounds = Bounds(spans);
        long cells = 0;
        foreach (var s in InTurn(spans)) cells += s.Count;
        return cells == SafeCells.Count(bounds) ? null : new FootprintScope(new Area(spans, bounds, cells), 1);
    }

    /// <summary>far-shapes: goes over the spans: at once where there are few, else off the tick (a ball a few hundred metres across
    /// has a million).</summary>
    internal static Task<T> Over<T>(OperationContext ctx, IReadOnlyList<CellBox> spans, Func<T> work) =>
        spans.Count <= Few ? Task.FromResult(work()) : ctx.OffTick("shaper.water.columns", cancel => { LongWork.Step(cancel); return work(); });

    /// <summary>The spans one after the other, letting the runtime in now and then (<see cref="LongWork"/>): there can be millions, and
    /// one can be a row across the whole world.</summary>
    internal static IEnumerable<CellBox> InTurn(IReadOnlyList<CellBox> spans)
    {
        for (int i = 0; i < spans.Count; i++)
        {
            if ((i & 63) == 63) LongWork.Step();
            yield return spans[i];
        }
    }

    /// <summary>Spans gone over in well under a millisecond.</summary>
    internal const int Few = 20_000;

    /// <summary>The spans as a selection, for the checks only.</summary>
    private sealed class Area(IReadOnlyList<CellBox> spans, CellBox bounds, long cells) : ISelection
    {
        public SelectionShape Shape => SelectionShape.PolygonPrism; // any but a box: ask Contains
        public CellBox Bounds => bounds;
        public long CellCount => cells;

        public bool Contains(CellPos cell)
        {
            // The last span that starts at or before the cell; no other can hold it.
            int from = 0, to = spans.Count;
            while (from < to)
            {
                int middle = from + (to - from) / 2;
                var s = spans[middle];
                if ((s.Z, s.X, s.Y).CompareTo((cell.Z, cell.X, cell.Y)) <= 0) from = middle + 1;
                else to = middle;
            }
            return from > 0 && spans[from - 1].Contains(cell);
        }

        public ISelection Expand(ShaperFace face, int cells) => throw Fixed();
        public ISelection Contract(ShaperFace face, int cells) => throw Fixed();
        public ISelection Shift(CellPos delta) => throw Fixed();
        public SelectionWire ToWire() => throw Fixed();
        private static NotSupportedException Fixed() => new("A water edit's area is only checked, never changed or sent.");
    }
}

/// <summary>Kiln.Water's reasons in players' words (<c>water.reasons.*</c>, <c>water.words.*</c> in locales/en.json). The
/// overloads without a language are English. Kiln's own English reasons are matched here, not shown: they are not texts.</summary>
public static class WaterWords
{
    /// <summary>The plain words for one of Kiln's water reasons, in English.</summary>
    public static string Plain(string kilnReason) => Plain(ShaperLocale.English, kilnReason);

    /// <summary>The plain words for one of Kiln's water reasons, in <paramref name="language"/> (a player's). Unknown reasons
    /// get a general sentence (the server log keeps Kiln's own words).</summary>
    public static string Plain(string? language, string kilnReason)
    {
        string r = kilnReason.Trim();
        if (r.Length == 0) return "";
        bool Has(string s) => r.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("pass InBases") || Has("inside a base")) return ShaperLocale.In(language, "water.reasons.in_base");
        if (Has("may not edit that base")) return ShaperLocale.In(language, "water.reasons.base_cant_build");
        if (Has("protected zone")) return ShaperLocale.In(language, "water.reasons.protected_zone");
        if (Has("mapping is unavailable") || Has("checks are unavailable"))
            return ShaperLocale.In(language, "water.reasons.checks_unavailable");
        if (Has("outside the voxel grid") || Has("outside the water area") || Has("outside the grid")) return ShaperLocale.In(language, "water.past_edge");
        if (Has("water is off")) return ShaperKilnVersion.WaterNeedsIn(language);
        if (Has("isn't loaded") || Has("aren't loaded") || Has("not loaded")) return ShaperLocale.In(language, "water.reasons.not_loaded");
        if (Has("not ready yet")) return ShaperLocale.In(language, "water.reasons.not_ready");
        if (Has("budget is spent")) return ShaperLocale.In(language, "water.reasons.busy");
        if (Has("ran out of room")) return ShaperLocale.In(language, "water.reasons.no_room");
        if (Has("server stopped") || Has("mod unloaded")) return ShaperLocale.In(language, "water.reasons.server_stopped");
        // Kiln.Water's only "canceled" is a Build.Editing veto: another mod said no. Shaper's own cancel is said elsewhere.
        if (Has("canceled")) return ShaperLocale.In(language, "water.reasons.another_mod");
        // A Kiln that still caps the height (before kw-nolimits) says how tall it takes: pass that on (Kiln's own words).
        if (Has("cells tall")) return KilnSentence(language, r);
        return ShaperLocale.In(language, "water.reasons.refused_part");
    }

    /// <summary>Kiln's own words as a sentence, without the technical notes in brackets.</summary>
    private static string KilnSentence(string? language, string reason)
    {
        int note = reason.IndexOf(" (", StringComparison.Ordinal);
        string text = (note > 0 ? reason[..note] : reason).Trim().TrimEnd('.');
        return text.Length == 0 ? ShaperLocale.In(language, "water.reasons.refused_part") : char.ToUpperInvariant(text[0]) + text[1..] + ".";
    }

    /// <summary>Kiln's undo reason as a sentence, in English.</summary>
    public static string Sentence(string kilnReason) => Sentence(ShaperLocale.English, kilnReason);

    /// <summary>Kiln's undo reason as a sentence: Kiln's own plain words ("some water had flowed or drained away since"),
    /// each technical part turned into players' words in <paramref name="language"/>.</summary>
    public static string Sentence(string? language, string kilnReason)
    {
        // "N cells changed since and were left alone": the undo reply already counts those cells.
        var parts = kilnReason.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !p.Contains("cells changed since", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Equals("some water had flowed or drained away since, or could not be restored", StringComparison.OrdinalIgnoreCase)
                ? ShaperLocale.In(language, "water.reasons.flowed_away")
                : Operations.UndoObjectWords.SentenceIn(language, p) is { } objects ? objects // a paste with water and objects
                : Operations.UndoObjectWords.IsRest(p) ? ""
                : IsPlain(p) ? Capital(p) : Plain(language, p)).Where(p => p.Length > 0).Distinct().ToArray();
        return string.Join(" ", parts.Select(p => p.EndsWith('.') ? p : p + "."));
    }

    private static bool IsPlain(string p) =>
        p.Contains("flowed", StringComparison.OrdinalIgnoreCase) || p.Contains("drained", StringComparison.OrdinalIgnoreCase) ||
        p.Contains("left alone", StringComparison.OrdinalIgnoreCase) || p.Contains("could not be put back", StringComparison.OrdinalIgnoreCase) ||
        p.Contains("could not be removed", StringComparison.OrdinalIgnoreCase);

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>"about 412 cells of water" (whole cells; "less than a cell" below one), in English.</summary>
    public static string Volume(double cells) => Volume(ShaperLocale.English, cells);

    /// <summary>"about 412 cells of water" (whole cells; "less than a cell" below one), in <paramref name="language"/>.</summary>
    public static string Volume(string? language, double cells)
    {
        if (cells <= 0) return ShaperLocale.In(language, "water.words.no_water");
        if (cells < 1) return ShaperLocale.In(language, "water.words.less_than_a_cell");
        double n = Math.Round(cells);
        return n == 1 ? ShaperLocale.In(language, "water.words.volume_one", n) : ShaperLocale.In(language, "water.words.volume_other", n);
    }

    /// <summary>"412 columns", in English.</summary>
    public static string Columns(int n) => Columns(ShaperLocale.English, n);

    /// <summary>"412 columns", in <paramref name="language"/>.</summary>
    public static string Columns(string? language, int n) =>
        n == 1 ? ShaperLocale.In(language, "water.words.columns_one", n) : ShaperLocale.In(language, "water.words.columns_other", n);
}
