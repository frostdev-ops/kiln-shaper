using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;
namespace KilnShaper.Tests;

/// <summary>panel-a: the panel's Direction A behaviour on the host (no overlay): Tab hold/release, picks, auto preview,
/// brush arming. Drawing needs the game.</summary>
[Collection("PanelBrushFactory")]
public sealed class PanelDirectionATests
{
    private static ShaperPanel Panel(PanelSessionTests.Session session, out Func<long> advance, long step = 0)
    {
        long now = 1000;
        var p = new ShaperPanel(session) { Clock = () => now };
        p.SetMaterials([new MaterialChoice(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4)), new MaterialChoice(3, "Grassy Soil", "Ground", new(78), new(1, 2, 3, 4))]);
        advance = () => now += step;
        return p;
    }

    [Fact] public void Tab_with_nothing_armed_opens_the_ring_and_releasing_on_fill_keeps_the_card_open()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        p.TabDown();
        Assert.True(p.IsOpen); Assert.Equal(PaletteMode.Held, p.Palette.Mode);
        p.PalettePointer(0, -180);
        p.TabUp();
        Assert.Equal(PaletteMode.Closed, p.Palette.Mode);
        Assert.True(p.IsOpen);                                  // the card stays for an area tool
        Assert.Equal("fill", p.CurrentJob?.Id); Assert.Equal("set", p.CurrentVariant?.Op);
    }

    [Fact] public void A_tap_leaves_the_ring_open_and_Tab_again_goes_back_to_the_world()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        p.TabDown(); p.TabUp();
        Assert.Equal(PaletteMode.Browsing, p.Palette.Mode); Assert.True(p.IsOpen);
        p.TabDown();
        Assert.False(p.IsOpen); Assert.Equal(PaletteMode.Closed, p.Palette.Mode);
    }

    [Fact] public void Picking_an_aimed_shape_arms_it_and_closes_the_panel_so_the_world_is_free()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        p.TabDown(); p.PalettePointer(150, -150); p.TabUp();
        Assert.False(p.IsOpen);
        Assert.Equal("Ball", p.ArmedTool?.Name);
        Assert.Empty(session.Sent);                              // nothing is sent until the player clicks in the world
    }

    [Fact] public void Number_keys_open_a_jobs_card_and_admin_pills_need_the_grant()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        p.TabDown(); p.TabUp();
        Assert.True(p.JumpTo(5)); Assert.Equal("blueprints", p.CurrentJob?.Id); Assert.Equal(PaletteMode.Closed, p.Palette.Mode);
        Assert.True(p.OpenJob("chests"));
        session.Grant = session.Grant with { Admin = false, Tabs = ShaperTabs.Builder };
        Assert.False(p.OpenJob("chests")); Assert.False(p.JumpTo(9));
    }

    [Fact] public void Area_tool_previews_by_itself_after_a_quiet_moment_and_the_newest_choice_wins()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later, step: 100);
        p.SetGrid(.5, default);
        Assert.True(p.Choose("fill", "fill.walls"));
        later(); p.Tick();
        Assert.Empty(session.Sent);                              // still inside the 250 ms pause
        Assert.True(p.Choose("fill", "fill.floor"));             // a newer change restarts the pause
        later(); later(); p.Tick(); Assert.Empty(session.Sent);
        later(); p.Tick();
        var preview = Assert.Single(session.Sent);
        Assert.Equal("floor", preview.Op); Assert.True(preview.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("1", preview.Args.Get("preview.auto"));
        later(); later(); later(); p.Tick(); Assert.Single(session.Sent); // no change, no new request
        session.Answer(preview.Id); p.Tick();
        Assert.True(p.Apply());
        Assert.Equal("floor", session.Sent[1].Op);
        Assert.False(session.Sent[1].Args.Has("preview.auto"));   // applies never carry the auto key
    }

    [Fact] public void Auto_preview_waits_for_what_the_tool_needs_and_follows_a_new_area()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later, step: 300);
        session.Selection = session.Selection with { Selection = null };
        p.Choose("fill", "fill.set"); later(); p.Tick();
        Assert.Empty(session.Sent);
        Assert.Contains("Mark an area", p.EnterLine().Reason);
        session.Selection = new(2, new(KilnShaper.Selections.SelectionShape.Cuboid, new(0, 0, 0, 3, 3, 3), 1, []), new(0, 0, 0), new(2, 2, 2), 27);
        session.Changed(); p.Tick(); later(); p.Tick();
        Assert.Equal("set", Assert.Single(session.Sent).Op);

        p.Choose("fill", "fill.replace"); later(); p.Tick();
        Assert.Single(session.Sent);                            // Replace needs the "Change" slot first
        Assert.Contains("change", p.EnterLine().Reason, StringComparison.OrdinalIgnoreCase);
        p.SetFromMaterial(3); later(); p.Tick();
        Assert.Equal("replace", session.Sent[^1].Op); Assert.Equal("3", session.Sent[^1].Args.Get("from"));
    }

    [Fact] public void Manual_previews_carry_no_auto_key()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        Assert.True(p.Stage(new("undo")));
        Assert.False(session.Sent[0].Args.Has("preview.auto"));
    }

    [Fact] public void Ctrl_wheel_cycles_the_variant_with_the_panel_closed()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        Assert.False(p.Wheel(1, KeyMods.Ctrl));                  // nothing chosen yet
        p.Choose("fill", "fill.set"); p.Close();
        Assert.True(p.Wheel(1, KeyMods.Ctrl)); Assert.Equal("replace", p.CurrentVariant?.Op);
        Assert.True(p.Wheel(-2, KeyMods.Ctrl)); Assert.Equal("tapestry", p.CurrentVariant?.Op);
        Assert.False(p.Wheel(1, KeyMods.None));
    }

    [Fact] public void Esc_inside_the_panel_peels_palette_then_preview_then_closes()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        p.Choose("fill", "fill.set"); p.Stage(new("set"));
        p.TabDown(); p.TabUp();
        p.Back(); Assert.Equal(PaletteMode.Closed, p.Palette.Mode); Assert.True(p.HasPreview);
        p.Back(); Assert.False(p.HasPreview); Assert.True(p.IsOpen);
        p.Back(); Assert.False(p.IsOpen);
    }

    // ---- brushes: every path arms the direct dab tool (s2-picks' BrushDabTool) through one factory ----

    private sealed class FakeDab(PanelDraft draft, string? name) : IShaperTool
    {
        public PanelDraft Draft { get; } = draft;
        public string Name => name ?? "dab";
        public string ClickHint => "";
        public double RepeatPerSecond => 60;
        public void Primary(ShaperToolClick click) { }
        public bool Secondary(ShaperToolClick click) => true;
        public bool TryWheel(int steps, KeyMods mods, bool vertical) => false;
    }

    private static IDisposable FakeFactory(List<FakeDab> made) => PanelBrushTools.Override((_, d, n) => { var t = new FakeDab(d, n); made.Add(t); return t; });

    [Fact] public void Typed_brush_command_arms_the_direct_dab_tool()
    {
        var made = new List<FakeDab>(); using var lease = FakeFactory(made);
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        var type = Assert.Single(typeof(OperationRegistry).Assembly.GetTypes(), t => typeof(IShaperClientFeature).IsAssignableFrom(t) && t.Name == "BrushClientRuntime");
        using var feature = (IShaperClientFeature)Activator.CreateInstance(type, null, session, (Func<bool>)(() => true))!;
        Assert.True(feature.TryCommand("brush", new ShaperArgs().Set("kind", "dig").Set("radius", 2)));
        var dab = Assert.Single(made); Assert.Same(dab, p.ArmedTool);
        Assert.Equal("dig", dab.Draft.Parameters!["kind"]);
    }

    [Fact] public void Ring_pick_of_a_ground_brush_arms_the_dab_tool_and_closes_the_panel()
    {
        var made = new List<FakeDab>(); using var lease = FakeFactory(made);
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        p.TabDown(); p.PalettePointer(180, 0); p.TabUp();
        var dab = Assert.Single(made); Assert.Same(dab, p.ArmedTool); Assert.False(p.IsOpen);
        Assert.Equal("add", dab.Draft.Parameters!["kind"]);
        Assert.Empty(session.Sent);
    }

    [Fact] public void Wand_clicks_reach_the_armed_dab_tool_through_the_click_router()
    {
        var made = new List<FakeDab>(); using var lease = FakeFactory(made);
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        Assert.True(ShaperPanelStaging.TryArmTool(new("brush", Parameters: new Dictionary<string, string> { ["kind"] = "smooth" }), "Brush: Smooth"));
        Assert.Same(made.Single(), ShaperClickRouter.Armed(p, [], null));
    }

    [Fact] public void Brush_drafts_arm_the_dab_tool_by_default_and_other_ops_stay_preview_first()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        Assert.True(p.ArmTool(new("brush", Parameters: new Dictionary<string, string> { ["kind"] = "add" }), "Brush: Add"));
        var dab = Assert.IsType<KilnShaper.Ops.BrushDabTool>(p.ArmedTool);
        dab.Primary(new(new(1, 2, 3), false, KeyMods.None, false));
        Assert.False(Assert.Single(session.Sent).Flags.HasFlag(RequestFlags.Preview));
        Assert.True(p.ArmTool(new("set"), "Fill"));
        Assert.Equal("Fill", p.ArmedTool!.Name);
        p.ArmedTool.Primary(new(new(1, 2, 3), false, KeyMods.None, false));
        Assert.True(session.Sent[^1].Flags.HasFlag(RequestFlags.Preview));
    }
}

[CollectionDefinition("PanelBrushFactory", DisableParallelization = true)]
public sealed class PanelBrushFactoryCollection;
