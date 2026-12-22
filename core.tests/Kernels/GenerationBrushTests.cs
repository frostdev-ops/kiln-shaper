using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

public class GenerationBrushTests
{
    [Fact]
    public void EveryGeneratedShapeHasExactSmallVolumeOutput()
    {
        var box = new CellBox(-3, -3, -3, 9, 9, 9);
        var v = new CellVolume(box);
        var s = Selection.Cuboid(box);
        var pattern = new SinglePattern(7);
        CellPos[] cross = [new(0, 0, -1), new(0, -1, 0), new(-1, 0, 0), new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];
        void Check(Generation shape, CellPos[] expected)
        {
            var changes = ShapeOperations.Generate(v, s, CellMask.All, pattern, shape);
            OperationTests.Exact(changes, expected);
            Assert.All(changes, c => Assert.Equal(Cell.Of(7), c.After));
        }
        var sphereBounds = new CellBox(-1, -1, -1, 3, 3, 3);
        Check(new(GenerateKind.Sphere, sphereBounds), cross);
        Check(new(GenerateKind.HollowSphere, sphereBounds), cross.Where(p => p != default).ToArray());
        Check(new(GenerateKind.Ellipsoid, new(-2, 0, 0, 5, 1, 1)), Enumerable.Range(-2, 5).Select(x => new CellPos(x, 0, 0)).ToArray());
        CellPos[] footprint = [new(-1, 0, 0), new(0, 0, -1), new(0, 0, 0), new(1, 0, 0), new(0, 0, 1)];
        Check(new(GenerateKind.Cylinder, new(-1, 0, -1, 3, 3, 3)), Enumerable.Range(0, 3).SelectMany(y => footprint.Select(p => p + new CellPos(0, y, 0))).ToArray());
        Check(new(GenerateKind.Cone, new(-1, 0, -1, 3, 3, 3)), [..footprint, new(0, 1, 0), new(0, 2, 0)]);
        Check(new(GenerateKind.Pyramid, new(-1, 0, -1, 3, 3, 3)), [..Enumerable.Range(0, 9).Select(i => new CellPos(i % 3 - 1, 0, i / 3 - 1)), new(0, 1, 0), new(0, 2, 0)]);
        Check(new(GenerateKind.Arch, new(-1, 0, 0, 3, 2, 1)), [new(-1, 0, 0), new(1, 0, 0), new(0, 1, 0)]);
        Check(Generation.Line(new(0, 0, 0), new(2, 0, 0), 1), [new(0, 0, 0), new(1, 0, 0), new(2, 0, 0)]);
        Check(Generation.Line(new(0, 0, 0), new(0, 0, 0), 2), cross);
    }

    [Theory]
    [InlineData(9, 5, 3, 1)]
    [InlineData(9, 5, 3, 2)]
    [InlineData(8, 7, 1, 1)]
    [InlineData(3, 2, 2, 1)]
    [InlineData(5, 3, 1, 9)] // all band, nothing to open
    public void AnArchCanBeTurnedAndOpened(int across, int height, int depth, int band)
    {
        var plain = new Generation(GenerateKind.Arch, new(2, -1, 5, across, height, depth), band);
        var turned = Generation.Arch(new(5, -1, 2, depth, height, across), Face.East, band, opens: true);
        Assert.Throws<ArgumentOutOfRangeException>(() => Generation.Arch(plain.Bounds, Face.Up));
        var area = new CellBox(0, -3, 0, 16, 14, 16);
        var ground = new CellVolume(area, Enumerable.Repeat(Cell.Of(1), (int)area.Count).ToArray());
        var after = ShapeOperations.Generate(ground, Selection.Cuboid(area), CellMask.All, new SinglePattern(7), turned).ToDictionary(c => c.Position, c => c.After);
        for (int x = 0; x < 16; x++)
        for (int y = -3; y < 11; y++)
        for (int z = 0; z < 16; z++)
        {
            var p = new CellPos(x, y, z);
            bool built = plain.Contains(new(z, y, x)), open = turned.Empties(p);
            Assert.Equal(built, turned.Contains(p));
            Assert.False(plain.Empties(p));
            Assert.False(built && open);
            // open is what lies under the band: some of the band is above it, in its own column
            Assert.Equal(open, !built && turned.Bounds.Contains(p) && Enumerable.Range(1, height).Any(up => turned.Contains(new(x, y + up, z))));
            Assert.Equal(built ? Cell.Of(7) : open ? Cell.Air : Cell.Of(1), after.GetValueOrDefault(p, Cell.Of(1)));
        }
    }

