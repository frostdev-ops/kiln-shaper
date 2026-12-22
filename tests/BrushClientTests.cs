using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

public sealed class BrushClientTests
{
    private static IShaperClientFeature Feature(IShaperSession session)
    {
        var type = Assert.Single(typeof(OperationRegistry).Assembly.GetTypes(), t =>
            typeof(IShaperClientFeature).IsAssignableFrom(t) && t.Name == "BrushClientRuntime");
        return Assert.IsAssignableFrom<IShaperClientFeature>(Activator.CreateInstance(type, null, session, (Func<bool>)(() => true)));
    }

    private static ShaperArgs Settings() => new ShaperArgs().Set("kind", "add").Set("radius", 2).Set("strength", .5)
        .Set("pattern", "9").Set("falloff", "linear");

    [Fact]
    public void Forwarded_brush_arms_the_dab_tool_and_each_held_repeat_is_its_own_change()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        using var feature = Feature(session);
        Assert.True(feature.TryCommand("brush", Settings()));
        var tool = Assert.IsAssignableFrom<IShaperTool>(panel.ArmedTool);
        Assert.Equal(10, tool.RepeatPerSecond);                  // the grant's strokes per second
        Assert.Empty(session.Sent);
        var click = new ShaperToolClick(new(30, 20, 10), false, KeyMods.None, false);
        tool.Primary(click);
        var first = Assert.Single(session.Sent);
        Assert.Equal("30,20,10", first.Args.Get("at"));
        Assert.Equal("linear", first.Args.Get("falloff"));
        Assert.False(first.Flags.HasFlag(RequestFlags.Preview)); // shapes at once: no preview, no Enter
        tool.Primary(click with { Repeat = true });
        Assert.Single(session.Sent);                             // one dab on its way at a time
        session.Answer(first.Id); panel.Tick();
        tool.Primary(click with { Repeat = true });
        Assert.Equal(2, session.Sent.Count);
        var second = session.Sent[1];
        Assert.False(second.Flags.HasFlag(RequestFlags.Preview));
        Assert.NotEqual(first.Seed, second.Seed);                // every dab has a fresh seed
        Assert.Equal(first.Args.Items, second.Args.Items);       // and the same settings
        session.Answer(second.Id); panel.Tick();
        // Moving the aim dabs at the new spot straight away.
        tool.Primary(click with { Cell = new(31, 20, 10), Repeat = true });
        Assert.Equal(3, session.Sent.Count);
        Assert.False(session.Sent[2].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("31,20,10", session.Sent[2].Args.Get("center"));
    }

