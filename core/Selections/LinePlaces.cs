namespace KilnShaper.Core.Selections;

/// <summary>A point of a line, in metres.</summary>
public readonly record struct LinePoint(double X, double Y, double Z);

/// <summary>Where one thing stands along a line. It is measured on the level: a thing stands upright.</summary>
/// <param name="X">The middle of its foot.</param>
/// <param name="Z">The middle of its foot.</param>
/// <param name="Low">The line's lowest height under it.</param>
/// <param name="High">The line's highest height under it.</param>
/// <param name="Mid">The line's height at its middle.</param>
/// <param name="Yaw">The degrees about the upright axis that turn the world's X, its width, along the line.</param>
/// <param name="From">Where its width begins.</param>
/// <param name="To">Where its width ends.</param>
public readonly record struct LinePlace(double X, double Z, double Low, double High, double Mid, double Yaw, LinePoint From, LinePoint To);

/// <summary>The places of a row of things along a line: a wall every width of itself, with no gap, or other things with no overlap.
/// <para>A line is either straight from point to point, with a corner at every point where it turns, or bent: a smooth path, sampled
/// into short pieces, on which each thing is a chord with both ends on the path.</para></summary>
public static class LinePlaces
{
    private const double Eps = 1e-7;

    /// <summary>The most a chord turns along the path: on a tighter bend it gets shorter than the thing, which then sticks out.</summary>
    private const double MostTurn = Math.PI / 2;

    /// <summary>A path that turns this much at one point has a corner there: walls meet at it, none goes round it. (A wide curve
    /// is sampled coarsely and can turn a lot between two samples.)</summary>
    private const double Sharp = Math.PI * 2 / 9;

    /// <summary>The most chords between two <see cref="LongWork.Step"/>s: a wide one goes over hundreds of the path's points.</summary>
    private const int Chords = 64;

