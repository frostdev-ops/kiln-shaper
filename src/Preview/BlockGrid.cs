using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;

namespace KilnShaper.Preview;

/// <summary>The block grid of the marked area, or of the next corner's ghost: a level grid on the surface the player builds on, its
/// middle in gold with a post and a diamond, and the far walls. One square is one cell. Squares too flat to tell apart would melt into
/// a sheet, so single cells are drawn only near the eye, every 8th line farther out and every 64th beyond that; the border and the
/// middle always run all the way. At most 400 lines and no allocations: the render thread draws it every frame. Its look is in
/// <see cref="TargetLook"/>.</summary>
public static class BlockGrid
{
    /// <summary>The switch's key in <c>kiln-shaper-client.json</c> (<see cref="ShaperClientSettings.ShowBlockGrid"/>).</summary>
    public const string SettingKey = "showBlockGrid";

    /// <summary>Saves the player's switch in the client settings file (tick thread). False with <paramref name="error"/> in plain
    /// words when it could not be saved.</summary>
    public static bool SaveSetting(ConfigFile? config, bool show, out string error)
    {
        if (config is null)
        {
            error = ShaperLocale.Get("panel.settings.file_not_loaded");
            return false;
        }
        return config.TrySet(SettingKey, show, out error);
    }

    /// <summary>Which lines a view's grid drew last, so that they don't come and go at every step of the player. One for each grid
    /// that is drawn; it never has to be cleared.</summary>
    public struct Memory
    {
        internal Patch Cells, Eights, Far;
    }

    /// <summary>The part of the level grid that shows one layer of lines, by their numbers (<see cref="Side"/>).</summary>
    internal struct Patch
    {
        public (int From, int To) X, Z;
    }

    // One side of the area. Its lines are numbered from the middle outwards, -Half and Half are the borders: both halves look the same,
    // whatever is left out. An even side has one middle line; an odd one has a middle cell, with a line on each side of it.
    private readonly struct Side(double min, int size, double cell)
    {
        private readonly int middleCell = size & 1;
        public readonly int Half = size / 2;
        public readonly double Cell = cell;
        public bool Odd => middleCell != 0;

        /// <summary>Where line <paramref name="n"/> is; the middle's two lines are 0 and, <paramref name="after"/> the cell, 0.</summary>
        public double At(int n, bool after) => min + (Half + (double)n + (after ? middleCell : 0)) * Cell;

        /// <summary>The line's number at a place, with a fraction.</summary>
        public double Number(double at)
        {
            double n = (at - min) / Cell - Half;
            return n > 0 ? Math.Max(0, n - middleCell) : n;
        }

        /// <summary>How many upright lines a wall along this side has, the box's own edges left out.</summary>
        public int Uprights(int step) => 1 + middleCell + 2 * (Math.Max(0, Half - 1) / step);
    }

    /// <summary>Whether the eye is near enough to the area for its grid to stay while the player builds by hand.</summary>
    public static bool Near(WorldPosition eye, ShaperGrid grid, CellBox box)
    {
        var (min, max) = grid.Corners(box);
        return Distance(eye, min, max) <= TargetLook.GridHandRange;
    }

    /// <summary>Draws the grid of <paramref name="box"/> as <paramref name="eye"/> sees it. It lies on the area's lowest layer: a click on
    /// the ground marks the ground's own cell. With <paramref name="snapToFace"/> the clicked cell is the one above the ground, so it
    /// lies at the area's bottom.</summary>
    public static void Draw(WorldCanvas w, ShaperGrid grid, CellBox box, WorldPosition eye, bool walls, bool snapToFace, ref Memory memory)
    {
        var (min, max) = grid.Corners(box);
        int under = snapToFace ? 0 : 1;
        double y = min.Y + under * grid.CellSize;
        Side x = new(min.X, box.SizeX, grid.CellSize), z = new(min.Z, box.SizeZ, grid.CellSize);
        if (walls) Walls(w, x, z, min, max, y, box.SizeY - under, eye);

        const int every = TargetLook.GridEvery;
        double away = Distance(eye, min with { Y = y }, max with { Y = y });
        Layer(w, x, z, y, eye, away, 1, every, TargetLook.GridMostCells, TargetLook.GridAlpha, TargetLook.GridLine, ref memory.Cells);
        Layer(w, x, z, y, eye, away, every, every * every, TargetLook.GridMostEights, TargetLook.GridEighthAlpha, TargetLook.GridEighthLine, ref memory.Eights);
        Layer(w, x, z, y, eye, away, every * every, int.MaxValue, TargetLook.GridMostFar, TargetLook.GridEighthAlpha, TargetLook.GridEighthLine, ref memory.Far);

        Border(w, true, z, x, y);
        Border(w, false, x, z, y);
        Middle(w, true, z, x, y);
        Middle(w, false, x, z, y);
        double midX = (min.X + max.X) / 2, midZ = (min.Z + max.Z) / 2;
        w.Line(new(midX, min.Y, midZ), new(midX, max.Y, midZ), TargetLook.Fade(TargetLook.Gold, TargetLook.GridPostAlpha), TargetLook.GridPostLine);
        w.Marker(new(midX, y, midZ), TargetLook.Gold, TargetLook.GridDiamond, MarkerShape.Diamond);
    }

