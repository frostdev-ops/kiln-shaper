namespace KilnShaper.Core.Ops;

/// <summary>Move fill between neighbouring exposed columns. Treating open sky as a zero-density sample stripped
/// even a clean plane, since the air above it cannot accept the matching fill without forming a haze.</summary>
internal static class SurfaceFlow
{
    private static readonly CellPos Up = new(0, 1, 0), Down = new(0, -1, 0);
    private static readonly CellPos[] Sides = [new(-1, 0, 0), new(1, 0, 0), new(0, 0, -1), new(0, 0, 1)];
    private const int Surface = TerrainFragments.SubIsosurfaceFill + 1;

    private static bool Visible(Cell c) => c.Class == MaterialClass.Terrain && c.Fill >= Surface;
    private static bool SameBrick(CellPos a, CellPos b) =>
        (a.X >> 3) == (b.X >> 3) && (a.Y >> 3) == (b.Y >> 3) && (a.Z >> 3) == (b.Z >> 3);

    internal static int Fill(CellVolume v, CellPos p, int old, double strength, Func<CellPos, Cell, double>? weight)
    {
        var below = v.GetOrAir(p, Down);
        if (!Visible(below))
        {
            // Suspended matter has no ground to exchange with. Keep the old seven-point decay of loose
            // fragments, but never manufacture an unsupported bridge between them.
            if (old == 0) return 0;
            int sum = old, visible = 0;
            foreach (var d in Faces.Neighbors)
                if (v.GetOrAir(p, d) is { Class: MaterialClass.Terrain } n)
                {
                    sum += n.Fill;
                    if (Visible(n)) visible++;
                }
            if (old >= Surface && visible >= 4) return old; // a flat underside or a one-cell-thick plane
            return EditOperations.Approach(old, old < Surface ? 0 : Math.Min(old, sum / 7.0), strength);
        }

        if (old == 0 && (below.Fill != 255 || strength < .01)) return 0;
        if (old is > 0 and < Surface)
        {
            // A thin transition on a slope has both a floor and another solid face. Old nubs or sheets
            // hanging off a single flat face must still disappear, as must a halo outside its visible brick.
            bool supported = false, local = SameBrick(p, p + Down);
            foreach (var d in Faces.Neighbors)
            {
                if (d == Down || !Visible(v.GetOrAir(p, d))) continue;
                supported = true;
                local |= SameBrick(p, p + d);
            }
            if (!supported || !local) return EditOperations.Approach(old, 0, strength);
        }
        if (!v.GetOrAir(p, Up).IsAir) return old; // never hollow out the foot of a slope

        int next = old;
        for (int i = 0; i < Sides.Length; i++)
        {
            if (!p.TryOffset(Sides[i], out var q) || !v.Bounds.Contains(q)) continue;
            var n = v[q];
            if (old == 0 && !Visible(n)) continue;
            if (!Match(v, p, ref q, ref n)) continue;
            int other = n.IsAir ? 0 : n.Fill;
            int difference = (q.Y - p.Y) * 255 + other - old;
            if (difference == 0) continue;
            double edge = weight == null ? strength : Math.Min(strength, weight(q, n));
            if (!(edge > 0)) continue;
            next += difference > 0
                ? Transfer(v, q, other, p, old, difference, edge)
                : -Transfer(v, p, old, q, other, -difference, edge);
        }
        return next;
    }

    // At most one exposed surface in the next column. Follow the open side of a step to its foot or its
    // crest, stopping at obstructions and after one brick of height. Looking back traverses the same edge.
    private static bool Match(CellVolume v, CellPos p, ref CellPos q, ref Cell n)
    {
        if (n.Class == MaterialClass.Block) return false;
        if (n.IsAir)
        {
            while (v.GetOrAir(q, Down) is not { Class: MaterialClass.Terrain, Fill: 255 })
            {
                if (p.Y - q.Y == 8 || !q.TryOffset(Down, out var lower) || !v.Bounds.Contains(lower) ||
                    !Visible(v[new(p.X, lower.Y, p.Z)])) return false;
                q = lower;
                n = v[q];
                if (!n.IsAir) break;
            }
        }
        else if (Visible(n))
        {
            while (Visible(v.GetOrAir(q, Up)))
            {
                if (q.Y - p.Y == 8 || !v[new(p.X, q.Y + 1, p.Z)].IsAir) return false;
                q += Up;
                n = v[q];
            }
        }
        return n.Class != MaterialClass.Block && v.GetOrAir(q, Up).IsAir && Visible(v.GetOrAir(q, Down));
    }

    // Both endpoints compute the same integer, including at soft brush and slab edges. A crest stays visible
    // so that a deposit resting against it never becomes a detached sub-surface fragment.
    private static int Transfer(CellVolume v, CellPos high, int from, CellPos low, int to, int difference, double strength)
    {
        if (from <= Surface || to == 255 || (to == 0 && strength < .01)) return 0;
        if (to < Surface && !SameBrick(low, low + Down) && !SameBrick(low, new(high.X, low.Y, high.Z))) return 0;
        // A full cell can support new fill above it this pass. Never simultaneously dig underneath that fill.
        if (from == 255 && high.TryOffset(Up, out var above))
            foreach (var side in Sides)
                if (Visible(v.GetOrAir(above, side))) return 0;

        // At most four edges can draw from a cell or fill it. Share the budget symmetrically. A byte left
        // by integer division stays in its original cell. Never round the two ends independently.
        int step = (int)Math.Round(difference * strength / 8, MidpointRounding.AwayFromZero);
        if (step == 0 && difference >= 8) step = 1;
        if (step > (from - Surface) / 4)
        {
            int exits = 0;
            foreach (var side in Sides)
            {
                if (!high.TryOffset(side, out var q) || !v.Bounds.Contains(q)) continue;
                var n = v[q];
                if (n.IsAir || n.Class == MaterialClass.Terrain && n.Fill < from) exits++;
            }
            step = Math.Min(step, (from - Surface) / Math.Max(1, exits));
        }
        if (step > (255 - to) / 4)
        {
            int entries = 0;
            foreach (var side in Sides)
                if (Visible(v.GetOrAir(low, side))) entries++;
            step = Math.Min(step, (255 - to) / Math.Max(1, entries));
        }
        return step;
    }
}