    /// <summary>The places of things <paramref name="width"/> wide along the line, in order. Empty: the line is too short for one.
    /// Null: there would be more than <paramref name="most"/>.</summary>
    /// <param name="points">The line's points; a closed one doesn't repeat its first.</param>
    /// <param name="bent">The points are a smooth path, not corners.</param>
    /// <param name="width">How much of the line one thing takes, in metres.</param>
    /// <param name="depth">How thick it is across the line: what two of them need at a corner.</param>
    /// <param name="gapless">No gap anywhere, they overlap as needed (walls); else they never overlap.</param>
    /// <param name="most">The most places there may be.</param>
    /// <param name="cancel">Ends the work.</param>
    /// <param name="overlap">With <paramref name="gapless"/>: how far two neighbours reach into each other at the least, and half of it
    /// how much further each goes past a corner. Not where they stand along the world's axes.</param>
    /// <param name="turned">The things' own turn out of the line, in degrees: it counts for whether they do.</param>
    public static LinePlace[]? Along(IReadOnlyList<LinePoint> points, bool closed, bool bent, double width, double depth, bool gapless, int most,
        CancellationToken cancel = default, double overlap = 0, double turned = 0)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count < 2 || !(width > 0) || !(depth >= 0) || !double.IsFinite(width) || !double.IsFinite(depth)) return [];
        // two of them never take less than half of what they do alone
        overlap = double.IsFinite(overlap) ? Math.Clamp(overlap, 0, width / 2) : 0;
        foreach (var p in points)
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)) return [];
        var path = new Path(points, closed);
        if (!(path.Length > Eps)) return [];
        // even without a corner it takes this many: said before anything is made of them
        if (path.Length / width > most + 1.0) return null;
        var made = new List<LinePlace>();
        bool fits = bent && path.Bends() ? Bent(path, width, depth, overlap, gapless, most, made, cancel)
            : Straight(path, width, depth, overlap, turned, gapless, most, made, cancel);
        return fits ? [.. made] : null;
    }

    // How far from the point of a corner the outer faces of its two sides meet, for something `depth` thick; and as far before it
    // the inner ones do. At most `most`: at a very sharp corner it would be far away.
    private static double Reach(double turn, double depth, double most) =>
        turn >= Math.PI - 1e-3 ? most : Math.Min(depth / 2 * Math.Tan(turn / 2), most);

    // Walls and floors reach past the point as far as a square corner needs, a thin wall up to a metre.
    private static double Past(double turn, double depth) => Reach(turn, depth, Math.Max(depth / 2, 1));

    // Other things keep clear of each other up to corners of 7 degrees, where the two sides are nearly one.
    private static double Clear(double turn, double depth) => Reach(turn, depth, 8 * depth);

    private static double Yaw(double x, double z)
    {
        double degrees = Math.Atan2(-z, x) * 180 / Math.PI;
        return degrees <= -180 + Eps ? 180 : Math.Abs(degrees) < Eps ? 0 : degrees;
    }

    private static double Angle((double X, double Z) a, (double X, double Z) b) => Math.Atan2(Math.Abs(a.X * b.Z - a.Z * b.X), a.X * b.X + a.Z * b.Z);

    // ---- straight from point to point ----

    private readonly record struct Run(double Start, double Length, double X, double Z);

    private static bool Straight(Path path, double width, double depth, double overlap, double turned, bool gapless, int most, List<LinePlace> made,
        CancellationToken cancel)
    {
        int looked = 0;
        var runs = new List<Run>();
        for (int i = 0; i + 1 < path.Count; i++)
        {
            double length = path.S[i + 1] - path.S[i];
            if (length <= Eps) continue;
            var (x, z) = path.Direction(i);
            // points in a row are one straight part
            if (runs.Count > 0 && Same(runs[^1], x, z)) runs[^1] = runs[^1] with { Length = runs[^1].Length + length };
            else runs.Add(new(path.S[i], length, x, z));
        }
        if (path.Closed && runs.Count > 1 && Same(runs[^1], runs[0].X, runs[0].Z))
        {
            runs[0] = runs[^1] with { Length = runs[^1].Length + runs[0].Length };
            runs.RemoveAt(runs.Count - 1);
        }
        for (int i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            bool before = i > 0 || path.Closed && runs.Count > 1, after = i < runs.Count - 1 || path.Closed && runs.Count > 1;
            double start = before ? Corner(runs[(i + runs.Count - 1) % runs.Count], run) : 0;
            double end = after ? Corner(run, runs[(i + 1) % runs.Count]) : 0;
            if (gapless)
            {
                double span = run.Length + start + end, over = Over(run);
                int n = Math.Max(1, (int)Math.Ceiling((span - over) / (width - over) - Eps));
                if (made.Count + (long)n > most) return false;
                if (n == 1)
                    // one is longer than the part: from where the line begins, to where it ends, or in the middle between two corners
                    Add(run, !before ? width / 2 : !after ? run.Length - width / 2 : (run.Length + end - start) / 2);
                else
                    for (int k = 0; k < n; k++) Add(run, width / 2 - start + k * (span - width) / (n - 1));
            }
            else
            {
                start = Math.Min(start, run.Length / 2);
                end = Math.Min(end, run.Length / 2);
                double usable = run.Length - start - end;
                double count = Math.Floor(usable / width + Eps);
                if (made.Count + count > most) return false;
                int n = (int)Math.Max(0, count);
                if (n == 0)
                {
                    if (run.Length < width / 2 - Eps) continue;
                    if (made.Count >= most) return false;
                    Add(run, run.Length / 2);
                }
                else if (n == 1) Add(run, start + usable / 2);
                else
                    for (int k = 0; k < n; k++) Add(run, start + width / 2 + k * (usable - width) / (n - 1));
            }
        }
        return true;

        double Corner(Run a, Run b)
        {
            double turn = Angle((a.X, a.Z), (b.X, b.Z));
            return gapless ? Past(turn, depth) + Math.Max(Over(a), Over(b)) / 2 : Clear(turn, depth);
        }

        double Over(Run run) => Math.Abs(Math.IEEERemainder(Yaw(run.X, run.Z) + turned, 90)) < .01 ? 0 : overlap;

        static bool Same(Run run, double x, double z) => Math.Abs(run.X * z - run.Z * x) < 1e-6 && run.X * x + run.Z * z > 0;

        void Add(Run run, double middle)
        {
            LongWork.Row(ref looked, 1, cancel, LongWork.SlowCells);
            var (x, z) = path.At(run.Start);
            LinePoint On(double along)
            {
                double on = run.Start + Math.Clamp(along, 0, run.Length);
                return new(x + run.X * along, path.HeightAt(on), z + run.Z * along);
            }
            double from = run.Start + Math.Clamp(middle - width / 2, 0, run.Length), to = run.Start + Math.Clamp(middle + width / 2, 0, run.Length);
            var centre = On(middle);
            var (low, high) = path.Heights(from, to);
            made.Add(new(centre.X, centre.Z, low, high, centre.Y, Yaw(run.X, run.Z), On(middle - width / 2), On(middle + width / 2)));
        }
    }

    // ---- on a bend ----

    /// <summary>A thing on the path: the stretch from A to B its chord spans, its middle and which way it runs.</summary>
    private readonly record struct Chord(double A, double B, double X, double Z, double Dx, double Dz, double Turn);

    private static Chord On(Path path, double a, double b, double turn)
    {
        var (ax, az) = path.At(a);
        var (bx, bz) = path.At(b);
        double dx = bx - ax, dz = bz - az, length = Math.Sqrt(dx * dx + dz * dz);
        if (length > Eps) (dx, dz) = (dx / length, dz / length);
        else (dx, dz) = path.Direction(path.SegmentAt(a));
        return new(a, b, (ax + bx) / 2, (az + bz) / 2, dx, dz, turn);
    }

    private static LinePlace Place(Path path, Chord c, double width)
    {
        double half = width / 2, middle = (c.A + c.B) / 2;
        var (low, high) = path.Heights(c.A, c.B);
        return new(c.X, c.Z, low, high, path.HeightAt(middle), Yaw(c.Dx, c.Dz),
            new(c.X - c.Dx * half, path.HeightAt(c.A), c.Z - c.Dz * half), new(c.X + c.Dx * half, path.HeightAt(c.B), c.Z + c.Dz * half));
    }

    // How far into each other two boxes reach, taken along the axis where it is least; below zero with room between them.
    private static double Overlap(Chord a, Chord b, double width, double depth)
    {
        double dx = b.X - a.X, dz = b.Z - a.Z, least = double.PositiveInfinity;
        Try(a.Dx, a.Dz);
        Try(-a.Dz, a.Dx);
        Try(b.Dx, b.Dz);
        Try(-b.Dz, b.Dx);
        return least;

        void Try(double x, double z) => least = Math.Min(least, Shadow(a, x, z) + Shadow(b, x, z) - Math.Abs(dx * x + dz * z));
        double Shadow(Chord c, double x, double z) => width / 2 * Math.Abs(c.Dx * x + c.Dz * z) + depth / 2 * Math.Abs(c.Dx * z - c.Dz * x);
    }

    // Both reach the outer face of the other: their stretches of the path overlap by the corner they make, and their boxes meet.
    private static bool Joined(Chord a, Chord b, double next, double width, double depth, double overlap)
    {
        double turn = Angle((a.Dx, a.Dz), (b.Dx, b.Dz));
        // never more than a quarter of the width each, so that placing more of them always ends it
        return a.B - next >= 2 * Math.Min(Past(turn, depth) + overlap / 2, width / 4) - Eps && Overlap(a, b, width, depth) >= -Eps;
    }

    private static bool Bent(Path path, double width, double depth, double overlap, bool gapless, int most, List<LinePlace> made, CancellationToken cancel)
    {
        if (!gapless)
        {
            var things = Spread(path, width, depth, most, cancel);
            if (things is null) return false;
            foreach (var c in things) made.Add(Place(path, c, width));
            return true;
        }
        var parts = path.BetweenCorners(Sharp, depth, overlap / 2);
        Chord first = default, last = default;
        foreach (var part in parts)
        {
            var walls = Walls(part, width, depth, overlap, most - made.Count, cancel);
            if (walls is null) return false;
            if (made.Count == 0) first = walls[0];
            else Corner(last, walls[0], Place(part, walls[0], width));
            foreach (var c in walls) made.Add(Place(part, c, width));
            last = walls[^1];
        }
        if (path.Closed && !parts[0].Closed) Corner(last, first, made[0]);
        return made.Count <= most;

        // The walls on both sides of a corner reach past its point, but one that is a chord of a bend runs a little beside it: at a very
        // sharp corner the two can miss each other. Then one more stands across, over the nearest points of both.
        void Corner(Chord a, Chord b, LinePlace next)
        {
            if (Overlap(a, b, width, depth) > .01) return;
            var ((ax, az), (bx, bz)) = Nearest(a, b, width / 2);
            double dx = bx - ax, dz = bz - az, l = Math.Sqrt(dx * dx + dz * dz);
            (dx, dz) = l > Eps ? (dx / l, dz / l) : (a.Dx, a.Dz);
            double x = (ax + bx) / 2, z = (az + bz) / 2, half = width / 2;
            var was = made[^1];
            made.Add(new(x, z, Math.Min(was.Low, next.Low), Math.Max(was.High, next.High), (was.To.Y + next.From.Y) / 2, Yaw(dx, dz),
                new(x - dx * half, was.To.Y, z - dz * half), new(x + dx * half, next.From.Y, z + dz * half)));
        }
    }

    // The two points of their middle lines that are nearest to each other.
    private static ((double X, double Z) A, (double X, double Z) B) Nearest(Chord a, Chord b, double half)
    {
        var best = double.PositiveInfinity;
        ((double, double), (double, double)) found = default;
        // two lines that don't cross are nearest at an end of one of them
        foreach (double end in new[] { -half, half })
        {
            Try(a, b, end, false);
            Try(b, a, end, true);
        }
        return found;

        void Try(Chord from, Chord on, double end, bool swapped)
        {
            double x = from.X + from.Dx * end, z = from.Z + from.Dz * end;
            double t = Math.Clamp((x - on.X) * on.Dx + (z - on.Z) * on.Dz, -half, half), ox = on.X + on.Dx * t, oz = on.Z + on.Dz * t;
            double off = (ox - x) * (ox - x) + (oz - z) * (oz - z);
            if (off >= best) return;
            (best, found) = (off, swapped ? ((ox, oz), (x, z)) : ((x, z), (ox, oz)));
        }
    }

    // As few as close the line, their starts spread evenly: the first begins where the line does and the last ends where it does.
    // Where a tight spot stays open after a few more all round, only that spot gets more.
    private static List<Chord>? Walls(Path path, double width, double depth, double overlap, int most, CancellationToken cancel)
    {
        int looked = 0;
        int least = Math.Max(path.Closed ? 2 : 1, (int)Math.Ceiling(path.Length / (width - overlap) - Eps)), enough = least + least / 8 + 3;
        double last = path.Closed ? 0 : Math.Max(0, path.Length - path.Reversed().Ahead(0, width).B);

        Chord At(double a, bool ends = false)
        {
            LongWork.Row(ref looked, 1, cancel, Chords);
            var (b, turn) = path.Ahead(a, width);
            return On(path, a, ends ? path.Length : b, turn);
        }

        // a long line isn't tried with every number: a dozen steps, each a few more
        for (int n = least, step = Math.Max(1, (enough - least) / 12); ; n = Math.Min(n + step, enough))
        {
            if (n > most) return null;
            var chords = new List<Chord>(n);
            for (int i = 0; i < n; i++)
                chords.Add(At(path.Closed ? path.Length * i / n : n == 1 ? 0 : last * i / (n - 1), !path.Closed && i == n - 1 && n > 1));
            // one alone has to reach both ends
            if (!path.Closed && n == 1 && chords[0].B < path.Length - Eps) continue;
            bool closes = true;
            for (int i = 0; closes && i + 1 < n; i++) closes = Joined(chords[i], chords[i + 1], chords[i + 1].A, width, depth, overlap);
            if (closes && path.Closed) closes = Joined(chords[^1], chords[0], chords[0].A + path.Length, width, depth, overlap);
            if (closes) return chords;
            if (n < enough) continue;

            var closed = new List<Chord>(n) { chords[0] };
            for (int i = 1; i < n; i++) Between(closed, chords[i - 1], chords[i], chords[i].A, 0);
            if (path.Closed) Between(closed, chords[^1], chords[0], chords[0].A + path.Length, 0);
            // the first one again, round the loop
            if (path.Closed) closed.RemoveAt(closed.Count - 1);
            return closed.Count > most ? null : closed;
        }

        // Adds b after a, with whatever it takes between them.
        void Between(List<Chord> into, Chord a, Chord b, double next, int halvings)
        {
            if (halvings < 8 && into.Count <= most && !Joined(a, b, next, width, depth, overlap))
            {
                double middle = (a.A + next) / 2;
                var c = At(middle);
                Between(into, a, c, middle, halvings + 1);
                Between(into, c, b, next, halvings + 1);
            }
            else into.Add(b);
        }
    }

    // As many as fit without touching the next, the room left over spread evenly between them.
    private static List<Chord>? Spread(Path path, double width, double depth, int most, CancellationToken cancel)
    {
        int looked = 0;
        var fit = Laid(0, most + 1L);
        if (fit.Count > most) return null;
        if (fit.Count == 0)
        {
            if (path.Length < width / 2 - Eps) return fit;
            if (most < 1) return null;
            var (x, z) = path.At(path.Length / 2);
            var (dx, dz) = path.Direction(path.SegmentAt(path.Length / 2));
            return [new(0, path.Length, x, z, dx, dz, 0)];
        }
        if (fit.Count == 1)
        {
            double a = path.Closed ? 0 : Math.Max(0, (path.Length - Math.Max(fit[0].B - fit[0].A, width)) / 2);
            var (b, turn) = path.Ahead(a, width);
            return [On(path, a, b, turn)];
        }
        // The room left behind the last one is shared out until less than a millimetre is left; round a loop there is a gap behind the last
        // one too. On a bend the inner corners need some room there anyway, so a wider gap moves the last one less than that: how much it
        // did is what the next step goes by.
        int gaps = path.Closed ? fit.Count : fit.Count - 1;
        double low = 0, high = path.Length / gaps, left = Left(fit, 0), rate = gaps;
        for (int i = 0; i < 16 && left >= 1e-3 && high - low > 1e-5; i++)
        {
            double gap = low + left / rate;
            if (gap >= high) gap = (low + high) / 2;
            var tried = Laid(gap, fit.Count);
            double now = tried.Count < fit.Count ? -1 : Left(tried, gap);
            if (now >= -Eps)
            {
                // a little less than it takes: a step too far costs more than one more step
                rate = Math.Clamp((left - now) / (gap - low) * 1.05, gaps / 64.0, gaps);
                (low, left, fit) = (gap, now, tried);
            }
            else high = gap;
        }
        return fit;

        double Left(List<Chord> laid, double gap) => path.Length - laid[^1].A - Takes(laid[^1]) - (path.Closed ? gap : 0);

        double Takes(Chord c) => Math.Max(c.B - c.A, width);

        Chord At(double a)
        {
            LongWork.Row(ref looked, 1, cancel, Chords);
            var (b, turn) = path.Ahead(a, width);
            return On(path, a, b, turn);
        }

        List<Chord> Laid(double gap, long stop)
        {
            var chords = new List<Chord>();
            for (double a = 0; chords.Count < stop && a < path.Length - Eps;)
            {
                var chord = At(a);
                // on a bend the inner corners need more room than the path gives: on to where the boxes are clear of each other
                if (chords.Count > 0 && Overlap(chords[^1], chord, width, depth) is var deep and > 1e-6)
                {
                    double over = a, clear = a;
                    for (double step = Math.Max(deep, .001); clear < path.Length; step *= 2)
                    {
                        clear = a + step;
                        if (Overlap(chords[^1], At(clear), width, depth) <= 1e-6) break;
                        over = clear;
                    }
                    for (int i = 0; i < 8; i++)
                    {
                        double half = (over + clear) / 2;
                        if (Overlap(chords[^1], At(half), width, depth) <= 1e-6) clear = half; else over = half;
                    }
                    chord = At(clear);
                }
                if (chord.A + Takes(chord) > path.Length + Eps) break;
                // round a loop the last one must leave the first one alone too
                if (path.Closed && chords.Count > 0 && Overlap(chord, chords[0], width, depth) > 1e-6) break;
                chords.Add(chord);
                a = chord.A + Takes(chord) + gap;
            }
            return chords;
        }
    }

    // ---- the line laid flat ----

    private sealed class Path
    {
        /// <summary>How far along the level each point is; a closed line ends with its first point again.</summary>
        public readonly double[] S;
        private readonly LinePoint[] points;

        // For each piece (from a point to the next): which way it runs, the next one with a length (-1: none), and how much the
        // path turns into that one.
        private readonly (double X, double Z)[] ways;
        private readonly int[] nexts;
        private readonly double[] turns;

        public Path(IReadOnlyList<LinePoint> line, bool closed)
        {
            Closed = closed && line.Count > 2;
            points = [.. line];
            if (Closed) points = [.. points, points[0]];
            S = new double[points.Length];
            for (int i = 1; i < points.Length; i++)
            {
                double dx = points[i].X - points[i - 1].X, dz = points[i].Z - points[i - 1].Z;
                S[i] = S[i - 1] + Math.Sqrt(dx * dx + dz * dz);
            }
            (ways, nexts, turns) = Pieces();
        }

        private Path(Path of)
        {
            Closed = of.Closed;
            points = [.. of.points.Reverse()];
            S = [.. of.S.Reverse().Select(s => of.Length - s)];
            (ways, nexts, turns) = Pieces();
        }

        private ((double X, double Z)[], int[], double[]) Pieces()
        {
            int pieces = points.Length - 1, first = -1, next = -1;
            var way = new (double X, double Z)[pieces];
            for (int i = 0; i < pieces; i++)
            {
                double dx = points[i + 1].X - points[i].X, dz = points[i + 1].Z - points[i].Z, l = Math.Sqrt(dx * dx + dz * dz);
                way[i] = l > 0 ? (dx / l, dz / l) : (1, 0);
                if (first < 0 && S[i + 1] - S[i] > Eps) first = i;
            }
            var after = new int[pieces];
            var turn = new double[pieces];
            if (Closed) next = first;
            for (int i = pieces - 1; i >= 0; i--)
            {
                after[i] = next;
                if (next >= 0) turn[i] = Angle(way[i], way[next]);
                if (S[i + 1] - S[i] > Eps) next = i;
            }
            return (way, after, turn);
        }

        public bool Closed { get; }
        public int Count => points.Length;
        public double Length => S[^1];
        public Path Reversed() => new(this);

        /// <summary>The paths between its corners, each carried on past a corner it ends at so that the two sides of one meet
        /// there, <paramref name="further"/> further than their thickness takes; the whole path when it has none.</summary>
        public List<Path> BetweenCorners(double sharp, double depth, double further)
        {
            var pieces = new List<int>();
            for (int i = 0; i + 1 < points.Length; i++)
                if (S[i + 1] - S[i] > Eps) pieces.Add(i);
            // the corners, each as the index in `pieces` of the piece that leaves it
            var corners = new List<int>();
            for (int k = Closed ? 0 : 1; k < pieces.Count; k++)
                if (Angle(Direction(pieces[(k + pieces.Count - 1) % pieces.Count]), Direction(pieces[k])) > sharp) corners.Add(k);
            if (corners.Count == 0) return [this];

            var parts = new List<Path>();
            int count = corners.Count + (Closed ? 0 : 1);
            for (int c = 0; c < count; c++)
            {
                int from = Closed ? corners[c] : c == 0 ? 0 : corners[c - 1];
                int to = Closed ? corners[(c + 1) % corners.Count] : c < corners.Count ? corners[c] : pieces.Count;
                if (to <= from) to += pieces.Count;
                var line = new List<LinePoint>();
                bool before = Closed || c > 0, after = Closed || c < corners.Count;
                int first = pieces[from % pieces.Count], end = pieces[(to - 1) % pieces.Count];
                if (before) line.Add(On(points[first], Direction(first), -Past(Turn(from), depth) - further));
                for (int k = from; k < to; k++) line.Add(points[pieces[k % pieces.Count]]);
                line.Add(points[end + 1]);
                if (after) line.Add(On(points[end + 1], Direction(end), Past(Turn(to % pieces.Count), depth) + further));
                parts.Add(new Path(line, false));
            }
            return parts;

            double Turn(int k) => Angle(Direction(pieces[(k + pieces.Count - 1) % pieces.Count]), Direction(pieces[k]));
            static LinePoint On(LinePoint p, (double X, double Z) way, double far) => new(p.X + way.X * far, p.Y, p.Z + way.Z * far);
        }

        /// <summary>Whether it turns anywhere.</summary>
        public bool Bends()
        {
            if (Closed) return true;
            (double X, double Z)? first = null;
            for (int i = 0; i + 1 < points.Length; i++)
            {
                if (S[i + 1] - S[i] <= Eps) continue;
                if (first is not { } way) first = Direction(i);
                else if (Angle(way, Direction(i)) > .005) return true;
            }
            return false;
        }

        /// <summary>The way the piece from point <paramref name="i"/> to the next runs, on the level.</summary>
        public (double X, double Z) Direction(int i) => ways[i];

        private double Wrapped(double s)
        {
            if (!Closed) return Math.Clamp(s, 0, Length);
            double at = s % Length;
            return at < 0 ? at + Length : at;
        }

        /// <summary>The piece <paramref name="s"/> is on: one with a length.</summary>
        public int SegmentAt(double s)
        {
            s = Wrapped(s);
            int low = 0, high = points.Length - 1;
            while (high - low > 1)
            {
                int half = (low + high) / 2;
                if (S[half] <= s) low = half; else high = half;
            }
            while (low > 0 && S[low + 1] - S[low] <= Eps) low--;
            while (low < points.Length - 2 && S[low + 1] - S[low] <= Eps) low++;
            return low;
        }

        private double Part(int i, double s) => S[i + 1] - S[i] <= Eps ? 0 : Math.Clamp((Wrapped(s) - S[i]) / (S[i + 1] - S[i]), 0, 1);

        public (double X, double Z) At(double s)
        {
            int i = SegmentAt(s);
            double f = Part(i, s);
            return (points[i].X + (points[i + 1].X - points[i].X) * f, points[i].Z + (points[i + 1].Z - points[i].Z) * f);
        }

        public double HeightAt(double s)
        {
            int i = SegmentAt(s);
            return points[i].Y + (points[i + 1].Y - points[i].Y) * Part(i, s);
        }

        /// <summary>The lowest and the highest height between two places along it (round the loop from a closed one's end).</summary>
        public (double Low, double High) Heights(double from, double to)
        {
            if (Closed)
            {
                if (from >= Length) (from, to) = (from - Length, to - Length);
                if (to > Length)
                {
                    var (one, two) = (Heights(from, Length), Heights(0, Math.Min(to - Length, Length)));
                    return (Math.Min(one.Low, two.Low), Math.Max(one.High, two.High));
                }
            }
            double a = HeightAt(from), b = HeightAt(to), low = Math.Min(a, b), high = Math.Max(a, b);
            int i = Array.BinarySearch(S, from - Eps);
            if (i < 0) i = ~i;
            else while (i > 0 && S[i - 1] >= from - Eps) i--;
            for (; i < points.Length && S[i] <= to + Eps; i++) (low, high) = (Math.Min(low, points[i].Y), Math.Max(high, points[i].Y));
            return (low, high);
        }

        /// <summary>Where the path is first <paramref name="far"/> from where it is at <paramref name="a"/>, and how much it turned
        /// on the way: short of that where it ends first, or turns too much.</summary>
        public (double B, double Turn) Ahead(double a, double far)
        {
            var (ax, az) = At(a);
            int i = SegmentAt(a);
            double s = a, qx = ax, qz = az, end = Closed ? a + Length : Length, turn = 0;
            double lap = Closed && a >= Length ? Math.Floor(a / Length) * Length : 0;
            while (s < end - Eps)
            {
                double stop = Math.Min(end, lap + S[i + 1]), ex = points[i + 1].X, ez = points[i + 1].Z;
                // a piece that begins and ends nearer than that is nearer all along
                if (lap + S[i + 1] >= end || (ex - ax) * (ex - ax) + (ez - az) * (ez - az) >= far * far - Eps)
                {
                    double ox = qx - ax, oz = qz - az, along = ox * ways[i].X + oz * ways[i].Z, gone = ox * ox + oz * oz - far * far;
                    double root = along * along - gone;
                    if (root >= 0)
                    {
                        double t = -along + Math.Sqrt(root);
                        if (t >= -Eps && t <= stop - s + Eps) return (s + Math.Max(0, t), turn);
                    }
                }
                (s, qx, qz) = (stop, ex, ez);
                if (s >= end - Eps || nexts[i] < 0) break;
                turn += turns[i];
                if (nexts[i] <= i) lap += Length;
                i = nexts[i];
                if (turn > MostTurn) return (s, MostTurn);
            }
            return (end, turn);
        }
    }
}