    // ---- the level grid ----

    // Every step-th line, but for the next layer's, as far from the eye as its squares can be told apart.
    private static void Layer(WorldCanvas w, Side x, Side z, double y, WorldPosition eye, double away, int step, int next, int most,
        float alpha, float thickness, ref Patch patch)
    {
        double square = step * x.Cell * TargetLook.GridPixels, up = Math.Abs(eye.Y - y); // a square's pixels from a metre away
        float shown = Shown(square / away);
        if (!(shown > 0)) return;
        // At a flat angle a square is up / distance² of that high.
        double reach = Math.Sqrt(Math.Max(0, up * square / TargetLook.GridFlattest - up * up)) / x.Cell;
        Settle(ref patch.X, x, eye.X, reach, step, most);
        Settle(ref patch.Z, z, eye.Z, reach, step, most);
        if (patch.X.From >= patch.X.To || patch.Z.From >= patch.Z.To) return;
        var colour = TargetLook.Fade(TargetLook.GridBlue, alpha * shown);
        Lines(w, true, z, x, y, patch.Z, patch.X, step, next, colour, thickness);
        Lines(w, false, x, z, y, patch.X, patch.Z, step, next, colour, thickness);
    }

    // The lines a layer draws along one side: whole squares of the next layer, at most so many of its own.
    private static void Settle(ref (int From, int To) kept, Side side, double eye, double reach, int step, int most)
    {
        double half = most * step / 2.0, border = Math.Max(1, side.Half), n = side.Number(eye);
        double from = Math.Max(n - reach, -border), to = Math.Min(n + reach, border);
        if (to - from > 2 * half)
        {
            n = Math.Clamp(n, from + half, to - half);
            (from, to) = (n - half, n + half);
        }
        kept = from < to ? (-End(-kept.From, -from, border, step), End(kept.To, to, border, step)) : default;
    }

    // One end of them. It stays until the eye has moved most of such a square, so nothing flickers while the player walks.
    private static int End(int kept, double to, double border, int step)
    {
        double whole = step * TargetLook.GridEvery;
        if (to >= border) return (int)(Math.Ceiling(border / whole) * whole);
        return Math.Abs(to - Math.Min(kept, border)) > whole * TargetLook.GridStays ? (int)(Math.Floor(to / whole + .5) * whole) : kept;
    }

    private static void Lines(WorldCanvas w, bool alongX, Side across, Side along, double y, (int From, int To) lines, (int From, int To) length,
        int step, int next, Color colour, float thickness)
    {
        double from = along.At(Math.Max(length.From, -along.Half), length.From > 0), to = along.At(Math.Min(length.To, along.Half), length.To >= 0);
        if (from >= to) return;
        for (int n = lines.From; n <= lines.To; n += step)
            if (n % next != 0 && Math.Abs(n) < across.Half) Line(w, alongX, across.At(n, n > 0), y, from, to, colour, thickness);
    }

    // A side of one cell has no border of its own: both its edges are the middle's.
    private static void Border(WorldCanvas w, bool alongX, Side across, Side along, double y)
    {
        if (across.Half == 0) return;
        var colour = TargetLook.Fade(TargetLook.GridBlue, TargetLook.GridBorderAlpha);
        Whole(w, alongX, across.At(-across.Half, false), along, y, colour, TargetLook.GridEighthLine);
        Whole(w, alongX, across.At(across.Half, true), along, y, colour, TargetLook.GridEighthLine);
    }

