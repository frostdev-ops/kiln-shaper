using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;

namespace KilnShaper.Preview;

/// <summary>Which vertical walls of a marked box the camera sees from inside (the far walls).</summary>
[Flags]
public enum WallSides
{
    None = 0,
    West = 1,
    East = 2,
    North = 4,
    South = 8,
    All = West | East | North | South,
}

/// <summary>Pure geometry and allocation-free drawing of the block grid inside a marked area (or corner ghost): a level grid
/// on the build surface, gold middle lines with an upright centre post and diamond, and faint far walls while the area itself
/// is shown. Visual constants live in <see cref="TargetLook"/>.</summary>
public static class BlockGrid
{
    /// <summary>The switch's key in <c>kiln-shaper-client.json</c> (<see cref="ShaperClientSettings.ShowBlockGrid"/>).</summary>
    public const string SettingKey = "showBlockGrid";

    /// <summary>Saves the player's switch in the client settings file (tick thread only). False with <paramref name="error"/>
    /// in plain words when it could not be saved.</summary>
    public static bool SaveSetting(ConfigFile? config, bool show, out string error)
    {
        if (config is null)
        {
            error = ShaperLocale.Get("panel.settings.file_not_loaded");
            return false;
        }
        return config.TrySet(SettingKey, show, out error);
    }

    /// <summary>Per-view step memory so the grid does not flicker between two steps right at a distance limit. Render thread,
    /// value type (zero heap allocation).</summary>
    public struct StepMemory
    {
        private CellBox lastBox;
        private bool lastWalls, hasLast;
        private int lastStep;

        /// <summary>Returns the step for this frame, remembering it for hysteresis on the next frame.</summary>
        public int Next(CellBox box, double cellSize, double distance, bool walls, bool snapToFace)
        {
            int prev = hasLast && box == lastBox && walls == lastWalls ? lastStep : 0;
            int step = Step(box, cellSize, distance, walls, snapToFace, prev);
            (lastBox, lastWalls, hasLast, lastStep) = (box, walls, true, step);
            return step;
        }

        /// <summary>Forgets the remembered step (when the grid hides).</summary>
        public void Reset() => hasLast = false;
    }

    /// <summary>Cell offset above <c>min.Y</c> where the level grid sits: 0 with <paramref name="snapToFace"/> (the clicked cell
    /// is above the ground), else 1 (on top of the lowest layer of cells, never above <paramref name="sizeY"/>).</summary>
    public static int LevelOffset(int sizeY, bool snapToFace) =>
        sizeY <= 0 || snapToFace ? 0 : Math.Min(1, sizeY);

    /// <summary>World Y of the level grid: on top of the lowest layer (<c>min.Y + cellSize</c>), or at <c>min.Y</c> with
    /// <paramref name="snapToFace"/>, never above <paramref name="max"/>'s Y.</summary>
    public static double LevelY(WorldPosition min, WorldPosition max, double cellSize, bool snapToFace) =>
        Math.Min(max.Y, snapToFace ? min.Y : min.Y + cellSize);

