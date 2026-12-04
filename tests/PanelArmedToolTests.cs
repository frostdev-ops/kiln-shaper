using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelArmedToolTests
{
    [Fact] public void Armed_brush_dabs_at_aim_one_at_a_time_and_disarms_one_layer()
    {
        var session = new PanelSessionTests.Session(); using var p = new ShaperPanel(session);
        Assert.True(p.ArmTool(new("brush", Parameters: new Dictionary<string, string> { ["radius"] = "2", ["kind"] = "add" }), "Brush: Add", 10));
        var tool = Assert.IsAssignableFrom<IShaperTool>(p.ArmedTool);
        var click = new ShaperToolClick(new(10, 20, 30), false, KeyMods.None, false);
        tool.Primary(click); Assert.False(p.HasPreview);
        Assert.False(Assert.Single(session.Sent).Flags.HasFlag(RequestFlags.Preview));
        tool.Primary(click); Assert.Single(session.Sent);       // the first dab is still on its way
        session.Answer(1); p.Tick(); tool.Primary(click);
        Assert.Equal(2, session.Sent.Count); Assert.Equal("10,20,30", session.Sent[1].Args.GetString("center"));
        Assert.Equal(2, session.Sent[1].Args.GetInt("radius")); // 2 × 2 + 1 = 5 cells across, around the aim
        Assert.False(session.Sent[1].Flags.HasFlag(RequestFlags.Preview));
        p.Disarm(); Assert.Null(p.ArmedTool);
    }
    [Fact] public void Shift_wheel_changes_size_and_Q_wheel_moves_the_next_preview_up()
    {
        var session = new PanelSessionTests.Session(); using var p = new ShaperPanel(session);
        p.ArmTool(new("brush", Parameters: new Dictionary<string, string> { ["radius"] = "2" }), "Brush");
        var tool = p.ArmedTool!;
        Assert.True(tool.TryWheel(1, KeyMods.Shift, false)); Assert.True(tool.TryWheel(2, KeyMods.None, true));
        tool.Primary(new(new(0, 0, 0), false, KeyMods.None, false)); // on the ground: a brush never dabs in the air
        Assert.Equal(3, session.Sent[0].Args.GetInt("radius")); Assert.Equal("0,2,0", session.Sent[0].Args.GetString("center"));
    }
}
