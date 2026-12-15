using System.Numerics;
using KilnShaper.Core;
using KilnShaper.Core.Clipboard;
using Xunit;

namespace KilnShaper.Core.Tests.Clipboard;

public sealed class ClipboardSiteTests
{
    private static readonly Cell Wood = Cell.Of(143, 0);
    private static readonly Cell Stone = Cell.Of(155, 0);
    private static readonly Cell Dirt = Cell.Of(2, 255);
    private static readonly Cell PartialDirt = Cell.Of(2, 120);

    /// <summary>Builds a 5x4x5 cottage with an open doorway on the south face (z=4, x=2, y=1..2)
    /// and a 1-cell exterior garden ring at z=5 (total 5x4x6).</summary>
    private static CellClipboard CottageWithDoorAndGarden()
    {
        int sx = 5, sy = 4, sz = 6;
        var b = new CellBox(0, 0, 0, sx, sy, sz);
        var cells = new Cell[b.Count];
        // Floor y=0 for x=0..4, z=0..4; garden row z=5 stays air
        for (int z = 0; z < 5; z++)
        for (int x = 0; x < 5; x++)
            cells[b.Index(x, 0, z)] = Stone;
        // Walls y=1..2 around perimeter of z=0..4, with door opening at x=2, z=4, y=1..2
        for (int y = 1; y <= 2; y++)
        for (int z = 0; z < 5; z++)
        for (int x = 0; x < 5; x++)
        {
            bool perimeter = x == 0 || x == 4 || z == 0 || z == 4;
            bool door = x == 2 && z == 4;
            if (perimeter && !door) cells[b.Index(x, y, z)] = Wood;
        }
        // Roof y=3 over x=0..4, z=0..4
        for (int z = 0; z < 5; z++)
        for (int x = 0; x < 5; x++)
            cells[b.Index(x, 3, z)] = Wood;
        var chair = new PropRecord(Guid.Parse("11111111-2222-3333-4444-555555555555"), new Vector3(2.5f, 1.0f, 2.5f), Yaw: 0);
        var bounds = new SitePropBounds(1.0, 0.5, 1.0, 1.5, 1.0, 1.5);
        return new CellClipboard(sx, sy, sz, cells, [chair]).WithPropBounds([bounds]);
    }

    [Fact]
    public void Exterior_air_is_harmless_by_default_while_interior_and_doorway_mark_for_clearance()
    {
        var clip = CottageWithDoorAndGarden();
        var empty = ClipboardSite.Empty(clip.Bounds);
        Assert.Equal(0, empty.ClearanceCount);
        Assert.Equal(0, empty.SupportCount);
        Assert.False(empty.HasAny);

        var site = empty.WithClearancePreset(clip, SiteClearancePreset.InteriorAndDoors);
        // Interior room cells (x=1..3, y=1..2, z=1..3) are marked for clearance
        for (int z = 1; z <= 3; z++)
        for (int y = 1; y <= 2; y++)
        for (int x = 1; x <= 3; x++)
            Assert.True(site.Clearance[clip.Bounds.Index(x, y, z)], $"interior ({x},{y},{z}) should clear");
        // Doorway opening (x=2, y=1..2, z=4) framed by jambs and lintel is marked for clearance
        Assert.True(site.Clearance[clip.Bounds.Index(2, 1, 4)]);
        Assert.True(site.Clearance[clip.Bounds.Index(2, 2, 4)]);
        // Exterior garden air (z=5) stays untouched
        for (int y = 0; y < clip.Bounds.SizeY; y++)
        for (int x = 0; x < clip.Bounds.SizeX; x++)
            Assert.False(site.Clearance[clip.Bounds.Index(x, y, 5)], $"exterior ({x},{y},5) must stay untouched");
        // Solid walls/floor/roof are never marked as clearance
        Assert.False(site.Clearance[clip.Bounds.Index(0, 1, 0)]);
        Assert.False(site.Clearance[clip.Bounds.Index(2, 0, 2)]);
        Assert.False(site.Clearance[clip.Bounds.Index(2, 3, 2)]);
    }