    private static void Middle(WorldCanvas w, bool alongX, Side across, Side along, double y)
    {
        var colour = TargetLook.Fade(TargetLook.Gold, TargetLook.GridMiddleAlpha);
        Whole(w, alongX, across.At(0, false), along, y, colour, TargetLook.GridMiddleLine);
        if (across.Odd) Whole(w, alongX, across.At(0, true), along, y, colour, TargetLook.GridMiddleLine);
    }

    private static void Whole(WorldCanvas w, bool alongX, double at, Side along, double y, Color colour, float thickness) =>
        Line(w, alongX, at, y, along.At(-along.Half, false), along.At(along.Half, true), colour, thickness);

    private static void Line(WorldCanvas w, bool alongX, double at, double y, double from, double to, Color colour, float thickness) =>
        w.Line(alongX ? new(from, y, at) : new(at, y, from), alongX ? new(to, y, at) : new(at, y, to), colour, thickness);

    // ---- the walls ----

    // The walls the eye sees from inside, all with the same squares: single cells on a small area, else every 8th line (64th, ...).
    private static void Walls(WorldCanvas w, Side x, Side z, WorldPosition min, WorldPosition max, double y, int rows, WorldPosition eye)
    {
        int step = 1;
        while (2 * (x.Uprights(step) + z.Uprights(step)) + 4 * (Math.Max(0, rows - 1) / step) > TargetLook.GridWallLines) step *= TargetLook.GridEvery;
        float shown = Shown(step * x.Cell * TargetLook.GridPixels / Distance(eye, min, max));
        if (eye.Z > min.Z) Wall(w, true, min.Z, x, min.Y, max.Y, y, rows, step, shown);
        if (eye.Z < max.Z) Wall(w, true, max.Z, x, min.Y, max.Y, y, rows, step, shown);
        if (eye.X > min.X) Wall(w, false, min.X, z, min.Y, max.Y, y, rows, step, shown);
        if (eye.X < max.X) Wall(w, false, max.X, z, min.Y, max.Y, y, rows, step, shown);
    }

    private static void Wall(WorldCanvas w, bool alongX, double at, Side along, double bottom, double top, double y, int rows, int step, float shown)
    {
        Color plain = TargetLook.Fade(TargetLook.GridBlue, TargetLook.GridWallAlpha * shown),
            eighth = TargetLook.Fade(TargetLook.GridBlue, TargetLook.GridWallEighthAlpha * shown),
            gold = TargetLook.Fade(TargetLook.Gold, TargetLook.GridWallMiddleAlpha);
        if (shown > 0)
        {
            for (int n = step; n < rows; n += step)
                Whole(w, alongX, at, along, y + n * along.Cell, n % TargetLook.GridEvery == 0 ? eighth : plain, TargetLook.GridLine);
            for (int n = step; n < along.Half; n += step)
            {
                var colour = n % TargetLook.GridEvery == 0 ? eighth : plain;
                Upright(w, alongX, at, along.At(-n, false), bottom, top, colour, TargetLook.GridLine);
                Upright(w, alongX, at, along.At(n, true), bottom, top, colour, TargetLook.GridLine);
            }
        }
        Upright(w, alongX, at, along.At(0, false), bottom, top, gold, TargetLook.GridWallMiddleLine);
        if (along.Odd) Upright(w, alongX, at, along.At(0, true), bottom, top, gold, TargetLook.GridWallMiddleLine);
    }

    private static void Upright(WorldCanvas w, bool alongX, double wall, double at, double bottom, double top, Color colour, float thickness) =>
        w.Line(alongX ? new(at, bottom, wall) : new(wall, bottom, at), alongX ? new(at, top, wall) : new(wall, top, at), colour, thickness);

    // ---- maths ----

    // How strong lines are whose nearest square is this many pixels wide: they fade in and out instead of jumping.
    private static float Shown(double pixels) =>
        (float)Math.Clamp((pixels - TargetLook.GridGone) / (TargetLook.GridFull - TargetLook.GridGone), 0, 1);

    private static double Distance(WorldPosition eye, WorldPosition min, WorldPosition max)
    {
        double x = eye.X - Math.Clamp(eye.X, min.X, max.X), y = eye.Y - Math.Clamp(eye.Y, min.Y, max.Y), z = eye.Z - Math.Clamp(eye.Z, min.Z, max.Z);
        return Math.Sqrt(x * x + y * y + z * z);
    }
}
