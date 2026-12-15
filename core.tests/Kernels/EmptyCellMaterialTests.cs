using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>Empty terrain cells (fill 0) keep a material the game reads ("air that knows its neighbour's surface"). Paint
/// and Recolour must never touch them; the shape-preserving repair (Smooth area, fragments=yes) resets them the way the
/// game leaves them without changing any fill.</summary>
public class EmptyCellMaterialTests
{
    private const byte RevelwoodDirt = 12, FertileRevelwood = 80, Stone = 2, RoughWood = 143;
    private static readonly CellBox Box = new(-4, -4, -4, 9, 9, 9);

    /// <summary>A 15–20° ramp-like ground: full cells below a partial surface cell, a material-only air cell above it
    /// (the game's own surface hint), plain air higher up.</summary>
    private static CellVolume Ramp(byte ground, byte hint)
    {
        var cells = new Cell[Box.Count];
        for (int z = Box.Z; z < Box.End.Z; z++)
        for (int x = Box.X; x < Box.End.X; x++)
        {
            int top = x / 3; // one step every three cells
            for (int y = Box.Y; y < Box.End.Y; y++)
                cells[Box.Index(new(x, y, z))] = y < top ? Cell.Of(ground) : y == top ? Cell.Of(ground, 130)
                    : y == top + 1 ? new Cell(hint) : Cell.Air;
        }
        return new(Box, cells);
    }

    private static void AssertEmptyCellsUntouched(CellVolume before, List<CellChange> changes)
    {
        Assert.NotEmpty(changes);
        foreach (var c in changes)
        {
            Assert.NotEqual(0, c.Before.Fill);
            Assert.Equal(c.Before.Fill, c.After.Fill);
        }
        var after = before.Apply(changes);
        foreach (var p in Selection.Cuboid(Box).Cells(Box))
            if (before[p].Fill == 0) Assert.Equal(before[p], after[p]);
    }

