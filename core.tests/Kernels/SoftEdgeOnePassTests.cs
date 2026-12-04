using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>perf-mod: the soft edge in one pass gives exactly what asking the whole kernel again at every proposed cell gave.</summary>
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

    /// <summary>BrushOperation's soft edge before perf-mod: the full-strength sample's cells, each asked again on its own.</summary>
    private static List<CellChange> Reference(CellVolume volume, CellMask mask, ICellPattern pattern, BrushStroke stroke, string falloff)
    {
        var candidates = BrushOperations.Stroke(volume, mask, pattern, stroke with { Strength = 1 });
        var changes = new List<CellChange>(candidates.Count);
        foreach (var c in candidates)
        {
            double dx = (double)c.Position.X - stroke.Center.X, dy = (double)c.Position.Y - stroke.Center.Y, dz = (double)c.Position.Z - stroke.Center.Z;
            double t = Math.Clamp(1 - Math.Sqrt(dx * dx + dy * dy + dz * dz) / stroke.Radius, 0, 1);
            double weight = falloff == "smooth" ? t * t * (3 - 2 * t) : t;
            if (weight <= 0) continue;
            changes.AddRange(BrushOperations.Stroke(volume, mask, pattern, stroke with
            { Center = c.Position, Radius = 0, Strength = stroke.Strength * weight }));
        }
        return changes;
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