    [Fact]
    public void Floor_support_presets_and_validation_enforce_bottom_layer_bearing_and_material()
    {
        var clip = CottageWithDoorAndGarden();
        var site = ClipboardSite.Empty(clip.Bounds)
            .WithOptions(clip, maxDepth: 6, supportMaterial: 155)
            .WithSupportPreset(clip, SiteSupportPreset.FloorPerimeter);

        // 5x5 floor perimeter = 16 cells, interior floor (x=1..3, z=1..3) = 9 cells not marked
        Assert.Equal(16, site.SupportCount);
        Assert.True(site.Supports[clip.Bounds.Index(0, 0, 0)]);
        Assert.True(site.Supports[clip.Bounds.Index(4, 0, 4)]);
        Assert.False(site.Supports[clip.Bounds.Index(2, 0, 2)]);
        Assert.False(site.Supports[clip.Bounds.Index(0, 0, 5)]); // exterior air

        var corners = site.WithSupportPreset(clip, SiteSupportPreset.FloorCorners);
        Assert.Equal(4, corners.SupportCount);

        var all = site.WithSupportPreset(clip, SiteSupportPreset.FloorAll);
        Assert.Equal(25, all.SupportCount);

        // Support on y > 0 refused
        Assert.Throws<ArgumentException>(() => site.WithSupportCell(clip, new CellPos(0, 1, 0), true));
        // Support on air cell refused
        Assert.Throws<ArgumentException>(() => site.WithSupportCell(clip, new CellPos(0, 0, 5), true));
        // Clearance on solid cell refused
        Assert.Throws<ArgumentException>(() => site.WithClearanceCell(clip, new CellPos(0, 1, 0), true));
        // Supports without a support material refused
        Assert.Throws<ArgumentException>(() => site.WithOptions(clip, supportMaterial: 0));
        // Negative or excessive maxDepth refused
        Assert.Throws<ArgumentException>(() => site.WithOptions(clip, maxDepth: -1));
        Assert.Throws<ArgumentException>(() => site.WithOptions(clip, maxDepth: ClipboardSite.MaxAllowedDrop + 1));

        // Partial terrain cannot be a support point
        var partialCells = new[] { PartialDirt, Dirt };
        var partialClip = new CellClipboard(2, 1, 1, partialCells);
        var pSite = ClipboardSite.Empty(partialClip.Bounds).WithOptions(partialClip, maxDepth: 2, supportMaterial: 155);
        Assert.Throws<ArgumentException>(() => pSite.WithSupportCell(partialClip, new CellPos(0, 0, 0), true));
        var ok = pSite.WithSupportCell(partialClip, new CellPos(1, 0, 0), true);
        Assert.Equal(1, ok.SupportCount);
    }

    [Fact]
    public void Excluded_cells_cannot_be_clearance_or_support_and_quick_reset_clears_everything()
    {
        var cells = new[] { Stone, Cell.Air, Cell.Air, Wood };
        var included = new[] { false, false, true, true };
        var clip = new CellClipboard(2, 1, 2, cells, included: included);
        var site = ClipboardSite.Empty(clip.Bounds).WithOptions(clip, maxDepth: 4, supportMaterial: 155);

        Assert.Throws<ArgumentException>(() => site.WithSupportCell(clip, new CellPos(0, 0, 0), true));
        Assert.Throws<ArgumentException>(() => site.WithClearanceCell(clip, new CellPos(1, 0, 0), true));

        site = site.WithClearanceCell(clip, new CellPos(0, 0, 1), true)
            .WithSupportCell(clip, new CellPos(1, 0, 1), true)
            .WithOptions(clip, replaceBuildings: true);
        Assert.True(site.HasAny);

        var reset = site.Reset();
        Assert.False(reset.HasAny);
        Assert.Equal(0, reset.ClearanceCount);
        Assert.Equal(0, reset.SupportCount);
        Assert.Equal(0, reset.MaxDepth);
        Assert.Equal((byte)0, reset.SupportMaterial);
        Assert.False(reset.ReplaceBuildings);
    }

