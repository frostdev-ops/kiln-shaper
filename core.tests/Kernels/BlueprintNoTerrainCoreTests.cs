using System.Numerics;
using KilnShaper.Core;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

public sealed class BlueprintNoTerrainCoreTests
{
    private static readonly Guid Template = Guid.Parse("00000000-0000-0000-0000-000000000007");

    [Fact]
    public void TryWithoutTerrain_omits_terrain_preserves_painted_and_unpainted_blocks_and_crops_bounds()
    {
        var box = new CellBox(0, 0, 0, 5, 5, 5);
        var cells = new Cell[box.Count];
        cells[box.Index(0, 0, 0)] = Cell.Of(1, 255);          // terrain
        cells[box.Index(0, 1, 0)] = new Cell(1);              // empty terrain hint
        cells[box.Index(4, 4, 4)] = Cell.Of(5, 120);          // partial terrain
        cells[box.Index(1, 2, 2)] = Cell.Of(140, 200);        // painted building block
        cells[box.Index(2, 3, 3)] = new Cell(200, true);      // unpainted occupied building block
        cells[box.Index(3, 2, 2)] = new Cell(201, false);     // unoccupied stale building cell

        var prop = new PropRecord(Template, new(2.25f, 3.5f, 3.25f), 0.3, 0.1, 0.2, IsAsymmetric: true, ItemId: 77, Scale: 2.5f);
        var clip = new CellClipboard(5, 5, 5, cells, [prop]);

        Assert.True(clip.TryWithoutTerrain(out var filtered, out var offset));
        Assert.NotNull(filtered);
        Assert.Equal(new CellPos(1, 2, 2), offset);
        Assert.Equal(new CellBox(0, 0, 0, 2, 2, 2), filtered!.Bounds);
        Assert.Equal(Cell.Of(140, 200), filtered.Cells[filtered.Bounds.Index(0, 0, 0)]);
        Assert.Equal(new Cell(200, true), filtered.Cells[filtered.Bounds.Index(1, 1, 1)]);
        Assert.All(filtered.Cells.ToArray(), c => Assert.NotEqual(MaterialClass.Terrain, c.Class));

        var shifted = Assert.Single(filtered.Props.ToArray());
        Assert.Equal(new Vector3(1.25f, 1.5f, 1.25f), shifted.Position);
        Assert.Equal((0.3, 0.1, 0.2, 2.5f, 77u, true), (shifted.Yaw, shifted.Pitch, shifted.Roll, shifted.Scale, shifted.ItemId, shifted.IsAsymmetric));
    }

    [Fact]
    public void TryWithoutTerrain_with_prop_outside_blocks_crops_to_include_prop_anchor()
    {
        var box = new CellBox(0, 0, 0, 6, 6, 6);
        var cells = new Cell[box.Count];
        cells[box.Index(0, 0, 0)] = Cell.Of(1, 255);
        cells[box.Index(1, 1, 1)] = Cell.Of(140, 255);
        var prop = new PropRecord(Template, new(4.25f, 3.5f, 2.75f));
        var clip = new CellClipboard(6, 6, 6, cells, [prop]);

        Assert.True(clip.TryWithoutTerrain(out var filtered, out var offset));
        Assert.Equal(new CellPos(1, 1, 1), offset);
        Assert.Equal(new CellBox(0, 0, 0, 4, 3, 2), filtered!.Bounds);
        Assert.Equal(new Vector3(3.25f, 2.5f, 1.75f), Assert.Single(filtered.Props.ToArray()).Position);
    }

    [Fact]
    public void TryWithoutTerrain_on_prop_only_volume_crops_to_prop_anchor_with_air()
    {
        var box = new CellBox(0, 0, 0, 4, 5, 4);
        var cells = new Cell[box.Count];
        cells[box.Index(0, 0, 0)] = Cell.Of(1, 255);
        var prop = new PropRecord(Template, new(2.5f, 3.25f, 1.75f));
        var clip = new CellClipboard(4, 5, 4, cells, [prop]);

        Assert.True(clip.TryWithoutTerrain(out var filtered, out var offset));
        Assert.Equal(new CellPos(2, 3, 1), offset);
        Assert.Equal(new CellBox(0, 0, 0, 1, 1, 1), filtered!.Bounds);
        Assert.Equal([Cell.Air], filtered.Cells.ToArray());
        Assert.Equal(new Vector3(0.5f, 0.25f, 0.75f), Assert.Single(filtered.Props.ToArray()).Position);
    }

    [Fact]
    public void TryWithoutTerrain_returns_false_when_nothing_remains_and_works_with_WithoutProps()
    {
        var terrainOnly = new CellClipboard(2, 2, 2, Enumerable.Repeat(Cell.Of(1, 255), 8).ToArray());
        Assert.False(terrainOnly.TryWithoutTerrain(out var none, out var offset));
        Assert.Null(none);
        Assert.Equal(default, offset);

        var terrainAndProp = new CellClipboard(2, 2, 2, Enumerable.Repeat(Cell.Of(1, 255), 8).ToArray(), [new(Template, new(1.5f, 1.5f, 1.5f))]);
        Assert.False(terrainAndProp.WithoutProps().TryWithoutTerrain(out _, out _));

        var mixed = new CellClipboard(3, 3, 3,
            Enumerable.Range(0, 27).Select(i => i == 13 ? Cell.Of(140, 255) : Cell.Of(1, 255)).ToArray(),
            [new(Template, new(0.5f, 0.5f, 0.5f))]);
        Assert.True(mixed.WithoutProps().TryWithoutTerrain(out var blocksOnly, out var blockOffset));
        Assert.Equal(new CellPos(1, 1, 1), blockOffset);
        Assert.Equal(new CellBox(0, 0, 0, 1, 1, 1), blocksOnly!.Bounds);
        Assert.Empty(blocksOnly.Props.ToArray());
    }

    [Fact]
    public void TryWithoutTerrain_preserves_irregular_included_mask_and_mirrored_flag()
    {
        var vol = new CellVolume(new(0, 0, 0, 3, 1, 3), Enumerable.Repeat(Cell.Of(140, 255), 9).ToArray());
        var sel = Selection.Cylinder(vol.Bounds);
        var copied = ClipboardOperations.Copy(vol, sel, [new(Template, new(1.5f, 0.5f, 1.5f), IsAsymmetric: true)]).Mirror(MirrorAxis.EastWest);
        Assert.True(copied.TryWithoutTerrain(out var filtered, out var offset));
        Assert.Equal(default, offset);
        Assert.Equal(copied.Included.ToArray(), filtered!.Included.ToArray());
        Assert.True(filtered.HasMirroredAsymmetricProps);
    }
}
