using Kiln;
using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;
using CoreBox = KilnShaper.Core.CellBox;

namespace KilnShaper.Tests;

/// <summary>Raise, Lower and Level get an area taller than the player marked. They change the ground that was marked, not the cellar
/// under it, the roof over it or a slot in a cliff.</summary>
public sealed class NearGroundTests
{
    private static readonly SinglePattern Dirt = new(5);

    /// <summary>One column from the bottom up: # full ground, + a partly filled cell, B a block, . nothing. The box leaves out its first
    /// and last cell, which are only read.</summary>
    private static (CellVolume Volume, Selection Area) Column(string cells)
    {
        var all = cells.Select(c => c switch { '#' => Cell.Of(5), '+' => Cell.Of(5, 200), 'B' => Cell.Of(200), _ => Cell.Air }).ToArray();
        return (new(new CoreBox(0, 0, 0, 1, cells.Length, 1), all), Selection.Cuboid(new CoreBox(0, 1, 0, 1, cells.Length - 2, 1)));
    }

    /// <summary>The column afterwards: # any ground.</summary>
    private static string After(string cells, IEnumerable<CellChange> changes)
    {
        var after = cells.Replace('+', '#').ToCharArray();
        foreach (var c in changes) after[c.Position.Y] = c.After.IsAir ? '.' : c.After.Class == MaterialClass.Block ? 'B' : '#';
        return new(after);
    }

    [Theory]
    [InlineData("######.........", "#########......")] // a hollow is filled from its floor
    [InlineData("#####+.........", "#########......")]
    [InlineData("###########....", "#########......")] // a bump goes
    [InlineData("#####..##......", "#####..##......")] // a cellar under it stays
    [InlineData("#####..B#......", "#####..B#......")]
    [InlineData("#####..B.......", "#####..B#......")]
    [InlineData("########....##.", "#########...##.")] // rock over it stays
    [InlineData("###############", "###############")] // a cliff isn't cut where the box ends
    [InlineData("...............", "........#......")] // no ground within reach: only what was marked
    public void Level_changes_the_ground_at_the_marked_height(string before, string after)
    {
        var (v, area) = Column(before);
        var near = NearGround.Levelled(v, area.Bounds, 8, 8, 8);
        Assert.Equal(after, After(before, EditOperations.Flatten(v, area, CellMask.All, Dirt, 8, near: near)));
    }

    [Theory]
    [InlineData("#####..........", 4, "#######........", "###............")]
    [InlineData("#####..........", 8, "#######........", "###............")] // marked over the ground
    [InlineData("#########......", 4, "###########....", "#######........")] // and in it
    [InlineData("#####......##..", 4, "#######....##..", "###........##..")] // a cave: its floor, not the rock over it
    [InlineData("#####.##.......", 4, "########.......", "###...##.......")] // raised up to the ledge over it
    [InlineData("###############", 4, "###############", "###############")] // a cliff: no slot in it
    [InlineData("...............", 4, "...............", "...............")]
    public void Raise_and_lower_move_the_ground_at_the_marked_height(string before, int marked, string raised, string lowered)
    {
        var (v, area) = Column(before);
        var near = NearGround.Moved(v, area.Bounds, marked);
        Assert.Equal(raised, After(before, EditOperations.RaiseLower(v, area, CellMask.All, Dirt, 2, near)));
        Assert.Equal(lowered, After(before, EditOperations.RaiseLower(v, area, CellMask.All, Dirt, -2, near)));
    }

    [Theory]
    [InlineData("ground.area.raise")]
    [InlineData("ground.area.lower")]
    [InlineData("ground.area.flatten")]
    public void The_card_says_what_was_marked_and_an_older_server_gets_no_taller_area_than_the_change_needs(string tool)
    {
        using var r = new ToolCardTests.Rig(ToolCardTests.Box(0, 10, 0, 6, 3, 4));
        Assert.True(r.Panel.Choose("ground", tool));
        var sent = r.Rest();
        Assert.Equal("10,12", sent.Args.Get(ShaperToolIds.Marked));
        Assert.True(sent.Selection!.Bounds.SizeY > 16);

        r.Session.ServerCan = ServerCan.AimedShapes;
        Assert.True(r.Panel.Choose("fill", "fill.set"));
        Assert.True(r.Panel.Choose("ground", tool));
        sent = r.Rest();
        Assert.False(sent.Args.Has(ShaperToolIds.Marked));
        Assert.Equal(sent.Op == "flatten" ? 3 : 4, sent.Selection!.Bounds.SizeY); // the marked three, and the one it moves by
    }
}