    [Fact]
    public void Rotate_and_mirror_transform_site_masks_and_prop_bounds_consistently()
    {
        var baseClip = CottageWithDoorAndGarden();
        var site = ClipboardSite.Empty(baseClip.Bounds)
            .WithClearanceCell(baseClip, new CellPos(2, 1, 4), true)
            .WithOptions(baseClip, maxDepth: 5, supportMaterial: 155)
            .WithSupportCell(baseClip, new CellPos(0, 0, 0), true);
        var clip = baseClip.WithSite(site);

        // Four quarter turns restore masks and prop bounds identically
        var turned = clip;
        for (int i = 0; i < 4; i++) turned = turned.Rotate(90);
        Assert.NotNull(turned.Site);
        Assert.True(turned.Site!.Clearance.SequenceEqual(clip.Site!.Clearance));
        Assert.True(turned.Site.Supports.SequenceEqual(clip.Site.Supports));
        Assert.Equal(clip.PropBounds![0].MinX, turned.PropBounds![0].MinX, 6);
        Assert.Equal(clip.PropBounds[0].MaxZ, turned.PropBounds[0].MaxZ, 6);

        // Single quarter turn maps (x, y, z) -> (z, y, sizeX - 1 - x)
        var q1 = clip.Rotate(90);
        Assert.True(q1.Site!.Clearance[q1.Bounds.Index(4, 1, 2)]);
        Assert.True(q1.Site.Supports[q1.Bounds.Index(0, 0, 4)]);

        // Horizontal mirror preserves supports and reflects coordinates; UpDown mirror drops supports cleanly
        var ew = clip.Mirror(MirrorAxis.EastWest);
        Assert.True(ew.Site!.Supports[ew.Bounds.Index(4, 0, 0)]);
        var ud = clip.Mirror(MirrorAxis.UpDown);
        Assert.Equal(0, ud.Site!.SupportCount);
        Assert.True(ud.Site.Clearance[ud.Bounds.Index(2, 2, 4)]);
    }

    [Fact]
    public void TryWithoutTerrain_preserves_valid_site_masks_and_drops_shifted_floor_supports()
    {
        var b = new CellBox(0, 0, 0, 2, 2, 1);
        var cells = new Cell[b.Count];
        cells[b.Index(0, 0, 0)] = Dirt;
        cells[b.Index(1, 0, 0)] = Dirt;
        cells[b.Index(0, 1, 0)] = Wood;
        cells[b.Index(1, 1, 0)] = Cell.Air;
        var clip = new CellClipboard(2, 2, 1, cells);
        var site = ClipboardSite.Empty(clip.Bounds)
            .WithClearanceCell(clip, new CellPos(1, 1, 0), true)
            .WithOptions(clip, maxDepth: 4, supportMaterial: 155)
            .WithSupportCell(clip, new CellPos(0, 0, 0), true);
        clip = clip.WithSite(site);

        Assert.True(clip.TryWithoutTerrain(out var filtered, out var offset));
        Assert.Equal(new CellPos(0, 1, 0), offset);
        Assert.NotNull(filtered!.Site);
        // Old dirt support at y=0 was stripped out; new y=0 has Wood (not previously marked)
        Assert.Equal(0, filtered.Site!.SupportCount);
        // Only the Wood cell remains in tight bounds (1x1x1), so clearance at (1,1,0) was cropped cleanly
        Assert.Equal(0, filtered.Site.ClearanceCount);
    }

