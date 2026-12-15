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
    private static double WeightAt(CellPos p, Cell c, double fallback, Func<CellPos, Cell, double>? weight) =>
        weight == null ? fallback : weight(p, c);

    private static bool SupportedSubSurface(CellVolume v, CellPos p)
    {
        bool supported = false, local = SameBrick(p, p + Down);
        foreach (var d in Faces.Neighbors)
        {
            if (d == Down || !Visible(v.GetOrAir(p, d))) continue;
            supported = true;
            local |= SameBrick(p, p + d);
        }
        return supported && local;
    }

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
            {
                var n = v.GetOrAir(p, d);
                if (n.Class == MaterialClass.Terrain)
                {
                    sum += n.Fill;
                    if (Visible(n)) visible++;
                }
                else if (n.Class == MaterialClass.Block)
                {
                    visible++;
                }
            }
            if (old >= Surface && visible >= 4) return old; // a flat underside or a one-cell-thick plane
            return EditOperations.Approach(old, old < Surface ? 0 : Math.Min(old, sum / 7.0), strength);
        }

        if (old == 0)
        {
            if (below.Fill != 255 || strength < .01 || !v.GetOrAir(p, Up).IsAir) return 0;
            int gain = AirInflow(v, p, strength, weight);
            if (gain == 0) return 0;
            // Net simultaneous uphill inflow into this air cell against downhill outflow from the full
            // surface cell right underneath, so slopes transmit fill without creating a buried partial layer.
            int loss = 0;
            if (p.TryOffset(Down, out var solid) && Visible(v.GetOrAir(solid, Down)))
            {
                double belowStrength = WeightAt(solid, below, strength, weight);
                if (belowStrength > 0) loss = SolidOutflow(v, solid, belowStrength, weight);
            }
            return gain > loss ? gain - loss : 0;
        }
        if (old < Surface && !SupportedSubSurface(v, p))
            // Old nubs or sheets hanging off a single flat face must still disappear, as must a halo
            // outside its visible brick.
            return EditOperations.Approach(old, 0, strength);
        if (!v.GetOrAir(p, Up).IsAir) return old; // never hollow out the foot of a slope

        if (old == 255)
        {
            int loss = SolidOutflow(v, p, strength, weight);
            if (loss == 0) return 255;
            int gain = 0;
            if (p.TryOffset(Up, out var above) && v.Bounds.Contains(above))
            {
                double aboveStrength = WeightAt(above, v[above], strength, weight);
                if (aboveStrength >= .01 && v.GetOrAir(above, Up).IsAir)
                    gain = AirInflow(v, above, aboveStrength, weight);
            }
            return loss > gain ? 255 - (loss - gain) : 255;
        }

        int next = old;
        for (int i = 0; i < Sides.Length; i++)
        {
            if (!p.TryOffset(Sides[i], out var q) || !v.Bounds.Contains(q)) continue;
            var n = v[q];
            if (!Match(v, p, ref q, ref n)) continue;
            int other = n.IsAir ? 0 : n.Fill;
            int difference = (q.Y - p.Y) * 255 + other - old;
            if (difference == 0) continue;
            double edge = Math.Min(strength, WeightAt(q, n, strength, weight));
            if (!(edge > 0)) continue;
            next += difference > 0
                ? Transfer(v, q, other, p, old, difference, edge, weight)
                : -Transfer(v, p, old, q, other, -difference, edge, weight);
        }
        return next;
    }

    private static int AirInflow(CellVolume v, CellPos air, double strength, Func<CellPos, Cell, double>? weight)
    {
        int gain = 0;
        for (int i = 0; i < Sides.Length; i++)
        {
            if (!air.TryOffset(Sides[i], out var q) || !v.Bounds.Contains(q)) continue;
            var n = v[q];
            if (!Visible(n) || !Match(v, air, ref q, ref n)) continue;
            int other = n.Fill;
            int difference = (q.Y - air.Y) * 255 + other;
            if (difference <= 0) continue;
            double edge = Math.Min(strength, WeightAt(q, n, strength, weight));
            if (!(edge > 0)) continue;
            gain += Transfer(v, q, other, air, 0, difference, edge, weight);
        }
        return gain;
    }

    private static int SolidOutflow(CellVolume v, CellPos solid, double strength, Func<CellPos, Cell, double>? weight)
    {
        int loss = 0;
        for (int i = 0; i < Sides.Length; i++)
        {
            if (!solid.TryOffset(Sides[i], out var q) || !v.Bounds.Contains(q)) continue;
            var n = v[q];
            if (!Match(v, solid, ref q, ref n)) continue;
            int other = n.IsAir ? 0 : n.Fill;
            int difference = (q.Y - solid.Y) * 255 + other - 255;
            if (difference >= 0) continue;
            double edge = Math.Min(strength, WeightAt(q, n, strength, weight));
            if (!(edge > 0)) continue;
            loss += Transfer(v, solid, 255, q, other, -difference, edge, weight);
        }
        return loss;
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
            while (v.GetOrAir(q, Up) is { Class: MaterialClass.Terrain } above)
            {
                if (q.Y - p.Y == 8 || !v[new(p.X, q.Y + 1, p.Z)].IsAir) return false;
                q += Up;
                n = above;
                if (!Visible(n)) break;
            }
        }
        return n.Class != MaterialClass.Block && v.GetOrAir(q, Up).IsAir && Visible(v.GetOrAir(q, Down));
    }

    // A visible crest stays at or above Surface so a deposit resting against it at the same level never
    // becomes detached. A supported sub-isosurface cap (1..127) is already invisible and rests on visible
    // terrain below it, so it may transmit its own fill to strictly lower columns without detaching anything.
    private static bool CanTransfer(CellVolume v, CellPos high, int from, CellPos low, int to, double edge)
    {
        if (!(edge > 0) || from == 0 || from == Surface || to == 255 || (to == 0 && edge < .01)) return false;
        if (from < Surface && (high.Y <= low.Y || !SupportedSubSurface(v, high))) return false;
        return to >= Surface || SameBrick(low, low + Down) || SameBrick(low, new(high.X, low.Y, high.Z));
    }

    private static int RawStep(int difference, double edge)
    {
        int step = (int)Math.Round(difference * edge / 8, MidpointRounding.AwayFromZero);
        return step == 0 && difference >= 8 ? 1 : step;
    }

    // Both endpoints compute the same integer, including at soft brush and slab edges. A crest stays visible
    // so that a deposit resting against it never becomes a detached sub-surface fragment.
    private static int Transfer(CellVolume v, CellPos high, int from, CellPos low, int to, int difference,
        double strength, Func<CellPos, Cell, double>? weight)
    {
        if (!CanTransfer(v, high, from, low, to, strength)) return 0;

        // At most four edges can draw from a cell or fill it. Share the budget symmetrically, including the
        // integer remainder, so deep dips reach 255 and crests reach 128 without rounding drift.
        int step = RawStep(difference, strength);
        if (step == 0) return 0;

        int donorBudget = from > Surface ? from - Surface : from;
        if (step > donorBudget / 4)
        {
            double highWeight = WeightAt(high, v[high], strength, weight);
            int exits = 0, rank = 0, start = (high.X + high.Y + high.Z) & 3;
            for (int k = 0; k < 4; k++)
            {
                var side = Sides[(start + k) & 3];
                if (!high.TryOffset(side, out var q) || !v.Bounds.Contains(q)) continue;
                var n = v[q];
                if (!Match(v, high, ref q, ref n)) continue;
                int other = n.IsAir ? 0 : n.Fill;
                int diff = from - ((q.Y - high.Y) * 255 + other);
                if (diff <= 0) continue;
                double edge = Math.Min(highWeight, WeightAt(q, n, strength, weight));
                if (!CanTransfer(v, high, from, q, other, edge) || RawStep(diff, edge) == 0) continue;
                if (q == low) rank = exits;
                exits++;
            }
            if (exits > 0) step = Math.Min(step, donorBudget / exits + (rank < donorBudget % exits ? 1 : 0));
        }

        int receiverBudget = 255 - to;
        if (step > receiverBudget / 4)
        {
            double lowWeight = WeightAt(low, v[low], strength, weight);
            int entries = 0, rank = 0, start = (low.X + low.Y + low.Z) & 3;
            for (int k = 0; k < 4; k++)
            {
                var side = Sides[(start + k) & 3];
                if (!low.TryOffset(side, out var q) || !v.Bounds.Contains(q)) continue;
                var n = v[q];
                if (to == 0 && !Visible(n)) continue;
                if (!Match(v, low, ref q, ref n)) continue;
                int other = n.IsAir ? 0 : n.Fill;
                int diff = (q.Y - low.Y) * 255 + other - to;
                if (diff <= 0) continue;
                double edge = Math.Min(lowWeight, WeightAt(q, n, strength, weight));
                if (!CanTransfer(v, q, other, low, to, edge) || RawStep(diff, edge) == 0) continue;
                if (q == high) rank = entries;
                entries++;
            }
            if (entries > 0) step = Math.Min(step, receiverBudget / entries + (rank < receiverBudget % entries ? 1 : 0));
        }
        return step;
    }
}