    /// <summary>Euclidean distance in metres from <paramref name="eye"/> to the nearest point of the box (0 when inside;
    /// positive infinity for non-finite coordinates).</summary>
    public static double DistanceToBox(WorldPosition eye, WorldPosition min, WorldPosition max)
    {
        if (!Finite(eye) || !Finite(min) || !Finite(max)) return double.PositiveInfinity;
        double dx = eye.X < min.X ? min.X - eye.X : eye.X > max.X ? eye.X - max.X : 0;
        double dy = eye.Y < min.Y ? min.Y - eye.Y : eye.Y > max.Y ? eye.Y - max.Y : 0;
        double dz = eye.Z < min.Z ? min.Z - eye.Z : eye.Z > max.Z ? eye.Z - max.Z : 0;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>Whether <paramref name="eye"/> is within <see cref="TargetLook.GridOutOfModeRange"/> (64 m) of the area, so the
    /// grid stays visible while building by hand outside Shaper mode.</summary>
    public static bool InOutOfModeRange(WorldPosition eye, WorldPosition min, WorldPosition max) =>
        DistanceToBox(eye, min, max) <= TargetLook.GridOutOfModeRange;

    /// <summary>Which vertical walls the camera sees from inside: East when eye is west of <c>max.X</c>, West when east of
    /// <c>min.X</c>, South when north of <c>max.Z</c>, North when south of <c>min.Z</c>. All four when inside.</summary>
    public static WallSides VisibleWalls(WorldPosition eye, WorldPosition min, WorldPosition max)
    {
        if (!Finite(eye) || !Finite(min) || !Finite(max)) return WallSides.None;
        var sides = WallSides.None;
        if (eye.X > min.X) sides |= WallSides.West;
        if (eye.X < max.X) sides |= WallSides.East;
        if (eye.Z > min.Z) sides |= WallSides.North;
        if (eye.Z < max.Z) sides |= WallSides.South;
        return sides;
    }

    /// <summary>The cell offset(s) of the gold middle line(s) along an axis of <paramref name="size"/> cells. Even: one line at
    /// <c>size / 2</c> (<c>Low == High</c>). Odd: both sides of the middle cell (<c>size / 2</c> and <c>size / 2 + 1</c>).</summary>
    public static (int Low, int High) Middle(int size)
    {
        if (size <= 0) return (0, 0);
        int half = size / 2;
        return (size & 1) == 0 ? (half, half) : (half, half + 1);
    }

    /// <summary>How many stepped lines fit strictly between the middle and one border along an axis of <paramref name="size"/>
    /// cells. Equal on both sides of the middle (symmetrical).</summary>
    public static int OutwardCount(int size, int step)
    {
        if (size <= 1 || step <= 0) return 0;
        int midLow = size / 2;
        return midLow > 1 ? (midLow - 1) / step : 0;
    }

    /// <summary>Total lines drawn along one axis of the level grid (borders, middle line(s) and outward stepped lines).</summary>
    public static int AxisLines(int size, int step)
    {
        if (size <= 0 || step <= 0) return 0;
        if (size == 1) return 2;
        int midCount = (size & 1) == 0 ? 1 : 2;
        return 2 + midCount + 2 * OutwardCount(size, step);
    }

    /// <summary>Vertical lines drawn on a wall spanning <paramref name="size"/> cells: interior middle and stepped lines (for a
    /// 1-cell-wide wall, its two middle edges).</summary>
    public static int WallVerticalLines(int size, int step)
    {
        if (size <= 0 || step <= 0) return 0;
        if (size == 1) return 2;
        int midCount = (size & 1) == 0 ? 1 : 2;
        return midCount + 2 * OutwardCount(size, step);
    }

    /// <summary>Interior horizontal lines drawn on a wall above the level grid (strictly between the level grid and the top).</summary>
    public static int WallHorizontalLines(int sizeY, int step, bool snapToFace)
    {
        if (sizeY <= 1 || step <= 0) return 0;
        int span = sizeY - LevelOffset(sizeY, snapToFace);
        return span > 1 ? (span - 1) / step : 0;
    }

    /// <summary>Exact number of line segments <see cref="Draw"/> emits for these inputs (level grid, centre post and chosen walls).</summary>
    public static int LineCount(CellBox box, int step, WallSides walls, bool snapToFace)
    {
        if (box.SizeX <= 0 || box.SizeY <= 0 || box.SizeZ <= 0 || step <= 0) return 0;
        int lines = AxisLines(box.SizeX, step) + AxisLines(box.SizeZ, step) + 1;
        if (walls != WallSides.None)
        {
            int h = WallHorizontalLines(box.SizeY, step, snapToFace);
            int vx = WallVerticalLines(box.SizeX, step);
            int vz = WallVerticalLines(box.SizeZ, step);
            if ((walls & WallSides.North) != 0) lines += vx + h;
            if ((walls & WallSides.South) != 0) lines += vx + h;
            if ((walls & WallSides.West) != 0) lines += vz + h;
            if ((walls & WallSides.East) != 0) lines += vz + h;
        }
        return lines;
    }

    /// <summary>Smallest power-of-two step (1, 2, 4, 8, ...) where (a) the whole grid with its walls stays at or under
    /// <see cref="TargetLook.GridMaxLines"/> and (b) one square at <paramref name="distance"/> is at least
    /// <see cref="TargetLook.GridMinPixels"/>. With <paramref name="previousStep"/> larger than the new step, waits until
    /// comfortably closer (<see cref="TargetLook.GridStepHysteresis"/>) before stepping down.</summary>
    public static int Step(CellBox box, double cellSize, double distance, bool walls, bool snapToFace, int previousStep = 0)
    {
        if (box.SizeX <= 0 || box.SizeY <= 0 || box.SizeZ <= 0) return 1;
        if (!double.IsFinite(cellSize) || cellSize <= 0) cellSize = ShaperGrid.Default.CellSize;
        double d = double.IsFinite(distance) && distance > 0 ? distance : 0;
        double pxAt1 = cellSize * TargetLook.GridPixelsAtOneMetre;
        double needPx = d * TargetLook.GridMinPixels;
        // Budget against all four walls whenever walls are enabled so crossing a wall plane never flickers the step and
        // drawn lines never exceed GridMaxLines even from inside the box.
        var budgetWalls = walls ? WallSides.All : WallSides.None;
        int step = 1;
        while (step < (1 << 30) && (LineCount(box, step, budgetWalls, snapToFace) > TargetLook.GridMaxLines || step * pxAt1 < needPx))
            step <<= 1;

        if (previousStep > step && (previousStep & (previousStep - 1)) == 0)
        {
            double shrink = pxAt1 * (1.0 - TargetLook.GridStepHysteresis);
            while (step < previousStep && step * shrink < needPx) step <<= 1;
        }
        return step;
    }

    /// <summary>Draws the block grid for <paramref name="box"/> on <paramref name="w"/> using <paramref name="memory"/> for
    /// step hysteresis. Zero heap allocations. Returns the chosen step (0 if <paramref name="box"/> is empty).</summary>
    public static int Draw(WorldCanvas w, ShaperGrid grid, CellBox box, WorldPosition eye, bool walls, bool snapToFace, ref StepMemory memory)
    {
        if (box.SizeX <= 0 || box.SizeY <= 0 || box.SizeZ <= 0 || !double.IsFinite(grid.CellSize) || grid.CellSize <= 0) return 0;
        var (min, max) = grid.Corners(box);
        double distance = DistanceToBox(eye, min, max);
        int step = memory.Next(box, grid.CellSize, distance, walls, snapToFace);
        DrawAtStep(w, grid, box, min, max, eye, walls, snapToFace, step);
        return step;
    }

    /// <summary>Stateless overload (no hysteresis memory). Zero heap allocations.</summary>
    public static int Draw(WorldCanvas w, ShaperGrid grid, CellBox box, WorldPosition eye, bool walls, bool snapToFace, int previousStep = 0)
    {
        if (box.SizeX <= 0 || box.SizeY <= 0 || box.SizeZ <= 0 || !double.IsFinite(grid.CellSize) || grid.CellSize <= 0) return 0;
        var (min, max) = grid.Corners(box);
        double distance = DistanceToBox(eye, min, max);
        int step = Step(box, grid.CellSize, distance, walls, snapToFace, previousStep);
        DrawAtStep(w, grid, box, min, max, eye, walls, snapToFace, step);
        return step;
    }

    private static void DrawAtStep(WorldCanvas w, ShaperGrid grid, CellBox box, WorldPosition min, WorldPosition max, WorldPosition eye,
        bool walls, bool snapToFace, int step)
    {
        double cell = grid.CellSize;
        double levelY = LevelY(min, max, cell, snapToFace);
        int levelOff = LevelOffset(box.SizeY, snapToFace);
        bool hasMajor = step < TargetLook.GridMajorEvery;

        // 1. Far walls first (faintest), never a ceiling.
        if (walls)
        {
            var visible = VisibleWalls(eye, min, max);
            if (visible != WallSides.None)
            {
                var wallRegular = TargetLook.Fade(TargetLook.GridBlue, TargetLook.GridWallAlpha);
                var wallMajor = TargetLook.Fade(TargetLook.GridBlue, TargetLook.GridWallMajorAlpha);
                var wallMiddle = TargetLook.Fade(TargetLook.Gold, TargetLook.GridWallMiddleAlpha);
                if ((visible & WallSides.North) != 0)
                    DrawWallAlongX(w, min, max, min.Z, box.SizeX, box.SizeY, levelOff, cell, step, hasMajor, wallRegular, wallMajor, wallMiddle);
                if ((visible & WallSides.South) != 0)
                    DrawWallAlongX(w, min, max, max.Z, box.SizeX, box.SizeY, levelOff, cell, step, hasMajor, wallRegular, wallMajor, wallMiddle);
                if ((visible & WallSides.West) != 0)
                    DrawWallAlongZ(w, min, max, min.X, box.SizeZ, box.SizeY, levelOff, cell, step, hasMajor, wallRegular, wallMajor, wallMiddle);
                if ((visible & WallSides.East) != 0)
                    DrawWallAlongZ(w, min, max, max.X, box.SizeZ, box.SizeY, levelOff, cell, step, hasMajor, wallRegular, wallMajor, wallMiddle);
            }
        }

        // 2. Level grid: regular lines, then every-8th lines, then border, then gold middle lines.
        var regular = TargetLook.Fade(TargetLook.GridBlue, TargetLook.GridLevelAlpha);
        var major = TargetLook.Fade(TargetLook.GridBlue, TargetLook.GridMajorAlpha);
        var border = TargetLook.Fade(TargetLook.GridBlue, TargetLook.GridBorderAlpha);
        var middle = TargetLook.Fade(TargetLook.Gold, TargetLook.GridMiddleAlpha);

        var (mxLow, mxHigh) = Middle(box.SizeX);
        var (mzLow, mzHigh) = Middle(box.SizeZ);

        // Regular and major lines along X (parallel to Z) and along Z (parallel to X).
        DrawLevelSteppedX(w, min, max, levelY, mxLow, mxHigh, cell, step, hasMajor, majorPass: false, regular, TargetLook.GridLine);
        DrawLevelSteppedZ(w, min, max, levelY, mzLow, mzHigh, cell, step, hasMajor, majorPass: false, regular, TargetLook.GridLine);
        if (hasMajor)
        {
            DrawLevelSteppedX(w, min, max, levelY, mxLow, mxHigh, cell, step, hasMajor, majorPass: true, major, TargetLook.GridMajorLine);
            DrawLevelSteppedZ(w, min, max, levelY, mzLow, mzHigh, cell, step, hasMajor, majorPass: true, major, TargetLook.GridMajorLine);
        }

        // Border of the level grid (skipped on any axis of size 1, where both edges are gold middle lines).
        if (box.SizeX > 1)
        {
            w.Line(new(min.X, levelY, min.Z), new(min.X, levelY, max.Z), border, TargetLook.GridMajorLine);
            w.Line(new(max.X, levelY, min.Z), new(max.X, levelY, max.Z), border, TargetLook.GridMajorLine);
        }
        if (box.SizeZ > 1)
        {
            w.Line(new(min.X, levelY, min.Z), new(max.X, levelY, min.Z), border, TargetLook.GridMajorLine);
            w.Line(new(min.X, levelY, max.Z), new(max.X, levelY, max.Z), border, TargetLook.GridMajorLine);
        }

        // Gold middle lines on the level grid.
        DrawLevelX(w, min.X + mxLow * cell, levelY, min.Z, max.Z, middle, TargetLook.GridMiddleLine);
        if (mxHigh != mxLow) DrawLevelX(w, min.X + mxHigh * cell, levelY, min.Z, max.Z, middle, TargetLook.GridMiddleLine);
        DrawLevelZ(w, min.Z + mzLow * cell, levelY, min.X, max.X, middle, TargetLook.GridMiddleLine);
        if (mzHigh != mzLow) DrawLevelZ(w, min.Z + mzHigh * cell, levelY, min.X, max.X, middle, TargetLook.GridMiddleLine);

        // 3. Upright gold centre post from bottom to top, with a small gold diamond at the exact middle on the level grid.
        double midX = (min.X + max.X) * 0.5, midZ = (min.Z + max.Z) * 0.5;
        w.Line(new(midX, min.Y, midZ), new(midX, max.Y, midZ), TargetLook.Fade(TargetLook.Gold, TargetLook.GridPostAlpha), TargetLook.GridPostLine);
        w.Marker(new(midX, levelY, midZ), TargetLook.Gold, TargetLook.GridCentreDiamond, MarkerShape.Diamond);
    }

    private static void DrawLevelSteppedX(WorldCanvas w, WorldPosition min, WorldPosition max, double levelY,
        int midLow, int midHigh, double cell, int step, bool hasMajor, bool majorPass, Color color, float thickness)
    {
        for (long dist = step; dist < midLow; dist += step)
        {
            bool isMajor = hasMajor && (dist % TargetLook.GridMajorEvery) == 0;
            if (isMajor != majorPass) continue;
            DrawLevelX(w, min.X + (midLow - dist) * cell, levelY, min.Z, max.Z, color, thickness);
            DrawLevelX(w, min.X + (midHigh + dist) * cell, levelY, min.Z, max.Z, color, thickness);
        }
    }

    private static void DrawLevelSteppedZ(WorldCanvas w, WorldPosition min, WorldPosition max, double levelY,
        int midLow, int midHigh, double cell, int step, bool hasMajor, bool majorPass, Color color, float thickness)
    {
        for (long dist = step; dist < midLow; dist += step)
        {
            bool isMajor = hasMajor && (dist % TargetLook.GridMajorEvery) == 0;
            if (isMajor != majorPass) continue;
            DrawLevelZ(w, min.Z + (midLow - dist) * cell, levelY, min.X, max.X, color, thickness);
            DrawLevelZ(w, min.Z + (midHigh + dist) * cell, levelY, min.X, max.X, color, thickness);
        }
    }

    private static void DrawLevelX(WorldCanvas w, double x, double y, double minZ, double maxZ, Color color, float thickness) =>
        w.Line(new(x, y, minZ), new(x, y, maxZ), color, thickness);

    private static void DrawLevelZ(WorldCanvas w, double z, double y, double minX, double maxX, Color color, float thickness) =>
        w.Line(new(minX, y, z), new(maxX, y, z), color, thickness);

    private static void DrawWallAlongX(WorldCanvas w, WorldPosition min, WorldPosition max, double z, int sizeX, int sizeY,
        int levelOff, double cell, int step, bool hasMajor, Color regular, Color major, Color middle)
    {
        // Horizontal lines above the level grid.
        for (long y = levelOff + (long)step; y < sizeY; y += step)
        {
            bool isMajor = hasMajor && ((y - levelOff) % TargetLook.GridMajorEvery) == 0;
            double wy = min.Y + y * cell;
            w.Line(new(min.X, wy, z), new(max.X, wy, z), isMajor ? major : regular, TargetLook.GridWallLine);
        }
        // Vertical lines counted outward from the middle, then the upright middle line(s) in faint gold.
        var (midLow, midHigh) = Middle(sizeX);
        for (long dist = step; dist < midLow; dist += step)
        {
            bool isMajor = hasMajor && (dist % TargetLook.GridMajorEvery) == 0;
            var c = isMajor ? major : regular;
            double x0 = min.X + (midLow - dist) * cell, x1 = min.X + (midHigh + dist) * cell;
            w.Line(new(x0, min.Y, z), new(x0, max.Y, z), c, TargetLook.GridWallLine);
            w.Line(new(x1, min.Y, z), new(x1, max.Y, z), c, TargetLook.GridWallLine);
        }
        double xm0 = min.X + midLow * cell;
        w.Line(new(xm0, min.Y, z), new(xm0, max.Y, z), middle, TargetLook.GridWallMiddleLine);
        if (midHigh != midLow)
        {
            double xm1 = min.X + midHigh * cell;
            w.Line(new(xm1, min.Y, z), new(xm1, max.Y, z), middle, TargetLook.GridWallMiddleLine);
        }
    }

    private static void DrawWallAlongZ(WorldCanvas w, WorldPosition min, WorldPosition max, double x, int sizeZ, int sizeY,
        int levelOff, double cell, int step, bool hasMajor, Color regular, Color major, Color middle)
    {
        for (long y = levelOff + (long)step; y < sizeY; y += step)
        {
            bool isMajor = hasMajor && ((y - levelOff) % TargetLook.GridMajorEvery) == 0;
            double wy = min.Y + y * cell;
            w.Line(new(x, wy, min.Z), new(x, wy, max.Z), isMajor ? major : regular, TargetLook.GridWallLine);
        }
        var (midLow, midHigh) = Middle(sizeZ);
        for (long dist = step; dist < midLow; dist += step)
        {
            bool isMajor = hasMajor && (dist % TargetLook.GridMajorEvery) == 0;
            var c = isMajor ? major : regular;
            double z0 = min.Z + (midLow - dist) * cell, z1 = min.Z + (midHigh + dist) * cell;
            w.Line(new(x, min.Y, z0), new(x, max.Y, z0), c, TargetLook.GridWallLine);
            w.Line(new(x, min.Y, z1), new(x, max.Y, z1), c, TargetLook.GridWallLine);
        }
        double zm0 = min.Z + midLow * cell;
        w.Line(new(x, min.Y, zm0), new(x, max.Y, zm0), middle, TargetLook.GridWallMiddleLine);
        if (midHigh != midLow)
        {
            double zm1 = min.Z + midHigh * cell;
            w.Line(new(x, min.Y, zm1), new(x, max.Y, zm1), middle, TargetLook.GridWallMiddleLine);
        }
    }

    private static bool Finite(WorldPosition p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);
}
