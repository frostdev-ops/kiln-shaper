using System.Reflection;
using System.Runtime.CompilerServices;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PanelFragmentRepairTests
{
    internal static void SetRepair(ShaperPanel panel, bool only)
    {
        var change = typeof(ShaperPanel).GetMethod("SetFragmentRepair", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(change);
        change.Invoke(panel, [only]);
    }

    [Fact]
    public void Smooth_card_wires_the_visual_repair_toggle_and_its_help()
    {
        string source = File.ReadAllText(Path.Combine(Root(), "src/Panel/ShaperPanel.Drawing.cs"));
        Assert.Contains("ui.Toggle(FragmentRepairOption, ref only)", source);
        Assert.Contains("SetFragmentRepair(only)", source);
        Assert.Contains("PanelLayout.Note(ui, FragmentRepairHelp)", source);
    }

    private static string Root([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, ".."));

    [Fact]
    public void Repair_previews_and_applies_the_same_selection_and_options_then_can_be_undone()
    {
        long now = 1000;
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session) { Clock = () => now };
        panel.SetGrid(.5, default);
        Assert.True(panel.Choose("ground", "ground.area.smooth"));
        SetRepair(panel, true);
        Assert.True(panel.EnterLine().Ready); // No material has been picked.
        Assert.StartsWith("Clear floating bits", panel.EnterLine().Text);
        Assert.Equal("Shaper mode · Clear floating bits · marked area", ShaperModeText.Badge(panel.ToolSummary));
        now += 300;
        panel.Tick();
        var preview = Assert.Single(session.Sent);
        Assert.Equal("smooth", preview.Op);
        Assert.True(preview.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("yes", preview.Args.Get("fragments"));
        Assert.False(preview.Args.Has("material"));
        Assert.False(preview.Args.Has("pattern"));
        Assert.Equal("0", preview.Args.Get("strength")); // An older server refuses this instead of smoothing.
        Assert.False(panel.Apply());
        session.Answer(preview.Id);
        panel.Tick();
        Assert.False(panel.Apply()); // A cell-edit preview also needs its surface pages.
        session.Surface(preview.Id);
        panel.Tick();
        Assert.True(panel.Apply());
        var apply = session.Sent[1];
        Assert.Equal("smooth", apply.Op);
        Assert.Equal("yes", apply.Args.Get("fragments"));
        Assert.False(apply.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal(preview.Selection, apply.Selection);
        Assert.Equal(preview.Seed, apply.Seed);
        session.Answer(apply.Id);
        panel.Tick();
        Assert.Equal(1, Assert.Single(panel.History.Entries).Id);
        Assert.True(panel.Stage(new("undo")));
        var undoPreview = session.Sent[^1];
        Assert.Equal("undo", undoPreview.Op);
        session.Answer(undoPreview.Id, data: new ShaperArgs().Set("steps", 1).Set("to", 1));
        panel.Tick();
        Assert.True(panel.Apply());
        Assert.Equal("undo", session.Sent[^1].Op);
        Assert.Equal(1, session.Sent[^1].Args.GetLong("to"));
    }

    [Fact]
    public void Changing_repair_mode_invalidates_the_preview_and_off_restores_normal_smoothing()
    {
        long now = 1000;
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session) { Clock = () => now };
        panel.SetGrid(.5, default);
        panel.Choose("ground", "ground.area.smooth");
        SetRepair(panel, true);
        now += 300; panel.Tick();
        var old = Assert.Single(session.Sent);
        SetRepair(panel, false);
        session.Answer(old.Id); session.Surface(old.Id); panel.Tick();
        Assert.False(panel.Apply());
        now += 300; panel.Tick();
        var normal = session.Sent[^1];
        Assert.Equal("smooth", normal.Op);
        Assert.False(normal.Args.Has("fragments"));
        Assert.Equal("1", normal.Args.Get("strength"));
        Assert.StartsWith("Smooth area", panel.EnterLine().Text);
        Assert.DoesNotContain("Clear floating bits", panel.ToolSummary ?? "");
    }

    [Fact]
    public void Repair_option_does_not_leak_to_brushes_or_other_area_tools()
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        panel.Choose("ground", "ground.area.smooth");
        SetRepair(panel, true);
        foreach (string id in new[] { "ground.smooth", "ground.area.flatten", "ground.area.raise" })
        {
            panel.Choose("ground", id);
            Assert.False(panel.DraftFor(panel.CurrentVariant!).Parameters!.ContainsKey("fragments"));
            Assert.DoesNotContain("Clear floating bits", panel.ToolSummary ?? "");
        }
    }
}