    [Theory]
    [InlineData(2, 3, 1)]
    [InlineData(4, 4, 1)]
    [InlineData(4, 4, 2)]
    [InlineData(10, 5, 1)]
    [InlineData(16, 3, 2)]
    public void AnArchOfEvenWidthIsTheNextNarrowerOneWithItsMiddleTwice(int across, int height, int band)
    {
        var even = Generation.Arch(new(0, 0, 0, across, height, 1), Face.South, band, opens: true);
        var odd = Generation.Arch(new(0, 0, 0, across - 1, height, 1), Face.South, band, opens: true);
        for (int x = 0; x < across; x++)
        for (int y = 0; y < height; y++)
        {
            var same = new CellPos(x < across / 2 ? x : x - 1, y, 0);
            Assert.Equal(odd.Contains(same), even.Contains(new(x, y, 0)));
            Assert.Equal(odd.Empties(same), even.Empties(new(x, y, 0)));
        }
        Assert.True(even.Contains(new(across / 2, height - 1, 0))); // it reaches the top of its area
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(8)]
    public void AnEllipsoidIsAsWideAsItsBoxAtEveryHeight(int height)
    {
        var box = new CellBox(-4, 0, -4, 9, height, 9);
        var shape = new Generation(GenerateKind.Ellipsoid, box);
        var byCentres = Selection.Ellipsoid(box);
        var cells = Enumerable.Range(0, 9 * height * 9).Select(i => new CellPos(i % 9 - 4, i / 81, i / 9 % 9 - 4)).Where(shape.Contains).ToHashSet();
        Assert.Contains(new(-4, height / 2, 0), cells);
        Assert.Contains(new(0, height / 2, 4), cells);
        Assert.All(cells, p => Assert.Contains(new(p.X, height - 1 - p.Y, p.Z), cells)); // the same upside down
        // only the two middle rows of an even height gain cells; an odd height is what it always was
        Assert.All(cells.Where(p => !byCentres.Contains(p)), p => Assert.True(height % 2 == 0 && (p.Y == height / 2 || p.Y == height / 2 - 1)));
        Assert.All(byCentres.Cells(), p => Assert.Contains(p, cells));
    }

    [Fact]
    public void GenerationRespectsTargetSelectionMaskAndThickness()
    {
        var v = new CellVolume(new(-3, -3, -3, 7, 7, 7));
        var shape = Generation.Line(new(-2, 0, 0), new(2, 0, 0), 2);
        var changes = ShapeOperations.Generate(v, Selection.Cuboid(new(0, 0, 0, 1, 1, 1)), CellMask.Air, new SinglePattern(7), shape);
        OperationTests.Exact(changes, new CellPos(0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Generation.Line(default, default, 0));
        Assert.Throws<ArgumentException>(() => new Generation(GenerateKind.Sphere, new(0, 0, 0, 3, 4, 3)));
    }

    [Theory]
    [InlineData(BrushKind.Add, 0, 128)]
    [InlineData(BrushKind.Dig, 255, 128)]
    [InlineData(BrushKind.Smooth, 255, 146)]
    [InlineData(BrushKind.Flatten, 0, 128)]
    public void NumericBrushStrengthInterpolatesTerrain(BrushKind kind, byte initial, byte expected)
    {
        var v = new CellVolume(new(0, 0, 0, 1, 1, 1), [initial == 0 ? Cell.Air : Cell.Of(1, initial)]);
        var changes = BrushOperations.Stroke(v, CellMask.All, new SinglePattern(7), new(kind, default, 0, 0.5));
        var c = Assert.Single(changes);
        Assert.Equal(expected, c.After.Fill);
        Assert.Equal(initial == 0 ? 7 : 1, c.After.Material);
    }

    [Theory]
    [InlineData(BrushKind.Paint)]
    [InlineData(BrushKind.Replace)]
    public void MaterialBrushesKeepFillAndRequireTheirFromMaterial(BrushKind kind)
    {
        var v = new CellVolume(new(0, 0, 0, 2, 1, 1), [Cell.Of(1, 67), Cell.Of(2, 80)]);
        var changes = BrushOperations.Stroke(v, CellMask.All, new SinglePattern(7), new(kind, default, 2, 1, ReplaceMaterial: 1));
        if (kind == BrushKind.Replace) OperationTests.Exact(changes, new CellPos(0, 0, 0));
        else OperationTests.Exact(changes, new CellPos(0, 0, 0), new(1, 0, 0));
        Assert.Equal(67, changes[0].After.Fill);
        Assert.Equal(7, changes[0].After.Material);
        if (kind == BrushKind.Replace) Assert.Throws<ArgumentException>(() => BrushOperations.Stroke(v, CellMask.All, new SinglePattern(7), new(kind, default, 2, 1)));
    }

    [Fact]
    public void BuildingBrushStrengthUsesDeterministicCoverageNotPaintAsFill()
    {
        var v = new CellVolume(new(0, 0, 0, 20, 1, 1), Enumerable.Repeat(Cell.Of(143, 0), 20).ToArray());
        var options = new BrushStroke(BrushKind.Dig, new(9, 0, 0), 20, 0.5, Seed: 12);
        var a = BrushOperations.Stroke(v, CellMask.All, new SinglePattern(7), options);
        var b = BrushOperations.Stroke(v, CellMask.All, new SinglePattern(7), options);
        Assert.Equal(a, b);
        Assert.InRange(a.Count, 1, 19);
        Assert.All(a, c => Assert.Equal(Cell.Air, c.After));
        Assert.Empty(BrushOperations.Stroke(v, CellMask.All, new SinglePattern(7), options with { Strength = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => BrushOperations.Stroke(v, CellMask.All, new SinglePattern(7), options with { Strength = double.NaN }));
    }
}
