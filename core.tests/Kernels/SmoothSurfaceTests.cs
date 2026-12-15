using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>Check both density and the visible surface. Padded snapshots include the whole edited brick.</summary>
public sealed class SmoothSurfaceTests(ITestOutputHelper output)
{
    private static readonly CellBox Box = new(-8, -8, -8, 24, 24, 24);
    private static readonly SinglePattern Ground = new(7);
    private static readonly CellMask Mask = new((_, p, _) => p.X >= 0 && p.Z != 8);

    private static CellVolume Surface(Func<int, int, int> height)
    {
        var cells = new Cell[Box.Count];
        for (int z = Box.Z; z < Box.End.Z; z++)
        for (int x = Box.X; x < Box.End.X; x++)
        {
            var top = height(x, z);
            var material = (byte)(1 + (x & 1));
            for (int y = Box.Y; y < top; y++) cells[Box.Index(new(x, y, z))] = Cell.Of(material);
            cells[Box.Index(new(x, top, z))] = new Cell(material);
        }
        return new CellVolume(Box, cells);
    }

    private static List<CellChange> Pass(CellVolume v, int top, string tool, double strength)
    {
        var center = new CellPos(4, top, 4);
        var stroke = new BrushStroke(BrushKind.Smooth, center, 5.5, strength);
        double Soft(CellPos p)
        {
            var d = p - center;
            var t = Math.Clamp(1 - Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z) / stroke.Radius, 0, 1);
            return strength * t * t * (3 - 2 * t);
        }
        return tool switch
        {
            "area" => EditOperations.Smooth(v, Selection.Cuboid(new(-1, top - 5, -1, 11, 11, 11)), Mask, Ground, strength),
            "firm" => BrushOperations.Stroke(v, Mask, Ground, stroke),
            "soft" => BrushOperations.Stroke(v, Mask, Ground, stroke, Soft),
            _ => throw new ArgumentException(tool),
        };
    }

    [Theory]
    [InlineData("area", 6)]
    [InlineData("area", 8)]
    [InlineData("firm", 6)]
    [InlineData("firm", 8)]
    [InlineData("soft", 6)]
    [InlineData("soft", 8)]
    public void CleanPlaneKeepsEveryByte(string tool, int top)
    {
        var initial = Surface((x, z) => top);
        var v = initial;
        var at = new CellPos(4, top - 1, 4);
        for (int i = 1; i <= 30; i++)
        {
            var changes = Pass(v, top, tool, .5);
            v = v.Apply(changes);
            if (i is 1 or 10 or 30)
                output.WriteLine($"flat {tool} y={top} pass {i}: surface {v[at].Fill}, air {v[at + Face.Up.Offset()].Fill}, changes {changes.Count}");
            Assert.Empty(changes);
        }
        Assert.True(initial.Cells.SequenceEqual(v.Cells));
        foreach (var strength in new[] { 0.0, .5, 1.0 }) Assert.Empty(Pass(initial, top, tool, strength));
    }

    [Theory]
    [InlineData("area", false)]
    [InlineData("area", true)]
    [InlineData("firm", false)]
    [InlineData("firm", true)]
    [InlineData("soft", false)]
    [InlineData("soft", true)]
    public void BumpAndDipOrFootOfSlope(string tool, bool slope)
    {
        const int top = 6;
        int Height(int x, int z) => top + (slope ? Math.Min(4, Math.Max(0, x - 4) / 2) : 0)
            + ((x, z) == (4, 4) ? 1 : !slope && (x, z) == (5, 4) ? -1 : 0);
        var v = Surface(Height);
        var before = v;
        var peak = new CellPos(4, top, 4);
        var low = slope ? new CellPos(5, top, 4) : new CellPos(5, top - 1, 4);
        var worstDrift = 0;
        var holes = 0;
        var peakAfterFirst = 255;
        var lowAfterFirst = 0;
        for (int i = 1; i <= 30; i++)
        {
            var changes = Pass(v, top, tool, .5);
            foreach (var c in changes)
            {
                Assert.True(Mask.Matches(v, c.Position, c.Before));
                if (c.After.Fill > 0) Assert.Equal(c.Before.IsAir ? (byte)7 : c.Before.Material, c.After.Material);
            }
            v = v.Apply(changes);
            if (i == 1) { peakAfterFirst = v[peak].Fill; lowAfterFirst = v[low].Fill; }
            int drift = 0, visible = 0;
            for (int n = 0; n < v.Cells.Length; n++)
            {
                drift += v.Cells[n].Fill - before.Cells[n].Fill;
                visible += (v.Cells[n].Fill >= 128 ? 1 : 0) - (before.Cells[n].Fill >= 128 ? 1 : 0);
            }
            worstDrift = Math.Max(worstDrift, Math.Abs(drift));
            for (int z = -1; z <= 9; z++)
            for (int x = -1; x <= 9; x++)
            for (int y = top - 4; y < Math.Min(top, Height(x, z)); y++)
                if (v[new(x, y, z)].Fill < 128) holes++;
            if (i is 1 or 10 or 30)
                output.WriteLine($"{tool} slope={slope} pass {i}: peak {v[peak].Fill}, dip {v[low].Fill}, fill delta {drift}, visible delta {visible}, holes {holes}");
            Assert.InRange(visible, 0, 1); // only the depression can cross the isosurface
            Assert.Equal(255, v[peak + Face.Down.Offset()].Fill);
        }
        Assert.InRange(peakAfterFirst, 1, 254);
        Assert.InRange(lowAfterFirst, 1, 255);
        Assert.Equal(0, holes);
        Assert.Equal(0, worstDrift); // an integer is transferred once, leaving no rounding allowance
        Assert.InRange(v[peak].Fill, 128, 190);
        Assert.InRange(v[low].Fill, slope ? 64 : 128, 255);
    }

    [Fact]
    public void ATransferCannotLoseItsOtherHalfAtAMaskOrSoftEdge()
    {
        var v = Surface((x, z) => x == 4 && z == 4 ? 7 : 6);
        var peak = new CellPos(4, 6, 4);
        var brush = new BrushStroke(BrushKind.Smooth, peak, 3, .5);
        Assert.Empty(BrushOperations.Stroke(v, CellMask.Solid, Ground, brush));
        Assert.Empty(BrushOperations.Stroke(v, CellMask.Air, Ground, brush));
        Assert.Empty(BrushOperations.Stroke(v, CellMask.All, Ground, brush, p => p == peak ? .5 : 0));
        var neighbor = new CellPos(5, 6, 4);
        var pair = BrushOperations.Stroke(v, CellMask.All, Ground, brush,
            p => p == peak ? .5 : p == neighbor ? .25 : 0);
        Assert.Equal(2, pair.Count);
        Assert.Equal(Cell.Of(1, 247), pair.Single(c => c.Position == peak).After);
        Assert.Equal(Cell.Of(7, 8), pair.Single(c => c.Position == neighbor).After);
    }

    [Fact]
    public void AThinPlaneAndItsUndersideAreStable()
    {
        var cells = new Cell[Box.Count];
        for (int z = Box.Z; z < Box.End.Z; z++)
        for (int x = Box.X; x < Box.End.X; x++)
        {
            cells[Box.Index(new(x, 5, z))] = Cell.Of(1);
            cells[Box.Index(new(x, 8, z))] = Cell.Of(1);
            cells[Box.Index(new(x, 9, z))] = Cell.Of(1);
        }
        Assert.Empty(Pass(new CellVolume(Box, cells), 6, "area", .5));
    }

    [Theory]
    [InlineData("area", 1.0)]
    [InlineData("firm", .5)]
    [InlineData("soft", 1.0)]
    [InlineData("soft", .01)]
    public void UnevenSupportedTerracesHaveNoBuriedHazeOrUnmatchedTransfers(string tool, double strength)
    {
        var random = new Random(484);
        var v = Surface((x, z) => random.Next(3, 10));
        int moved = 0;
        for (int i = 0; i < 30; i++)
        {
            var changes = Pass(v, 6, tool, strength);
            Assert.Equal(0, changes.Sum(c => c.After.Fill - c.Before.Fill));
            v = v.Apply(changes);
            foreach (var c in changes)
            {
                Assert.True(Mask.Matches(v, c.Position, c.Before));
                if (c.After.Fill == 0) continue;
                moved++;
                Assert.Equal(255, v[c.Position + Face.Down.Offset()].Fill);
                Assert.True(v[c.Position + Face.Up.Offset()].IsAir);
            }
        }
        if (strength > .01) Assert.True(moved > 0);
    }

    [Theory]
    [InlineData("area")]
    [InlineData("firm")]
    [InlineData("soft")]
    public void SlicedPassUsesTheSameOriginalSurfaceAcrossTheSeam(string tool)
    {
        var v = Surface((x, z) => 6 + (z == 3 ? 1 : z == 4 ? -1 : 0));
        var changes = Pass(v, 6, tool, .5);
        var parts = new List<CellChange>[2];
        Parallel.For(0, 2, i =>
        {
            using var slab = ComputeSlab.Open(new CellBox(-8, -8, i == 0 ? -8 : 4, 24, 24, 12));
            parts[i] = Pass(v, 6, tool, .5);
            Assert.Equal(1, slab.Calls);
        });
        Assert.NotEmpty(changes);
        Assert.Equal(changes, parts.SelectMany(x => x));
        Assert.All(changes, c => Assert.Equal(v[c.Position], c.Before));
    }
}