    [Fact]
    public void Brush_strength_and_size_wheels_change_the_next_dab()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        Assert.True(panel.ArmTool(new("brush", Parameters: Settings().Items.ToDictionary()), "Brush: Add", 10));
        var tool = panel.ArmedTool!;
        Assert.True(tool.TryWheel(1, KeyMods.Alt, false));
        Assert.True(tool.TryWheel(1, KeyMods.Shift, false));
        tool.Primary(new(new(0, 0, 0), false, KeyMods.None, false)); // on the ground: a brush never dabs in the air
        Assert.Equal("0.55", session.Sent[0].Args.Get("strength"));
        Assert.Equal(3, session.Sent[0].Args.GetInt("radius"));
        Assert.False(session.Sent[0].Flags.HasFlag(RequestFlags.Preview));
    }

    [Fact]
    public void Fractional_typed_sizes_reach_the_same_cells_and_keep_their_wheel_steps()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        var parameters = Settings().Set("radius", 6.5).Set("size", 6.5).Items.ToDictionary();
        Assert.True(panel.ArmTool(new("brush", Parameters: parameters), "Brush: Add", 10));
        var tool = panel.ArmedTool!;
        tool.Primary(new(new(0, 0, 0), false, KeyMods.None, false)); // on the ground: a brush never dabs in the air
        // The server reaches ceil(6.5) = 7 cells from the aim point: the dab keeps the typed size, with no box of its own.
        Assert.Equal("6.5", session.Sent[0].Args.Get("radius"));
        Assert.Null(session.Sent[0].Selection);
        Assert.True(tool.TryWheel(1, KeyMods.Shift, false));
        session.Answer(session.Sent[0].Id); panel.Tick();
        tool.Primary(new(new(0, 0, 0), false, KeyMods.None, false)); // on the ground: a brush never dabs in the air
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal(8, session.Sent[^1].Args.GetInt("radius"));
    }

    [Fact]
    public void No_panel_or_permission_does_not_claim_to_arm_a_tool()
    {
        var session = new PanelSessionTests.Session();
        using var feature = Feature(session);
        // s3-brush: with no panel, the Shaper Brush in hand still takes the settings (it needs no mode).
        Assert.True(feature.TryCommand("brush", Settings()));
        Assert.Single(session.Brushes);
        using var panel = new ShaperPanel(session);
        session.Grant = ShaperGrant.None;
        Assert.False(feature.TryCommand("brush", Settings()));
        Assert.Null(panel.ArmedTool);
        Assert.False(feature.TryCommand("other", Settings()));
        Assert.Empty(session.Sent);
        Assert.Single(session.Brushes);
    }

    [Theory]
    [InlineData(100, 0, 59)]
    [InlineData(20, 5, 5)]
    [InlineData(3, 10, 3)]
    public void Held_repeats_obey_the_tool_grant_and_sixty_per_second_caps(double repeats, int grant, int maximum)
    {
        var tool = new CountingTool(repeats);
        var router = new ShaperClickRouter(() => tool, _ => Assert.Fail("Unexpected corner"), _ => Assert.Fail("Unexpected message"));
        var click = new ShaperToolClick(default, true, KeyMods.None, false);
        router.Press(ShaperInput.Left, click, 0, grant);
        for (int time = 1; time < 1000; time++) router.Tick(time, true, () => click);
        Assert.InRange(tool.Count, maximum, maximum + 1);
        router.Release(ShaperInput.Left);
        int stopped = tool.Count;
        router.Tick(2000, true, () => click);
        Assert.Equal(stopped, tool.Count);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("linear")]
    [InlineData("smooth")]
    public void Panel_brush_drafts_freeze_the_selected_edge(string edge)
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        var field = typeof(ShaperPanel).GetField("brushFalloff", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(panel, edge);
        var draft = (PanelDraft)typeof(ShaperPanel).GetMethod("BuildDraft", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(panel, ["brush"])!;
        Assert.Equal(edge, draft.Parameters!["falloff"]);
    }

    private sealed class CountingTool(double rate) : IShaperTool
    {
        public string Name => "Brush";
        public string ClickHint => "Preview";
        public double RepeatPerSecond => rate;
        public int Count { get; private set; }
        public void Primary(ShaperToolClick click) => Count++;
    }

    [Fact]
    public void A_forwarded_brush_goes_to_the_brush_in_hand_and_the_panel_s_own_doesn_t_arm_twice()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        using var feature = Feature(session);
        Assert.True(feature.TryCommand("brush", Settings()));
        var preset = Assert.Single(session.Brushes);
        Assert.Equal(new Ops.BrushPreset("add", 2, 0.5, "linear", Pattern: "9"), preset);
        Assert.NotNull(panel.ArmedTool);
        panel.Disarm();
        Assert.True(feature.TryCommand("brush", Settings().Set(Ops.BrushPreset.SetKey, "1")));
        Assert.Equal(2, session.Brushes.Count);
        Assert.Null(panel.ArmedTool); // Start shaping armed the panel's own
    }

    [Fact]
    public void A_brush_on_the_card_hands_out_a_shaper_brush_only_when_asked_and_says_the_answer()
    {
        var session = new PanelSessionTests.Session();
        var (said, refused) = (new List<string>(), new List<string>());
        using var panel = new ShaperPanel(session) { EscapeToast = said.Add, Say = refused.Add };
        Assert.True(panel.Choose("ground", "ground.smooth"));
        panel.SideNumber("size", 13);
        panel.SideNumber("strength", 50);
        panel.Confirm();                 // "Back to the world" with the brush in hand
        panel.Tick();
        Assert.NotNull(panel.ArmedTool); // Shaper mode's brush, as before
        Assert.DoesNotContain(session.Sent, s => s.Op == "brush"); // and no Shaper Brush in the bag for it
        panel.GiveBrushItem();
        panel.Tick();
        var setUp = Assert.Single(session.Sent);
        Assert.Equal("brush", setUp.Op);
        Assert.Equal("1", setUp.Args.Get(Ops.BrushPreset.SetKey));
        Assert.Equal("smooth", setUp.Args.Get("kind"));
        Assert.Equal("6", setUp.Args.Get("radius"));
        Assert.Equal("none", setUp.Args.Get("pattern")); // material 0: the ground's own
        Assert.Equal("none", setUp.Args.Get("mask"));
        Assert.False(setUp.Args.Has("height"));
        session.Answer(setUp.Id);
        panel.Tick();
        Assert.Equal(["Done"], said);
        panel.GiveBrushItem();
        panel.Tick();
        session.Refuse(session.Sent[^1].Id);
        panel.Tick();
        Assert.Equal(["You cannot build here."], refused); // only a no is said as one
        Assert.Single(said);
    }

    [Theory]
    [InlineData(ServerCan.All, 0, "new", "Get it as a Shaper Brush")]
    [InlineData(ServerCan.All, 2, "2", "Set up Shaper Brush 2 like this")]
    [InlineData(ServerCan.All, 1, "1", "Set up Shaper Brush like this")]
    [InlineData(ServerCan.None, 2, null, "Get it as a Shaper Brush")]
    public void The_card_s_button_says_and_asks_for_the_brush_in_the_hand(ServerCan can, int inHand, string? number, string label)
    {
        var session = new PanelSessionTests.Session { ServerCan = can, BrushInHand = inHand };
        using var panel = new ShaperPanel(session);
        Assert.True(panel.Choose("ground", "ground.smooth"));
        int shown = can == ServerCan.None ? 0 : inHand;
        Assert.Equal(label, panel.BrushItemButton(shown).Label);
        var brief = panel.BrushItemButton(shown, brief: true);
        Assert.Equal(shown == 0 ? "Get this brush" : "Set up this brush", brief.Label);
        if (shown == 2) Assert.StartsWith("This is Shaper Brush 2.", brief.Hint);
        panel.GiveBrushItem();
        panel.Tick();
        var setUp = Assert.Single(session.Sent, s => s.Op == "brush");
        Assert.Equal(number, setUp.Args.Get(Ops.BrushPreset.NumberKey));
    }

    [Fact]
    public void A_forwarded_brush_goes_to_the_number_it_names_and_shaper_mode_is_armed_without_it()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        var runtime = new Ops.BrushClientRuntime(null!, session, () => false);
        var args = new Ops.BrushPreset("dig", 2, 1, "none").Write(new ShaperArgs());
        runtime.TryCommand("brush", args.Set(Ops.BrushPreset.NumberKey, 3));
        Assert.Equal([3], session.BrushNumbers);
        var armed = Assert.IsType<Ops.BrushDabTool>(panel.ArmedTool); // as after any typed //brush
        Assert.Equal("dig", armed.Settings["kind"]);
        Assert.False(armed.Settings.ContainsKey(Ops.BrushPreset.NumberKey));
        runtime.TryCommand("brush", args.Set(Ops.BrushPreset.NumberKey, 9)); // one this version doesn't have: no brush changes
        Assert.Equal([3], session.BrushNumbers);
    }

    [Fact]
    public void The_panel_s_material_or_mix_and_mask_become_the_brush_s()
    {
        var a = Ops.BrushPreset.PanelSetUp(new Dictionary<string, string> { ["kind"] = "add", ["material"] = "9", ["mask"] = "surface" });
        Assert.Equal("9", a.Get("pattern"));
        Assert.Equal("surface", a.Get("mask"));
        var b = Ops.BrushPreset.PanelSetUp(new Dictionary<string, string> { ["kind"] = "paint", ["material"] = "9", ["pattern"] = "9:2,12:1" });
        Assert.Equal("9:2,12:1", b.Get("pattern"));
    }
}
