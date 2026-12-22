using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;
using Rig = KilnShaper.Tests.ToolCardTests.Rig;

namespace KilnShaper.Tests;

/// <summary>A tool's numbers are one thing: what the wheel sets in the world is what its card shows, what is sent and what comes back
/// with the tool, and nothing another tool or a typed command had.</summary>
public sealed class ToolNumbersTests
{
    private static void Wheel(Rig r, int steps, KeyMods mods = KeyMods.Shift) => Assert.True(r.Panel.ArmedTool!.TryWheel(steps, mods, false));

    [Fact]
    public void A_brush_put_away_keeps_the_size_the_wheel_gave_it()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("ground", "ground.dig"));
        Wheel(r, 5); Wheel(r, -8, KeyMods.Alt);
        r.Panel.Disarm(); // Esc
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        Assert.Equal("4", r.Draft("shapes.sphere")[ShaperToolIds.Radius]);
        Assert.True(r.Panel.Choose("ground", "ground.dig"));
        Assert.Equal(("9", "0.6"), (r.Draft("ground.dig")[ShaperToolIds.Radius], r.Draft("ground.dig")[ShaperToolIds.Strength]));
    }

    [Fact]
    public void Another_material_leaves_the_brush_as_big_as_the_wheel_made_it()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("ground", "ground.paint"));
        Wheel(r, 5);
        r.Panel.Tick();
        r.Panel.SetMaterial(12);
        Assert.Equal("9", ((KilnShaper.Ops.BrushDabTool)r.Panel.ArmedTool!).Settings[ShaperToolIds.Radius]);
    }

    [Theory]
    [InlineData("sphere", ShaperToolIds.Radius, "shapes.sphere", "4")]
    [InlineData("line", ShaperToolIds.Thickness, "shapes.line", "1")]
    [InlineData("clearcube", ShaperToolIds.Size, "fill.clearcube", null)]
    [InlineData("brush", ShaperToolIds.Radius, "ground.add", "4")]
    public void A_typed_tool_s_wheel_changes_no_card(string op, string number, string tool, string? first)
    {
        using var r = new Rig();
        string job = tool[..tool.IndexOf('.')];
        Assert.True(r.Panel.Choose(job, tool));
        string own = r.Draft(tool)[number];
        if (first is not null) Assert.Equal(first, own);
        Assert.True(r.Panel.ArmTool(new(op, Parameters: new Dictionary<string, string> { [number] = "12" })));
        Wheel(r, 4);
        r.Panel.Tick();
        Assert.True(r.Panel.Choose(job, tool));
        Assert.Equal(own, r.Draft(tool)[number]);
    }

    [Fact]
    public void A_shape_s_card_has_only_the_rows_that_do_something()
    {
        ShaperPanel.ShapeRows Rows(string id, bool fits = false, bool aims = true) => ShaperPanel.ShapeRows.Of(ToolCardTests.Variant(id), fits, aims);
        Assert.Equal(new(Across: true, Height: false, Thickness: false, Depth: false, Opening: false), Rows("shapes.sphere"));
        Assert.Equal(new(false, false, true, false, false), Rows("shapes.line")); // it runs between two clicks
        Assert.Equal(new(true, true, true, true, true), Rows("shapes.arch"));
        Assert.Equal(new(false, false, true, false, true), Rows("shapes.arch", fits: true));
        Assert.Equal(new(true, true, true, false, false), Rows("shapes.arch", aims: false)); // Kiln Shaper 1.7.2 knows neither
    }
}