    [Theory]
    [InlineData(1.0, "none")]
    [InlineData(.5, "none")]
    [InlineData(1.0, "soft")]
    public void PaintBrushRepaintsMatterAndLeavesEmptyCellsMaterialAlone(double strength, string edge)
    {
        var ramp = Ramp(RevelwoodDirt, RevelwoodDirt);
        var pattern = new SinglePattern(FertileRevelwood);
        foreach (var kind in new[] { BrushKind.Paint, BrushKind.Replace })
        {
            var stroke = new BrushStroke(kind, default, 3, strength, ReplaceMaterial: RevelwoodDirt, Seed: 7);
            var changes = edge == "none" ? BrushOperations.Stroke(ramp, CellMask.All, pattern, stroke)
                : BrushOperations.Stroke(ramp, CellMask.All, pattern, stroke, p => Math.Max(.01, 1 - Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z) / 4));
            AssertEmptyCellsUntouched(ramp, changes);
            Assert.All(changes, c => Assert.Equal(FertileRevelwood, c.After.Material));
            // Partial surface cells are repainted too, with their fill.
            Assert.Contains(changes, c => c.Before.Fill == 130);
        }
    }

    [Fact]
    public void RecolourRepaintsMatterAndLeavesEmptyCellsMaterialAlone()
    {
        var ramp = Ramp(RevelwoodDirt, RevelwoodDirt);
        var all = Selection.Cuboid(Box);
        var pattern = new SinglePattern(FertileRevelwood);
        foreach (var mask in new[] { CellMask.All, CellMask.Materials([RevelwoodDirt]), CellMask.Materials([RevelwoodDirt]).And(CellMask.Solid) })
        {
            var changes = EditOperations.Tapestry(ramp, all, mask, pattern, MaterialClass.Terrain);
            AssertEmptyCellsUntouched(ramp, changes);
            Assert.Equal(ramp.Cells.ToArray().Count(c => c.Fill != 0), changes.Count);
        }
    }

    [Fact]
    public void RepairGivesEmptyCellsAboveGroundTheGroundsMaterialWithoutChangingAnyFill()
    {
        // After painting fertile soil over Revelwood dirt the hints above still say dirt; Shaper's Smooth/Dig left some empty.
        var painted = Ramp(FertileRevelwood, RevelwoodDirt);
        var cells = painted.Cells.ToArray();
        var bare = new CellPos(2, 1, 2); // x / 3 = 0, so the hint row is y = 1 here
        cells[Box.Index(bare)] = Cell.Air;
        var floating = new CellPos(-3, 3, -3);
        cells[Box.Index(floating)] = new Cell(FertileRevelwood);
        var roomAir = new CellPos(0, 3, 0);
        cells[Box.Index(roomAir)] = new Cell(RoughWood);
        var volume = new CellVolume(Box, cells);
        var inner = Selection.Cuboid(new(-3, -3, -3, 7, 7, 7));

        var changes = EditOperations.RepairGround(volume, inner, CellMask.All);

        Assert.NotEmpty(changes);
        Assert.All(changes, c => { Assert.Equal(0, c.Before.Fill); Assert.Equal(0, c.After.Fill); });
        var after = volume.Apply(changes);
        foreach (var p in inner.Cells(Box))
        {
            var below = after[p + new CellPos(0, -1, 0)];
            if (after[p].Fill == 0 && after[p].Material < 128 && below.Class == MaterialClass.Terrain)
                Assert.Equal(new Cell(FertileRevelwood), after[p]);
            Assert.Equal(volume[p].Fill, after[p].Fill);
        }
        Assert.Equal(new Cell(FertileRevelwood), after[bare]);
        Assert.Equal(Cell.Air, after[floating]);
        Assert.Equal(volume[roomAir], after[roomAir]);
        // Outside the selection nothing changes.
        Assert.All(changes, c => Assert.True(inner.Contains(c.Position)));
        // The repair is done in one go.
        Assert.Empty(EditOperations.RepairGround(after, inner, CellMask.All));
    }

    [Fact]
    public void RepairLeavesHintsBesideGroundAndUnknownSupportAlone()
    {
        var cells = new Cell[Box.Count];
        var wall = new CellPos(0, 0, 0);
        cells[Box.Index(wall)] = Cell.Of(Stone);
        cells[Box.Index(wall + new CellPos(0, -1, 0))] = Cell.Of(Stone);
        var beside = new CellPos(1, 0, 0);
        cells[Box.Index(beside)] = new Cell(FertileRevelwood);
        var edge = new CellPos(Box.X, 2, 0);
        cells[Box.Index(edge)] = new Cell(FertileRevelwood);
        var volume = new CellVolume(Box, cells);
        var changes = EditOperations.RepairGround(volume, Selection.Cuboid(Box), CellMask.All);
        Assert.DoesNotContain(changes, c => c.Position == beside || c.Position == edge);
        // The only change: the empty cell on top of the wall now carries the wall's material.
        var top = Assert.Single(changes);
        Assert.Equal(wall + new CellPos(0, 1, 0), top.Position);
        Assert.Equal(new Cell(Stone), top.After);
    }

    [Fact]
    public void RepairNeverGivesAnEmptyCellTheMaterialOfAFragmentItRemoves()
    {
        var cells = new Cell[Box.Count];
        var fragment = new CellPos(0, 0, 0);
        cells[Box.Index(fragment)] = Cell.Of(FertileRevelwood, 20);
        var above = fragment + new CellPos(0, 1, 0);
        cells[Box.Index(above)] = new Cell(FertileRevelwood);
        var volume = new CellVolume(Box, cells);
        var after = volume.Apply(EditOperations.RepairGround(volume, Selection.Cuboid(Box), CellMask.All));
        Assert.Equal(Cell.Air, after[fragment]);
        Assert.Equal(Cell.Air, after[above]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RepairRemovesExactlyTheFragmentsClearFragmentsRemovesAndChangesNoOtherFill(int seed)
    {
        var rng = new Random(seed);
        var cells = new Cell[Box.Count];
        for (int i = 0; i < cells.Length; i++)
        {
            int roll = rng.Next(100);
            cells[i] = roll < 15 ? Cell.Of((byte)(1 + roll % 3), (byte)rng.Next(1, 256)) : roll < 25 ? Cell.Of(12, (byte)rng.Next(1, 41))
                : roll < 30 ? new Cell((byte)(1 + roll % 127)) : roll < 32 ? new Cell((ushort)(200 + roll % 2), true) : Cell.Air;
        }
        var volume = new CellVolume(Box, cells);
        var all = Selection.Cuboid(new(-3, -3, -3, 7, 7, 7));
        var repair = EditOperations.RepairGround(volume, all, CellMask.All);
        var fragments = EditOperations.ClearFragments(volume, all, CellMask.All);
        Assert.Equal(fragments, repair.Where(c => c.Before.Fill != c.After.Fill || !c.Before.IsAir));
        Assert.All(repair.Except(fragments), c => { Assert.Equal(0, c.Before.Fill); Assert.Equal(0, c.After.Fill); Assert.True(c.Before.Material < 128); });
    }

    public static TheoryData<string, double> Edits() => new()
    {
        { "smooth", 1 }, { "smooth", .5 }, { "level", 1 }, { "level-deep", 1 }, { "level", .4 },
        { "dig-brush", 1 }, { "dig-brush", .6 }, { "smooth-brush", 1 }, { "smooth-brush", .3 }, { "level-brush", 1 },
    };

    [Theory]
    [MemberData(nameof(Edits))]
    public void RepairRightAfterSmoothDigOrLevelFindsNothingToChange(string edit, double strength)
    {
        // Ground as the game leaves it: the empty cell right above the surface carries the surface material.
        var ramp = Ramp(RevelwoodDirt, RevelwoodDirt);
        var area = Selection.Cuboid(new(-3, -3, -3, 7, 7, 7));
        // The radius-2.5 brush is entirely inside the level, fill-130 part of the ramp. Give it
        // a real bump so the follow-up repair is checked after a change, without eroding a plane.
        if (edit is "smooth" or "smooth-brush")
            ramp = ramp.Apply([new CellChange(default, ramp[default], Cell.Of(RevelwoodDirt))]);
        var pattern = new SinglePattern(RevelwoodDirt);
        Assert.Empty(EditOperations.RepairGround(ramp, area, CellMask.All));
        BrushStroke Brush(BrushKind kind) => new(kind, new(0, 0, 0), 2.5, strength, FlattenY: -1, Seed: 3);
        var (selection, changes) = edit switch
        {
            "smooth" => (area, EditOperations.Smooth(ramp, area, CellMask.All, pattern, strength)),
            "level" => (area, EditOperations.Flatten(ramp, area, CellMask.All, pattern, 0, strength)),
            "level-deep" => (area, EditOperations.Flatten(ramp, area, CellMask.All, pattern, -3, strength)),
            "dig-brush" => (Selection.Sphere(default, 2.5), BrushOperations.Stroke(ramp, CellMask.All, pattern, Brush(BrushKind.Dig))),
            "smooth-brush" => (Selection.Sphere(default, 2.5), BrushOperations.Stroke(ramp, CellMask.All, pattern, Brush(BrushKind.Smooth))),
            _ => (Selection.Sphere(default, 2.5), BrushOperations.Stroke(ramp, CellMask.All, pattern, Brush(BrushKind.Flatten))),
        };
        Assert.NotEmpty(changes);
        var after = ramp.Apply(changes);
        Assert.Empty(EditOperations.RepairGround(after, selection, CellMask.All));
        // Emptied ground keeps its material at fill 0 where it still touches ground, as the game and Kiln leave it.
        foreach (var c in changes.Where(c => c.Before.Class == MaterialClass.Terrain && c.After.Fill == 0))
        {
            var below = after[c.Position + new CellPos(0, -1, 0)];
            Assert.Equal(below.Class == MaterialClass.Terrain ? new Cell(below.Material) : c.After.Material == 0 ? Cell.Air : new Cell(c.Before.Material), c.After);
        }
    }

    [Fact]
    public void DigKeepsTheEmptiedSurfacesMaterialAndTheEmptyCellAboveTheNewGroundCarriesItsMaterial()
    {
        var cells = new Cell[Box.Count];
        for (int z = Box.Z; z < Box.End.Z; z++)
        for (int x = Box.X; x < Box.End.X; x++)
        {
            for (int y = Box.Y; y < 0; y++) cells[Box.Index(new(x, y, z))] = Cell.Of(Stone);
            cells[Box.Index(new(x, 0, z))] = Cell.Of(FertileRevelwood);
            cells[Box.Index(new(x, 1, z))] = new Cell(FertileRevelwood);
        }
        var volume = new CellVolume(Box, cells);
        var dug = volume.Apply(BrushOperations.Stroke(volume, CellMask.All, new SinglePattern(Stone), new BrushStroke(BrushKind.Dig, new(0, 0, 0), 0)));
        Assert.Equal(new Cell(Stone), dug[new(0, 0, 0)]); // right above the stone left below it
        Assert.Equal(new Cell(FertileRevelwood), dug[new(0, 1, 0)]); // untouched: still above fertile soil next door
        Assert.Equal(Cell.Of(Stone), dug[new(0, -1, 0)]);
    }

    [Fact]
    public void RepairHonoursMasksAndGivesTheSamePlanInSlabs()
    {
        var painted = Ramp(FertileRevelwood, RevelwoodDirt);
        var all = Selection.Cuboid(Box);
        var air = EditOperations.RepairGround(painted, all, CellMask.Materials([Stone]));
        Assert.Empty(air);
        var serial = EditOperations.RepairGround(painted, all, CellMask.All);
        Assert.NotEmpty(serial);
        var parts = new List<CellChange>[2];
        Parallel.For(0, 2, i =>
        {
            using var slab = ComputeSlab.Open(i == 0 ? new(Box.X, Box.Y, Box.Z, Box.SizeX, Box.SizeY, 4) : new(Box.X, Box.Y, Box.Z + 4, Box.SizeX, Box.SizeY, Box.SizeZ - 4));
            parts[i] = EditOperations.RepairGround(painted, all, CellMask.All);
        });
        Assert.Equal(serial, parts.SelectMany(p => p));
    }
}
