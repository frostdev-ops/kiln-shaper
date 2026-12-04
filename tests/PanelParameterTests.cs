using System.Reflection;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelParameterTests
{
    [Fact] public void An_unpicked_source_material_is_absent_not_an_air_replacement_mask()
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        var draft = (PanelDraft)typeof(ShaperPanel).GetMethod("BuildDraft", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, ["replace"])!;
        Assert.False(draft.Parameters!.ContainsKey("from"));
    }
    [Fact] public void Selection_sized_shapes_omit_explicit_radius_size_and_height()
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        typeof(ShaperPanel).GetField("useSelectionSize", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(panel, true);
        var draft = (PanelDraft)typeof(ShaperPanel).GetMethod("BuildDraft", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, ["sphere"])!;
        Assert.False(draft.Parameters!.ContainsKey("radius")); Assert.False(draft.Parameters.ContainsKey("size")); Assert.False(draft.Parameters.ContainsKey("height"));
    }
    [Fact] public void An_armed_arch_stands_on_the_target_floor_with_two_radius_plus_one_width()
    {
        var session = new PanelSessionTests.Session(); using var panel = new ShaperPanel(session);
        panel.ArmTool(new("arch", Parameters: new Dictionary<string, string> { ["radius"] = "4", ["height"] = "8" }));
        panel.ArmedTool!.Primary(new(new(10, 20, 30), false, KeyMods.None, false));
        var bounds = session.Sent[0].Selection!.Bounds;
        Assert.Equal(20, bounds.Y); Assert.Equal(9, bounds.SizeX); Assert.Equal(8, bounds.SizeY);
    }
}
