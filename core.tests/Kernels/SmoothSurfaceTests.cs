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
            if (!slope) Assert.InRange(visible, 0, 1); // only the depression can cross the isosurface
            else Assert.True(visible >= 0, $"Visible cell count dropped to {visible} on pass {i}");
            Assert.Equal(255, v[peak + Face.Down.Offset()].Fill);
        }
        Assert.InRange(peakAfterFirst, 1, 254);
        Assert.InRange(lowAfterFirst, 1, 255);
        Assert.Equal(0, holes);
        Assert.Equal(0, worstDrift); // an integer is transferred once, leaving no rounding allowance
        Assert.InRange(v[peak].Fill, 128, 190);
        Assert.InRange(v[low].Fill, 128, 255);
        AssertNoGhostBricksOrUnattachedHaze(v);
        Assert.Empty(EditOperations.RepairGround(v, Selection.Cuboid(new(0, top - 4, 0, 8, 10, 8)), CellMask.All));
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

    [Theory]
    [InlineData("area", false)]
    [InlineData("firm", false)]
    [InlineData("soft", false)]
    [InlineData("area", true)]
    [InlineData("firm", true)]
    [InlineData("soft", true)]
    public void TwoCellDeepPitAndTrenchFillPastFirstLayerAcrossPasses(string tool, bool trench)
    {
        const int top = 6;
        int Height(int x, int z) => (trench ? x == 4 && z >= 1 && z <= 7 : x == 4 && z == 4) ? top - 2 : top;
        var v = Surface(Height);
        var before = v;
        var bottom = new CellPos(4, top - 2, 4);
        var upper = new CellPos(4, top - 1, 4);
        int floorHoles = 0;
        for (int i = 1; i <= 30; i++)
        {
            var changes = Pass(v, top, tool, .5);
            Assert.Equal(0, changes.Sum(c => c.After.Fill - c.Before.Fill));
            v = v.Apply(changes);
            foreach (var c in changes)
            {
                if (c.After.Fill == 0) continue;
                Assert.Equal(255, v[c.Position + Face.Down.Offset()].Fill);
                Assert.True(v[c.Position + Face.Up.Offset()].IsAir);
            }
            for (int z = -1; z <= 9; z++)
            for (int x = -1; x <= 9; x++)
            for (int y = top - 5; y < top - 2; y++)
                if (v[new(x, y, z)].Fill < 128) floorHoles++;
            if (i is 1 or 10 or 30)
                output.WriteLine($"{(trench ? "trench" : "pit")} {tool} pass {i}: bottom {v[bottom].Fill}, upper {v[upper].Fill}, drift {SumFill(v) - SumFill(before)}");
        }
        Assert.Equal(0, floorHoles);
        Assert.Equal(SumFill(before), SumFill(v));
        Assert.Equal(255, v[bottom].Fill);
        Assert.True(v[upper].Fill > 0, $"Upper layer stayed at {v[upper].Fill} while bottom was {v[bottom].Fill}");
        Assert.Empty(EditOperations.RepairGround(v, Selection.Cuboid(new(0, top - 4, 0, 8, 8, 8)), CellMask.All));
    }

    [Theory]
    [InlineData("area", false)]
    [InlineData("firm", false)]
    [InlineData("soft", false)]
    [InlineData("area", true)]
    [InlineData("firm", true)]
    [InlineData("soft", true)]
    public void FortyFiveDegreeSlopeFootAndVValleySmoothAcrossPasses(string tool, bool valley)
    {
        const int top = 4;
        // 1:1 slope extends past the selection/brush top so the top plateau is outside the edited footprint.
        int Height(int x, int z) => valley
            ? top + Math.Min(8, Math.Abs(x - 4))
            : top + Math.Clamp(x - 3, 0, 11);
        var v = Surface(Height);
        var before = v;
        var foot = valley ? new CellPos(4, top, 4) : new CellPos(3, top, 4);
        int footPass1 = 0, holes = 0;
        for (int i = 1; i <= 30; i++)
        {
            var changes = Pass(v, top + 1, tool, .5);
            Assert.Equal(0, changes.Sum(c => c.After.Fill - c.Before.Fill));
            v = v.Apply(changes);
            if (i == 1) footPass1 = v[foot].Fill;
            foreach (var c in changes)
            {
                Assert.True(Mask.Matches(v, c.Position, c.Before));
                if (c.After.Fill == 0) continue;
                Assert.Equal(255, v[c.Position + Face.Down.Offset()].Fill);
                Assert.True(v[c.Position + Face.Up.Offset()].IsAir);
            }
            for (int z = 0; z <= 7; z++)
            for (int x = 0; x <= 8; x++)
            for (int y = top - 3; y < Math.Min(top, Height(x, z)); y++)
                if (v[new(x, y, z)].Fill < 128) holes++;
            if (i is 1 or 10 or 30)
                output.WriteLine($"{(valley ? "v-valley" : "1:1-slope")} {tool} pass {i}: foot {v[foot].Fill}, drift {SumFill(v) - SumFill(before)}, changes {changes.Count}");
        }
        Assert.Equal(0, holes);
        Assert.Equal(SumFill(before), SumFill(v));
        Assert.True(footPass1 > 0, $"Expected concave foot/valley to gain fill on pass 1, got {footPass1}");
        Assert.True(v[foot].Fill >= (valley ? 128 : 48), $"Expected foot/valley to smooth substantially by pass 30, got {v[foot].Fill}");
        AssertNoGhostBricksOrUnattachedHaze(v);
        Assert.Empty(EditOperations.RepairGround(v, Selection.Cuboid(new(0, top - 3, 0, 8, 9, 8)), CellMask.All));
    }

    [Theory]
    [InlineData("area")]
    [InlineData("firm")]
    [InlineData("soft")]
    public void BumpAtFootOfFortyFiveDegreeSlopeSmoothsWithoutHoles(string tool)
    {
        const int top = 6;
        int Height(int x, int z) => top + Math.Clamp(x - 5, 0, 8) + ((x, z) == (4, 4) ? 1 : 0);
        var v = Surface(Height);
        var before = v;
        var peak = new CellPos(4, top, 4);
        var dip = new CellPos(5, top, 4);
        var sideFoot = new CellPos(5, top, 2);
        int holes = 0;
        for (int i = 1; i <= 30; i++)
        {
            var changes = Pass(v, top, tool, .5);
            Assert.Equal(0, changes.Sum(c => c.After.Fill - c.Before.Fill));
            v = v.Apply(changes);
            for (int z = 0; z <= 7; z++)
            for (int x = 0; x <= 8; x++)
            for (int y = top - 4; y < top; y++)
                if (v[new(x, y, z)].Fill < 128) holes++;
            if (i is 1 or 10 or 30)
                output.WriteLine($"steep-foot {tool} pass {i}: peak {v[peak].Fill}, dip {v[dip].Fill}, sideFoot {v[sideFoot].Fill}, drift {SumFill(v) - SumFill(before)}");
        }
        Assert.Equal(0, holes);
        Assert.Equal(SumFill(before), SumFill(v));
        Assert.InRange(v[peak].Fill, 128, 190);
        Assert.True(v[dip].Fill >= 128, $"Dip between bump and 1:1 slope reached only {v[dip].Fill}");
        Assert.True(v[sideFoot].Fill > 0, $"1:1 slope foot away from bump stayed frozen at {v[sideFoot].Fill}");
        Assert.Equal(255, v[peak + Face.Down.Offset()].Fill);
        AssertNoGhostBricksOrUnattachedHaze(v);
    }

    [Fact]
    public void MaskedCliffBehindAnEditableStepDoesNotFreezeTheStep()
    {
        const int top = 5;
        // x=3: h=5, x=4: h=6, x=5: h=7. Mask excludes x >= 5 so (4,6) cannot receive from x=5.
        var v = Surface((x, z) => x <= 3 ? top : x == 4 ? top + 1 : top + 2);
        var before = v;
        var mask = new CellMask((_, p, _) => p.X <= 4);
        var sel = Selection.Cuboid(new(1, top - 3, 1, 7, 8, 7));
        var changes = EditOperations.Smooth(v, sel, mask, Ground, .5);
        Assert.NotEmpty(changes);
        Assert.Equal(0, changes.Sum(c => c.After.Fill - c.Before.Fill));
        Assert.All(changes, c => Assert.True(c.Position.X <= 4));
        var after = v.Apply(changes);
        Assert.True(after[new(4, top, 4)].Fill < 255);
        Assert.True(after[new(3, top, 4)].Fill > 0);
        Assert.Equal(before[new(5, top + 1, 4)], after[new(5, top + 1, 4)]);
    }

    [Fact]
    public void ThinFlatPlaneNextToBuildingWallRemainsStable()
    {
        var cells = new Cell[Box.Count];
        for (int z = Box.Z; z < Box.End.Z; z++)
        for (int x = Box.X; x < Box.End.X; x++)
        {
            cells[Box.Index(new(x, 5, z))] = x == 5
                ? (z % 2 == 0 ? Cell.Of(143, 0) : Cell.Of(151, 92))
                : Cell.Of(1);
        }
        var initial = new CellVolume(Box, cells);
        var v = initial;
        for (int i = 0; i < 30; i++)
        {
            var changes = Pass(v, 6, "area", .5);
            Assert.Empty(changes);
            v = v.Apply(changes);
        }
        Assert.Empty(Pass(initial, 6, "area", 1.0));
        Assert.True(initial.Cells.SequenceEqual(v.Cells));
    }

    [Theory]
    [InlineData("area", 6, 200)]
    [InlineData("firm", 8, 200)]
    [InlineData("soft", 8, 200)]
    [InlineData("area", 0, 255)]
    [InlineData("firm", 0, 255)]
    [InlineData("soft", 0, 255)]
    public void FlatPartialVisibleGroundAndZeroBrickBoundaryStayByteIdentical(string tool, int top, byte topFill)
    {
        var cells = new Cell[Box.Count];
        for (int z = Box.Z; z < Box.End.Z; z++)
        for (int x = Box.X; x < Box.End.X; x++)
        {
            var material = (byte)(1 + (x & 1));
            for (int y = Box.Y; y < top - 1; y++) cells[Box.Index(new(x, y, z))] = Cell.Of(material);
            cells[Box.Index(new(x, top - 1, z))] = Cell.Of(material, topFill);
            cells[Box.Index(new(x, top, z))] = new Cell(material);
        }
        var initial = new CellVolume(Box, cells);
        var v = initial;
        for (int i = 0; i < 30; i++)
        {
            var changes = Pass(v, top, tool, .5);
            Assert.Empty(changes);
            v = v.Apply(changes);
        }
        foreach (var strength in new[] { 0.0, .5, 1.0 }) Assert.Empty(Pass(initial, top, tool, strength));
        Assert.True(initial.Cells.SequenceEqual(v.Cells));
    }

    [Theory]
    [InlineData("area", .5)]
    [InlineData("firm", 1.0)]
    [InlineData("soft", .5)]
    [InlineData("soft", 1.0)]
    public void BrickBoundaryTerracesWithBlocksAndHazeStayCleanAndMatchSliced(string tool, double strength)
    {
        var random = new Random(152);
        // Span brick seams x=8, y=8, z=8 with steep slopes, dips, building blocks and pre-existing haze.
        var v = Surface((x, z) => 5 + random.Next(0, 6));
        var cells = v.Cells.ToArray();
        cells[Box.Index(new(6, 8, 6))] = Cell.Of(143, 0);
        cells[Box.Index(new(7, 8, 6))] = Cell.Of(151, 92);
        // Add pre-existing flat haze at y=11..12 inside the brush across bricks (0,1,0) and (1,1,0).
        cells[Box.Index(new(2, 11, 2))] = Cell.Of(1, 50);
        cells[Box.Index(new(8, 11, 4))] = Cell.Of(2, 36);
        v = new CellVolume(Box, cells);

        for (int i = 1; i <= 30; i++)
        {
            var changes = Pass(v, 8, tool, strength);
            if (i is 1 or 10 or 30)
            {
                var parts = new List<CellChange>[2];
                Parallel.For(0, 2, s =>
                {
                    using var slab = ComputeSlab.Open(new CellBox(-8, -8, s == 0 ? -8 : 4, 24, 24, 12));
                    parts[s] = Pass(v, 8, tool, strength);
                    Assert.Equal(1, slab.Calls);
                });
                Assert.Equal(changes, parts.SelectMany(p => p));
            }
            v = v.Apply(changes);
            Assert.Equal(Cell.Of(143, 0), v[new(6, 8, 6)]);
            Assert.Equal(Cell.Of(151, 92), v[new(7, 8, 6)]);
            AssertNoGhostBricksOrUnattachedHaze(v);
        }
        Assert.Equal(0, v[new(2, 11, 2)].Fill);
        Assert.Equal(0, v[new(8, 11, 4)].Fill);
        Assert.Empty(EditOperations.RepairGround(v, Selection.Cuboid(new(0, 3, 0, 9, 10, 8)), CellMask.All));
    }

    [Theory]
    [InlineData("area")]
    [InlineData("firm")]
    [InlineData("soft")]
    public void SteepTwoToOneSlopeSmoothsWithoutGhostBricksOrHoles(string tool)
    {
        const int top = 4;
        int Height(int x, int z) => top + 2 * Math.Clamp(x - 3, 0, 5);
        var v = Surface(Height);
        var before = v;
        var foot = new CellPos(3, top, 4);
        int holes = 0;
        for (int i = 1; i <= 30; i++)
        {
            var changes = Pass(v, top + 2, tool, .5);
            Assert.Equal(0, changes.Sum(c => c.After.Fill - c.Before.Fill));
            v = v.Apply(changes);
            foreach (var c in changes)
            {
                if (c.After.Fill == 0) continue;
                Assert.Equal(255, v[c.Position + Face.Down.Offset()].Fill);
                Assert.True(v[c.Position + Face.Up.Offset()].IsAir);
            }
            for (int z = 0; z <= 7; z++)
            for (int x = 0; x <= 7; x++)
            for (int y = top - 3; y < top; y++)
                if (v[new(x, y, z)].Fill < 128) holes++;
            if (i is 1 or 10 or 30)
                output.WriteLine($"2:1-slope {tool} pass {i}: foot {v[foot].Fill}, drift {SumFill(v) - SumFill(before)}");
        }
        Assert.Equal(0, holes);
        Assert.Equal(SumFill(before), SumFill(v));
        Assert.True(v[foot].Fill >= 128, $"Expected 2:1 slope foot to rise past 128, got {v[foot].Fill}");
        AssertNoGhostBricksOrUnattachedHaze(v);
        Assert.Empty(EditOperations.RepairGround(v, Selection.Cuboid(new(0, top - 3, 0, 8, 12, 8)), CellMask.All));
    }

    [Theory]
    [InlineData(101, "area")]
    [InlineData(202, "firm")]
    [InlineData(303, "soft")]
    public void RandomSupportedHeightfieldsAcrossBrickSeamsConserveFillAndMatchSlabs(int seed, string tool)
    {
        var rng = new Random(seed);
        var heights = new int[24, 24];
        for (int z = 0; z < 24; z++)
        for (int x = 0; x < 24; x++)
            heights[x, z] = 2 + rng.Next(0, 12); // heights 2..13 cross y=8 brick boundary and include 1..11-cell steps
        var v = Surface((x, z) => heights[x - Box.X, z - Box.Z]);
        var before = v;
        for (int i = 1; i <= 15; i++)
        {
            var changes = Pass(v, 8, tool, i % 3 == 0 ? 1.0 : .5);
            Assert.Equal(0, changes.Sum(c => c.After.Fill - c.Before.Fill));
            if (i is 1 or 7 or 15)
            {
                var parts = new List<CellChange>[3];
                Parallel.For(0, 3, s =>
                {
                    using var slab = ComputeSlab.Open(new CellBox(-8, -8, -8 + s * 8, 24, 24, 8));
                    parts[s] = Pass(v, 8, tool, i % 3 == 0 ? 1.0 : .5);
                    Assert.Equal(1, slab.Calls);
                });
                Assert.Equal(changes, parts.SelectMany(p => p));
            }
            v = v.Apply(changes);
            foreach (var c in changes)
            {
                Assert.True(Mask.Matches(v, c.Position, c.Before));
                if (c.After.Fill == 0) continue;
                Assert.Equal(255, v[c.Position + Face.Down.Offset()].Fill);
                Assert.True(v[c.Position + Face.Up.Offset()].IsAir);
            }
            AssertNoGhostBricksOrUnattachedHaze(v);
        }
        Assert.Equal(SumFill(before), SumFill(v));
        Assert.Empty(EditOperations.RepairGround(v, Selection.Cuboid(new(0, 0, 0, 8, 15, 8)), CellMask.All));
    }

    private static long SumFill(CellVolume v)
    {
        long total = 0;
        foreach (var c in v.Cells) total += c.Fill;
        return total;
    }

    private static void AssertNoGhostBricksOrUnattachedHaze(CellVolume v)
    {
        var b = v.Bounds;
        var visBricks = new HashSet<(int, int, int)>();
        var subCells = new List<CellPos>();
        for (int z = b.Z; z < b.End.Z; z++)
        for (int y = b.Y; y < b.End.Y; y++)
        for (int x = b.X; x < b.End.X; x++)
        {
            var p = new CellPos(x, y, z);
            var c = v[p];
            if (c.Class == MaterialClass.Block || (c.Class == MaterialClass.Terrain && c.Fill >= 128))
                visBricks.Add((x >> 3, y >> 3, z >> 3));
            else if (c.Class == MaterialClass.Terrain && c.Fill is >= 1 and <= 127)
                subCells.Add(p);
        }
        foreach (var p in subCells)
        {
            var bk = (p.X >> 3, p.Y >> 3, p.Z >> 3);
            Assert.Contains(bk, visBricks);
            bool touchesVisible = false;
            for (int dz = -1; dz <= 1 && !touchesVisible; dz++)
            for (int dy = -1; dy <= 1 && !touchesVisible; dy++)
            for (int dx = -1; dx <= 1 && !touchesVisible; dx++)
            {
                if (dx == 0 && dy == 0 && dz == 0) continue;
                if (!p.TryOffset(new(dx, dy, dz), out var q) || !b.Contains(q)) { touchesVisible = true; break; }
                var n = v[q];
                if (n.Class == MaterialClass.Block || (n.Class == MaterialClass.Terrain && n.Fill >= 128))
                    touchesVisible = true;
            }
            Assert.True(touchesVisible, $"Unattached sub-isosurface haze at {p} (fill {v[p].Fill})");
        }
    }
}
