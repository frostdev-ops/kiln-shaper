namespace KilnShaper.Core.Selections;

/// <summary>The free curve: the cells the wand swept while held, thinned to a few points the smooth curve then passes through.
/// Aim jitter (a cell up or sideways on rough ground) and points bunched while the aim stood still are dropped; corners and
/// bends are kept.</summary>
public static class CurveFreehand
{
    /// <summary>How far (cells) a dropped cell may lie from the thinned path.</summary>
    public const double DefaultTolerance = 1.5;

    /// <summary>The least spacing (cells) between two kept points, the last point aside.</summary>
    public const double DefaultSpacing = 2;

    /// <summary>Thins a swept path: drops repeats, then cells closer than <paramref name="spacing"/> to the last one kept,
    /// then (Ramer-Douglas-Peucker) every cell within <paramref name="tolerance"/> of the line between its kept neighbours.
    /// The first and last cells always stay. With more than <paramref name="maxPoints"/> left, the tolerance grows until
    /// they fit. Every cell returned is one of <paramref name="path"/>'s, in order.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxPoints"/> below 2, or a tolerance or spacing that is
    /// negative or not a number.</exception>
    public static IReadOnlyList<CellPos> Thin(IReadOnlyList<CellPos> path, double tolerance = DefaultTolerance, double spacing = DefaultSpacing,
        int maxPoints = Curve.MaxPoints)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (maxPoints < 2) throw new ArgumentOutOfRangeException(nameof(maxPoints));
        if (!double.IsFinite(tolerance) || tolerance < 0) throw new ArgumentOutOfRangeException(nameof(tolerance));
        if (!double.IsFinite(spacing) || spacing < 0) throw new ArgumentOutOfRangeException(nameof(spacing));
        var spaced = new List<CellPos>(Math.Min(path.Count, 4096));
        foreach (var p in path)
            if (spaced.Count == 0 || p != spaced[^1] && Distance2(p, spaced[^1]) >= spacing * spacing) spaced.Add(p);
        // The last cell swept always ends the path (it may have been dropped as too close to the one before it).
        if (path.Count > 0 && spaced[^1] != path[^1])
        {
            if (spaced.Count > 1 && Distance2(path[^1], spaced[^1]) < spacing * spacing) spaced[^1] = path[^1];
            else spaced.Add(path[^1]);
        }
        if (spaced.Count <= 2) return spaced;
        var kept = Simplify(spaced, tolerance);
        while (kept.Count > maxPoints)
        {
            tolerance = Math.Max(tolerance * 1.5, 0.5);
            kept = Simplify(spaced, tolerance);
        }
        return kept;
    }

    // Ramer-Douglas-Peucker without recursion.
    private static List<CellPos> Simplify(List<CellPos> points, double tolerance)
    {
        var keep = new bool[points.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int A, int B)>();
        stack.Push((0, points.Count - 1));
        double tol2 = tolerance * tolerance;
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            if (b - a < 2) continue;
            int far = -1;
            double farD = tol2;
            for (int i = a + 1; i < b; i++)
            {
                double d = SegmentDistance2(points[i], points[a], points[b]);
                if (d > farD) { farD = d; far = i; }
            }
            if (far < 0) continue;
            keep[far] = true;
            stack.Push((a, far));
            stack.Push((far, b));
        }
        var result = new List<CellPos>();
        for (int i = 0; i < points.Count; i++) if (keep[i]) result.Add(points[i]);
        return result;
    }

    private static double Distance2(CellPos a, CellPos b) =>
        Sq((double)a.X - b.X) + Sq((double)a.Y - b.Y) + Sq((double)a.Z - b.Z);

    private static double SegmentDistance2(CellPos p, CellPos a, CellPos b)
    {
        double dx = (double)b.X - a.X, dy = (double)b.Y - a.Y, dz = (double)b.Z - a.Z;
        double len2 = dx * dx + dy * dy + dz * dz;
        double px = (double)p.X - a.X, py = (double)p.Y - a.Y, pz = (double)p.Z - a.Z;
        double u = len2 <= 0 ? 0 : Math.Clamp((px * dx + py * dy + pz * dz) / len2, 0, 1);
        return Sq(px - u * dx) + Sq(py - u * dy) + Sq(pz - u * dz);
    }

    private static double Sq(double v) => v * v;
}
