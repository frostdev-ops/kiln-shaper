using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>The soft edge equals independent raw samples at each cell's strength; Smooth, Level and Dig then clean fragments.</summary>
public class SoftEdgeOnePassTests
{
    private static readonly CellBox Box = new(-8, -8, -8, 17, 17, 17);

    /// <summary>Mixed ground: terrain of several fills, painted and unpainted blocks, air, with a rough surface.</summary>
    private static CellVolume Ground(int seed)
    {
        var rng = new Random(seed);
        var cells = new Cell[Box.Count];
        int i = 0;
        for (int z = Box.Z; z < Box.Z + Box.SizeZ; z++)
        for (int y = Box.Y; y < Box.Y + Box.SizeY; y++)
        for (int x = Box.X; x < Box.X + Box.SizeX; x++, i++)
        {
            int surface = (int)Math.Round(2 * Math.Sin(x * 0.7) + 2 * Math.Cos(z * 0.5));
            int roll = rng.Next(100);
            cells[i] = y < surface - 1 ? Cell.Of((byte)(1 + roll % 3), 255)
                : y <= surface ? (roll < 70 ? Cell.Of((byte)(1 + roll % 3), (byte)rng.Next(1, 256)) : Cell.Air)
                : roll < 6 ? new Cell((ushort)(200 + roll % 2), true)            // an unpainted building cell
                : roll < 10 ? Cell.Of((byte)(130 + roll % 3), (byte)rng.Next(1, 256))
                : Cell.Air;
        }
        return new CellVolume(Box, cells);
    }

    /// <summary>Builds an actual intermediate volume from independent raw samples, then cleans that final volume.
    /// Cleaning each one-cell sample separately would incorrectly discard cells supported by the rest of the dab.</summary>
    private static List<CellChange> Reference(CellVolume volume, CellMask mask, ICellPattern pattern, BrushStroke stroke, string falloff)
    {
        var selection = KilnShaper.Core.Selections.Selection.Sphere(stroke.Center, stroke.Radius);
        var weight = Weights(stroke, falloff);
        // The two ends of a Smooth transfer share the smaller weight and must both be editable.
        double Neighbor(CellPos p, Cell c) => selection.Contains(p) && mask.Matches(volume, p, c) ? weight(p) : 0;
        var changes = new List<CellChange>();
        foreach (var p in selection.Cells(volume.Bounds))
        {
            var before = volume[p];
            if (!mask.Matches(volume, p, before) || weight(p) <= 0) continue;
            var after = BrushOperations.Sample(volume, pattern, stroke, weight(p), p, before, Neighbor);
            if (before != after) changes.Add(new(p, before, after));
        }
        var proposed = volume.Apply(changes);
        if (stroke.Kind is BrushKind.Smooth or BrushKind.Flatten or BrushKind.Dig)
        {
            var active = new CellMask((_, p, _) => mask.Matches(volume, p, volume[p]) && weight(p) > 0);
            proposed = proposed.Apply(EditOperations.ClearFragments(proposed, selection, active));
            // Emptied cells keep their material; an empty cell emptied, or whose cell below changed, takes the result's
            // empty-cell material (as RepairGround would give it).
            var result = proposed;
            Cell? At(CellPos p, CellPos offset) => p.TryOffset(offset, out var q) && result.Bounds.Contains(q) ? result[q] : null;
            var down = new CellPos(0, -1, 0);
            var empties = new List<CellChange>();
            foreach (var p in selection.Cells(volume.Bounds))
            {
                Cell before = volume[p], after = result[p];
                if (!active.Matches(volume, p, before) || after.Fill != 0 || after.Material >= 128) continue;
                bool belowChanged = p.TryOffset(down, out var b) && volume.Bounds.Contains(b) && volume[b] != result[b];
                if (after == before && !belowChanged) continue;
                var start = before.Class == MaterialClass.Terrain ? new Cell(before.Material) : after;
                var final = EditOperations.EmptyCellMaterial(p, start, At);
                if (final != after) empties.Add(new(p, after, final));
            }
            proposed = proposed.Apply(empties);
        }
        return selection.Cells(volume.Bounds).Where(p => volume[p] != proposed[p])
            .Select(p => new CellChange(p, volume[p], proposed[p])).ToList();
    }

    private static Func<CellPos, double> Weights(BrushStroke stroke, string falloff) => p =>
    {
        double dx = (double)p.X - stroke.Center.X, dy = (double)p.Y - stroke.Center.Y, dz = (double)p.Z - stroke.Center.Z;
        double t = Math.Clamp(1 - Math.Sqrt(dx * dx + dy * dy + dz * dz) / stroke.Radius, 0, 1);
        double weight = falloff == "smooth" ? t * t * (3 - 2 * t) : t;
        return weight <= 0 ? 0 : stroke.Strength * weight;
    };

    public static TheoryData<BrushKind, string, double> Cases()
    {
        var data = new TheoryData<BrushKind, string, double>();
        foreach (var kind in Enum.GetValues<BrushKind>())
            foreach (var falloff in new[] { "linear", "smooth" })
                foreach (var strength in new[] { 1.0, 0.55, 0.2 })
                    data.Add(kind, falloff, strength);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void One_pass_gives_the_same_changes_in_the_same_order(BrushKind kind, string falloff, double strength)
    {
        var pattern = kind is BrushKind.Paint or BrushKind.Replace ? new WeightedPattern([new WeightedCell(Cell.Of(2), 1), new WeightedCell(Cell.Of(131), 1)], 3)
            : (ICellPattern)new SinglePattern(Cell.Of(3, 200));
        foreach (int seed in new[] { 1, 2 })
        {
            var volume = Ground(seed);
            foreach (var mask in new[] { CellMask.All, CellMask.Materials([1]).Or(CellMask.Air) })
            {
                var stroke = new BrushStroke(kind, new CellPos(0, 1, 0), 6.5, strength, ReplaceMaterial: 1, FlattenY: 0, Seed: 42);
                var expected = Reference(volume, mask, pattern, stroke, falloff);
                var actual = BrushOperations.Stroke(volume, mask, pattern, stroke, Weights(stroke, falloff));
                Assert.NotEmpty(expected);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    public void A_cell_with_no_strength_stays_and_a_strength_outside_0_to_1_is_refused()
    {
        var volume = Ground(3);
        var stroke = new BrushStroke(BrushKind.Dig, new CellPos(0, 0, 0), 4, 1);
        Assert.Empty(BrushOperations.Stroke(volume, CellMask.All, new SinglePattern(Cell.Air), stroke, _ => 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BrushOperations.Stroke(volume, CellMask.All, new SinglePattern(Cell.Air), stroke, _ => 1.5));
    }
}