    [Fact]
    public void QuarterTurn_and_TryWithoutTerrain_keep_tight_prop_bounds_containing_prop_origin()
    {
        // Tight collider touching prop origin at x=0.1f in a 5-cell wide box: (float)(5 - 0.1f) * 0.5 > 2.5 - 0.1f * 0.5 by 1 ULP.
        var b = new CellBox(0, 0, 0, 5, 3, 5);
        var cells = new Cell[b.Count];
        cells[b.Index(0, 0, 0)] = Dirt;
        cells[b.Index(2, 1, 2)] = Wood;
        var pos = new Vector3(0.1f, 1.0f, 0.2f);
        var prop = new PropRecord(Guid.Parse("11111111-2222-3333-4444-555555555555"), pos, Yaw: 0);
        double ox = pos.X * Cell.Metres, oy = pos.Y * Cell.Metres, oz = pos.Z * Cell.Metres;
        var tight = new SitePropBounds(ox, oy, oz, ox + 0.3, oy + 0.5, oz + 0.3);
        var clip = new CellClipboard(5, 3, 5, cells, [prop]).WithPropBounds([tight]);

        for (int turns = 1; turns <= 4; turns++)
        {
            var rotated = clip.Rotate(turns * 90);
            Assert.NotNull(rotated.PropBounds);
            var rp = rotated.Props[0].Position;
            Assert.True(rotated.PropBounds![0].Contains(rp.X * Cell.Metres, rp.Y * Cell.Metres, rp.Z * Cell.Metres),
                $"Turn {turns} pushed prop origin outside its tight collider bounds.");
            // Re-attaching must also pass WithPropBounds validation.
            _ = rotated.WithPropBounds(rotated.PropBounds);
        }

        Assert.True(clip.TryWithoutTerrain(out var cropped, out _));
        Assert.NotNull(cropped!.PropBounds);
        var cp = cropped.Props[0].Position;
        Assert.True(cropped.PropBounds![0].Contains(cp.X * Cell.Metres, cp.Y * Cell.Metres, cp.Z * Cell.Metres));
    }

    [Fact]
    public void Mirror_drops_prop_bounds_so_site_fit_fails_closed_instead_of_using_wrong_reflected_collider()
    {
        var b = new CellBox(0, 0, 0, 4, 4, 4);
        var cells = new Cell[b.Count];
        cells[b.Index(0, 0, 0)] = Wood;
        // Off-center bench extending +0.4m along +X from its origin; EW mirror leaves Yaw=0 so mirroring the AABB would put it on -X!
        var prop = new PropRecord(Guid.Parse("11111111-2222-3333-4444-555555555555"), new Vector3(1.0f, 1.0f, 1.0f), Yaw: 0);
        var box = new SitePropBounds(0.5, 0.5, 0.4, 0.9, 1.0, 0.6);
        var clip = new CellClipboard(4, 4, 4, cells, [prop]).WithPropBounds([box]);

        Assert.Null(clip.Mirror(MirrorAxis.EastWest).PropBounds);
        Assert.Null(clip.Mirror(MirrorAxis.NorthSouth).PropBounds);
        Assert.Null(clip.Mirror(MirrorAxis.UpDown).PropBounds);
    }

    [Fact]
    public void DetectInteriorClearance_clears_walled_roofed_room_without_solid_floor()
    {
        // Walled 6x3x6 hut (interior 4x2x4 > 3-cell doorway frame) with roof at y=2 and open bottom (e.g., dirt floor removed by terrain=no),
        // plus 1-cell exterior margin at x=0/7, z=0/7.
        var b = new CellBox(0, 0, 0, 8, 3, 8);
        var cells = new Cell[b.Count];
        for (int z = 1; z <= 6; z++)
        for (int y = 0; y <= 2; y++)
        for (int x = 1; x <= 6; x++)
        {
            bool wall = x is 1 or 6 || z is 1 or 6;
            bool roof = y == 2;
            if (wall || roof) cells[b.Index(x, y, z)] = Wood;
        }
        var clip = new CellClipboard(8, 3, 8, cells);
        var clear = ClipboardSite.DetectInteriorClearance(clip, includeDoorways: false);

        Assert.True(clear[b.Index(3, 0, 3)], "Interior ground-level air enclosed by 4 walls and roof should clear.");
        Assert.True(clear[b.Index(3, 1, 3)], "Interior room air enclosed by 4 walls and roof should clear.");
        Assert.False(clear[b.Index(0, 0, 0)], "Exterior yard air must stay untouched.");
    }
}
