using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>side-panel (Echo D. Void's idea): the panel docked to the screen's edge in Shaper mode. Its rules (when it shows,
/// when it takes the pointer), its picks (the ring's own path), its layout at the four screen and Text size combinations in
/// English and Korean, its steady frames, its settings and its words.</summary>
public sealed class SidePanelTests : IDisposable
{
    private static (float, float) M(string text, float size) => RingTextFont.Measure(text, size);

    public SidePanelTests() => ShaperTextScale.Use(null);
    public void Dispose() => ShaperTextScale.Use(null);

    // ---------------------------------------------------------------- show and pointer rules

    private static SidePanelInputs On(bool folded = false, bool card = false, bool ring = false, bool focus = false) =>
        new(ModeOn: true, SettingOn: true, CanUse: true, MenuOpen: false, Folded: folded, CardOpen: card, RingOpen: ring, Focus: focus);

    [Fact]
    public void It_shows_only_in_Shaper_mode_with_the_setting_on_and_the_player_allowed_and_no_menu_over_it()
    {
        Assert.Equal(new SidePanelState(SideShow.Panel, false), SidePanelRules.Decide(On()));
        Assert.Equal(new SidePanelState(SideShow.Tab, false), SidePanelRules.Decide(On(folded: true)));
        Assert.Equal(SideShow.Hidden, SidePanelRules.Decide(On() with { ModeOn = false }).Show);
        Assert.Equal(SideShow.Hidden, SidePanelRules.Decide(On() with { SettingOn = false }).Show);
        Assert.Equal(SideShow.Hidden, SidePanelRules.Decide(On() with { CanUse = false }).Show);
        Assert.Equal(SideShow.Hidden, SidePanelRules.Decide(On() with { MenuOpen = true }).Show);
        // hidden is never clickable
        Assert.False(SidePanelRules.Decide(On(focus: true, card: true) with { ModeOn = false }).Clickable);
    }

    [Fact]
    public void It_is_only_a_picture_while_playing_and_takes_clicks_only_with_a_card_open_or_after_its_key()
    {
        Assert.False(SidePanelRules.Decide(On()).Clickable);                       // playing, brushing: never the pointer
        Assert.True(SidePanelRules.Decide(On(card: true)).Clickable);              // a card already frees the pointer
        Assert.True(SidePanelRules.Decide(On(focus: true)).Clickable);             // F2 pressed
        Assert.True(SidePanelRules.Decide(On(folded: true, focus: true)).Clickable);
        Assert.False(SidePanelRules.Decide(On(ring: true)).Clickable);             // the ring keeps its own input surface
        Assert.False(SidePanelRules.Decide(On(ring: true, focus: true)).Clickable);
        Assert.Equal(SideShow.Panel, SidePanelRules.Decide(On(ring: true)).Show);   // but still shows (picks update it)
    }

    [Fact]
    public void Its_key_never_takes_the_pointer_during_a_stroke_or_with_the_ring_open()
    {
        Assert.True(SidePanelRules.MayFocus(true, true, true, ringOpen: false, stroking: false));
        Assert.False(SidePanelRules.MayFocus(true, true, true, ringOpen: false, stroking: true));
        Assert.False(SidePanelRules.MayFocus(true, true, true, ringOpen: true, stroking: false));
        Assert.False(SidePanelRules.MayFocus(false, true, true, false, false));
        Assert.False(SidePanelRules.MayFocus(true, false, true, false, false));
        Assert.False(SidePanelRules.MayFocus(true, true, false, false, false));
        Assert.Equal("F2", SidePanelRules.DefaultKey);
    }

    private static ShaperPanel Panel(PanelSessionTests.Session session, long now = 1) =>
        new(session) { Clock = () => now, SideMenuOpen = () => false, MenuOpen = () => false };

    [Fact]
    public void The_real_panel_follows_the_rules_and_its_key_is_ignored_while_brushing()
    {
        var session = new PanelSessionTests.Session();
        bool stroking = false;
        using var panel = Panel(session);
        panel.SideHooks = new(() => { }, () => { }, () => { }, () => stroking);
        panel.TickSidePanel();
        Assert.Equal(SideShow.Hidden, panel.SideState.Show); // mode off
        panel.ModeChanged(true);
        panel.TickSidePanel();
        Assert.Equal(new SidePanelState(SideShow.Panel, false), panel.SideState);

        stroking = true;
        panel.ToggleSideFocus();
        panel.TickSidePanel();
        Assert.False(panel.SideFocus);
        Assert.False(panel.SideState.Clickable);

        stroking = false;
        panel.ToggleSideFocus();
        panel.TickSidePanel();
        Assert.True(panel.SideFocus);
        Assert.True(panel.SideState.Clickable);
        panel.ToggleSideFocus(); // F2 again: back to the world
        panel.TickSidePanel();
        Assert.False(panel.SideState.Clickable);

        // With the ring held, the key does nothing and the panel is a picture under it.
        panel.TabDown();
        panel.ToggleSideFocus();
        panel.TickSidePanel();
        Assert.False(panel.SideFocus);
        Assert.False(panel.SideState.Clickable);
        panel.TabLost();

        // A Shaper card open: clickable without the key, and leaving the mode hides it and drops the key's hold.
        Assert.True(panel.OpenJob("ground"));
        panel.TickSidePanel();
        Assert.True(panel.SideState.Clickable);
        panel.ModeChanged(false);
        panel.TickSidePanel();
        Assert.Equal(SideShow.Hidden, panel.SideState.Show);
        Assert.False(panel.SideFocus);
    }

    [Fact]
    public void Leaving_Shaper_mode_gives_the_pointer_back_at_once_not_a_tick_later()
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session);
        panel.SideHooks = new(() => { }, () => { }, () => { }, () => false);
        panel.ModeChanged(true);
        panel.TickSidePanel();
        panel.ToggleSideFocus();
        panel.TickSidePanel();
        Assert.True(panel.SideState.Clickable);
        panel.ModeChanged(false); // death, a game menu, T: no tick in between
        Assert.False(panel.SideFocus);
        Assert.False(panel.SideState.Clickable);
    }

    // ---------------------------------------------------------------- side-panel-fit: the show or hide key

    private static void Register(ShaperPanel panel) => // what the first tick with Kiln's UI up does (none in host tests)
        typeof(ShaperPanel).GetMethod("EnsureSideKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(panel, null);

    [Fact]
    public void The_show_or_hide_key_is_Shift_F2_and_clashes_with_nothing_of_Shaper_s()
    {
        Assert.Equal("Shift+F2", SidePanelRules.ShowDefaultKey);
        var chord = KeyChord.Parse(SidePanelRules.ShowDefaultKey);
        var taken = ShaperShortcuts.Definitions.Select(d => d.Original)
            .Concat(PlanView.PlanViewBindings.Definitions.Select(d => d.Original))
            .Append(KeyChord.Parse("T")).Append(KeyChord.Parse(SidePanelRules.DefaultKey));
        Assert.DoesNotContain(chord, taken); // F2 alone is another chord: Kiln matches the modifiers exactly
    }

    [Fact]
    public void The_show_or_hide_key_flips_the_saved_Side_panel_setting_with_a_toast_and_only_in_Shaper_mode()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper"); // kiln-shaper-client.json
            Assert.Same(config, Config.Find("kiln-shaper-client")); // the one the panel saves in
            var said = new List<string>();
            using var panel = new ShaperPanel(new PanelSessionTests.Session())
                { Clock = () => 5_000, SideMenuOpen = () => false, MenuOpen = () => false, EscapeToast = said.Add, Say = _ => Assert.Fail("not a refusal") };
            Register(panel);
            var key = Assert.IsType<KeyBinding>(KeyBindings.Find(SidePanelRules.ShowKeyId));
            var use = Assert.IsType<KeyBinding>(KeyBindings.Find(SidePanelRules.KeyId));
            Assert.Equal(KeyChord.Parse("Shift+F2"), key.Key);
            Assert.Equal("Shaper: show or hide the side panel", key.Description);
            // the press reaches the panel on its own tick, as F2's does
            void Press() { key.OnPress!(); panel.Tick(); panel.TickSidePanel(); }

            // outside Shaper mode the key is the game's: off, and a press that still arrives does nothing
            panel.TickSidePanel();
            Assert.False(key.Enabled);
            Press();
            Assert.True(panel.SideChoices.On);
            Assert.Empty(said);

            panel.ModeChanged(true);
            panel.ToggleSideFocus(); // in use (F2), so the hide has a pointer to give back
            panel.TickSidePanel();
            Assert.True(key.Enabled);
            Press();
            Assert.False(panel.SideChoices.On); // Settings → Display → Side panel: Off
            Assert.False(SidePanelSettings.Read(config.Value).On); // and saved
            Assert.Equal(SideShow.Hidden, panel.SideState.Show);
            Assert.False(panel.SideFocus);
            Assert.Equal("Side panel hidden · Shift+F2 shows it", said[^1]);
            Assert.True(key.Enabled); // it still answers, to bring the panel back
            Assert.False(use.Enabled);

            Press();
            Assert.True(panel.SideChoices.On);
            Assert.True(SidePanelSettings.Read(config.Value).On);
            Assert.Equal(SideShow.Panel, panel.SideState.Show);
            Assert.Equal("Side panel shown", said[^1]);
            Assert.True(use.Enabled);
            Assert.Equal(2, said.Count);

            // the toast names the key the player has now, in the game's language
            Assert.True(KeyBindings.Rebind(key.Id, "F4"));
            using (ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), "ko-kr")))
            {
                Press();
                Assert.Equal("사이드 패널 숨김 · F4 키로 다시 표시", said[^1]);
                Press();
                Assert.Equal("사이드 패널 표시됨", said[^1]);
            }

            // a tick with the key registered allocates nothing once warm
            for (int i = 0; i < 500; i++) panel.TickSidePanel();
            long[] windows = new long[3];
            for (int w = 0; w < windows.Length; w++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 500; i++) panel.TickSidePanel();
                windows[w] = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Assert.True(windows.Min() == 0, $"a steady tick allocates: {string.Join(", ", windows)} bytes per 500 ticks");

            panel.ModeChanged(false);
            panel.TickSidePanel();
            Assert.False(key.Enabled);
        });
    }

    // ---------------------------------------------------------------- picks: the ring's path, both ways

    [Fact]
    public void The_panel_names_the_ground_tools_and_their_groups_as_the_ring_does()
    {
        // panel-review: the switch said "Brush" and the area tiles "Smooth area" while the ring's groups say Brushes and Area
        // with "Smooth" inside.
        var words = SideWords.Read("F2");
        var ground = ShaperJobs.ById("ground")!;
        var groups = ground.RingGroups;
        Assert.Equal(groups.Single(g => g.Id == "brushes").Name, words.Brush);
        Assert.Equal(groups.Single(g => g.Id == "area").Name, words.Area);
        string[] Shown(string id) => groups.Single(g => g.Id == id).Tools.Select(t => ground.Variants.Single(v => v.Id == t))
            .Select(v => groups.Single(g => g.Id == id).NamesKind ? v.InGroupLabel : v.Label).ToArray();
        Assert.Equal(Shown("brushes"), words.BrushNames);
        Assert.Equal(Shown("area"), words.AreaNames);
        Assert.Equal(["Raise", "Dig", "Smooth", "Level", "Paint", "Swap material"], words.BrushNames);
        Assert.Equal(["Smooth", "Level", "Raise", "Lower"], words.AreaNames);
    }

    private static (string? Variant, string? Tool, bool Open, string[] Sent, string? Message) Snapshot(ShaperPanel p, PanelSessionTests.Session s) =>
        (p.CurrentVariant?.Id, p.ToolName, p.State.Open, s.Sent.Select(x => x.Op).ToArray(), p.Message);

    [Fact]
    public void A_panel_pick_is_exactly_a_ring_pick_for_every_ground_brush_and_area_tool()
    {
        var ground = ShaperJobs.ById("ground")!;
        foreach (bool area in new[] { false, true })
        {
            var list = ground.Group(area ? "area" : "");
            Assert.Equal(area ? 4 : 6, list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var ringSession = new PanelSessionTests.Session();
                var sideSession = new PanelSessionTests.Session();
                using var ring = Panel(ringSession);
                using var side = Panel(sideSession);
                ring.ModeChanged(true); side.ModeChanged(true);
                Assert.True(ring.Choose("ground", list[i].Id));
                Assert.True(side.SidePick(area, i));
                Assert.Equal(Snapshot(ring, ringSession), Snapshot(side, sideSession));
                Assert.Equal(ring.ArmedTool?.GetType(), side.ArmedTool?.GetType());
                Assert.False(side.SideFocus); // the world gets the pointer back, as after a ring pick
            }
        }
    }

    [Fact]
    public void A_refused_panel_pick_says_why_like_the_ring_and_changes_nothing()
    {
        var session = new PanelSessionTests.Session { Grant = new PanelSessionTests.Session().Grant with { Tabs = ShaperTabs.None } };
        using var panel = Panel(session);
        panel.ModeChanged(true);
        Assert.False(panel.SidePick(false, 0));
        Assert.Null(panel.CurrentVariant);
        Assert.Equal(ShaperJobs.Why(ShaperJobs.ById("ground")!, session.Grant), panel.Message);
        Assert.False(panel.SidePick(false, 99));
    }

    [Fact]
    public void A_group_with_only_half_of_Ground_is_told_which_half_it_can_t_use()
    {
        var all = new PanelSessionTests.Session().Grant;
        foreach (bool area in new[] { false, true })
        {
            var said = new List<string>();
            var session = new PanelSessionTests.Session { Grant = all with { Tabs = area ? ShaperTabs.Brush : ShaperTabs.Shape } };
            using var panel = new ShaperPanel(session) { Clock = () => 1, SideMenuOpen = () => false, MenuOpen = () => false, Say = said.Add };
            panel.ModeChanged(true);
            string why = ShaperLocale.Get(area ? "side_panel.no_area_tools" : "side_panel.no_brushes");
            Assert.False(panel.SidePick(area, 0));
            Assert.Equal([why], said);
            Assert.Equal(why, panel.Message);
            Assert.False(panel.SideSwitch(area));
            Assert.Equal([why, why], said);
            Assert.True(panel.SidePick(!area, 0)); // the other half works
        }
    }

    [Fact]
    public void A_brush_picked_while_Water_is_chosen_comes_to_hand_with_the_last_material()
    {
        var said = new List<string>();
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1, SideMenuOpen = () => false, MenuOpen = () => false, Say = said.Add };
        panel.ModeChanged(true);
        panel.TickSidePanel();
        panel.PickWater();
        panel.ToggleSideFocus();
        Assert.True(panel.SideFocus);
        Assert.True(panel.SidePick(false, 4)); // Paint
        Assert.NotNull(panel.ArmedTool);
        Assert.False(panel.WaterChosen);
        Assert.Empty(said);
        Assert.False(panel.SideFocus);
    }

    [Fact]
    public void The_panel_names_a_mix_and_a_material_tile_takes_its_place()
    {
        using var panel = Panel(new PanelSessionTests.Session());
        panel.SetMaterials([new(9, "Limestone", "Ground", default, default), new(15, "Clay", "Ground", default, default)]);
        panel.ModeChanged(true);
        Assert.True(panel.SidePick(false, 4)); // Paint
        panel.SetMaterial(9);
        var pick = typeof(ShaperPanel).GetMethod("PickMaterial", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        SideWords Words() => (SideWords)typeof(ShaperPanel).GetField("sideWords", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(panel)!;
        string? Pattern() => ((KilnShaper.Ops.BrushDabTool)panel.ArmedTool!).Settings.GetValueOrDefault(ShaperToolIds.Pattern);
        panel.TickSidePanel();
        Assert.Null(Words().Mix);

        pick.Invoke(panel, [(byte)15, true]); // Shift + click in the picker
        panel.TickSidePanel();
        Assert.Equal("Mix: Limestone ×1 · Clay ×1", Words().Mix);
        Assert.Equal("9:1,15:1", Pattern());
        // the heading says it on the panel, whole
        var layout = SidePanelLayout.Build(new(1920, 1080, 1, 1, SideDock.Right, false, SideTab.Terrain, new(false, 4, false), false, 8, 0, 1), Words(), [], null, M);
        Assert.Equal(Words().Mix, string.Join(" ", layout.MaterialHeading.Select(l => l.Text)));

        panel.SidePickMaterial(15); // a tile: that material, not the mix
        panel.TickSidePanel();
        Assert.Null(Words().Mix);
        Assert.Null(Pattern());
    }

    /// <summary>ux-library: the panel said 4 where the card says 9.</summary>
    [Fact]
    public void Size_is_in_cells_across_as_on_the_card()
    {
        using var panel = Panel(new PanelSessionTests.Session());
        panel.ModeChanged(true);
        Assert.True(panel.SidePick(false, 2)); // Smooth
        string Radius() => ((KilnShaper.Ops.BrushDabTool)panel.ArmedTool!).Settings[ShaperToolIds.Radius];
        Assert.Equal((9, 1, 129), panel.SideNumberRange("size"));
        Assert.Equal("4", Radius());
        panel.SideNumber("size", 11); // one step up
        Assert.Equal((11, "5"), (panel.SideNumberRange("size").Value, Radius()));
        panel.SideNumber("size", 1);
        Assert.Equal((1, "0"), (panel.SideNumberRange("size").Value, Radius()));
        panel.SideNumber("size", 500);
        Assert.Equal((129, "64"), (panel.SideNumberRange("size").Value, Radius()));
    }

    /// <summary>ux-library: the panel lit a material while Raise used the ground's own.</summary>
    [Fact]
    public void Raise_shows_the_grounds_own_material_until_a_material_is_picked()
    {
        using var panel = Panel(new PanelSessionTests.Session());
        panel.SetMaterials([new(9, "Limestone", "Ground", default, default), new(15, "Clay", "Ground", default, default)]);
        panel.ModeChanged(true);
        Assert.True(panel.SidePick(false, 4)); // Paint, with a mix
        panel.SetMaterial(9);
        panel.PickMaterial(15, true);
        panel.TickSidePanel();
        Assert.False(panel.SideGroundsOwn);
        Assert.Equal(2, panel.SideMaterialState.Mix.Length);

        Assert.True(panel.SidePick(false, 0)); // Raise: the ground's own, so neither the material nor the mix shows
        panel.TickSidePanel();
        Assert.True(panel.SideGroundsOwn);
        Assert.Empty(panel.SideMaterialState.Mix);
        panel.GroundsOwn = false; // the button: the mix is what Raise uses
        panel.TickSidePanel();
        Assert.False(panel.SideGroundsOwn);
        Assert.Equal(2, panel.SideMaterialState.Mix.Length);
        panel.GroundsOwn = true;
        panel.TickSidePanel();
        Assert.Empty(panel.SideMaterialState.Mix);
        panel.SidePickMaterial(9); // a tile: that material, as on the card
        panel.TickSidePanel();
        Assert.False(panel.SideGroundsOwn);
        Assert.False(panel.GroundsOwn);
    }

    /// <summary>ux-library: Level's number did nothing; the area's first corner sets the height. Only Raise has the button for the
    /// ground's own material.</summary>
    [Fact]
    public void A_ground_page_has_only_the_settings_its_tool_uses()
    {
        var words = SideWords.Read("F2");
        SidePanelLayout At(bool area, int index) => SidePanelLayout.Build(new(1920, 1080, 1, 1, SideDock.Right, false, SideTab.Terrain,
            new(area, index, false), false, 8, 0, 1), words, [], null, M);
        string Said(IReadOnlyList<SideLine> lines) => string.Join(" ", lines.Select(l => l.Text));
        Assert.Equal(["strength"], At(true, 1).Numbers.Select(n => n.Key));
        Assert.Equal(words.LevelNote, Said(At(true, 1).AreaNote));
        Assert.Equal(words.AreaNote, Said(At(true, 0).AreaNote));
        Assert.Equal((words.Height, words.Depth), (Said(At(true, 2).Numbers[0].Label), Said(At(true, 3).Numbers[0].Label)));
        for (int i = 0; i < 6; i++) Assert.Equal(i == 0, At(false, i).GroundsOwn is not null);
        Assert.Empty(At(false, 0).MaterialHeading); // the button says it
        Assert.Equal(words.Material, Said(At(false, 4).MaterialHeading));
    }

    /// <summary>ux-library: Swap material had no way on the panel to say what changes: the tiles filled "Into" only, and the
    /// brush did nothing until the card gave it a "Change" material.</summary>
    [Fact]
    public void Swap_material_fills_Change_first_then_Into_and_a_lit_slot_takes_the_next_tile()
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session);
        panel.SetMaterials([new(9, "Limestone", "Ground", default, default), new(15, "Clay", "Ground", default, default), new(20, "Sand", "Ground", default, default)]);
        panel.ModeChanged(true);
        panel.SetMaterial(20);
        Assert.True(panel.SidePick(false, 5));
        panel.TickSidePanel();
        string? From() => ((KilnShaper.Ops.BrushDabTool)panel.ArmedTool!).Settings.GetValueOrDefault(ShaperToolIds.From);
        string? Into() => ((KilnShaper.Ops.BrushDabTool)panel.ArmedTool!).Settings.GetValueOrDefault(ShaperToolIds.Material);
        Assert.Equal((true, "Pick one", "Sand"), Shown());

        panel.SidePickMaterial(9); panel.TickSidePanel();
        Assert.Equal((false, "Limestone", "Sand"), Shown());
        Assert.Equal(("9", "20"), (From(), Into()));
        panel.SidePickMaterial(15); panel.TickSidePanel(); // the next tile is "Into"
        Assert.Equal((true, "Limestone", "Clay"), Shown()); // and it begins with "Change" again, as the middle click does
        Assert.Equal(("9", "15"), (From(), Into()));

        panel.SideLightSlot(change: false);
        panel.SideNumber("size", 13); // another setting leaves the slot lit
        panel.TickSidePanel();
        Assert.False(Shown().FillsChange);
        panel.SidePickMaterial(20); panel.TickSidePanel();
        Assert.Equal((true, "Limestone", "Sand"), Shown());

        // the middle click fills the slot that is lit here, and lights the other one
        TerrainSampleMatch Sampled(byte id, string name) => new(id, name, "Ground", new(99), default);
        Assert.True(panel.ApplyTerrainSample(Sampled(15, "Clay")).Applied); panel.TickSidePanel();
        Assert.Equal((false, "Clay", "Sand"), Shown());
        panel.SidePickMaterial(9); panel.TickSidePanel();
        Assert.Equal((true, "Clay", "Limestone"), Shown());
        panel.SideLightSlot(change: false);
        Assert.True(panel.ApplyTerrainSample(Sampled(20, "Sand")).Applied); panel.TickSidePanel();
        Assert.Equal((true, "Clay", "Sand"), Shown());

        panel.SideLightSlot(change: true);
        panel.SideMoreMaterials(); // the full picker fills the same slot
        Assert.True(panel.PickerFillsChange);
        panel.PickMaterial(9, addToMix: false); panel.TickSidePanel(); // and lights the other one, as a tile does
        Assert.Equal((false, "Limestone", "Sand"), Shown());
        panel.SideMoreMaterials();
        Assert.False(panel.PickerFillsChange);
        panel.PickMaterial(15, addToMix: true); panel.TickSidePanel(); // a mix goes on in "Into"
        Assert.False(Shown().FillsChange);
        panel.PickMaterial(15, addToMix: false); panel.TickSidePanel();
        Assert.Equal((true, "Limestone", "Clay"), Shown());
        panel.Close();
        // Paint has no "Change": its tiles are its material
        Assert.True(panel.SidePick(false, 4));
        panel.SidePickMaterial(9);
        Assert.Equal("9", Into());
        panel.SideMoreMaterials();
        Assert.False(panel.PickerFillsChange);

        (bool FillsChange, string Change, string Into) Shown() { var s = panel.SideMaterialState; return (s.FillsChange, s.Change, s.Into); }
    }

    [Fact]
    public void A_mix_is_shown_by_its_own_materials_and_their_shares_and_a_steady_tick_with_one_allocates_nothing()
    {
        using var panel = Panel(new PanelSessionTests.Session(), now: 5_000);
        panel.SetMaterials([.. Enumerable.Range(1, 12).Select(i => new MaterialChoice((byte)i, "m" + i, "Ground", default, default)), new(200, "Oak", "Blocks", default, default)]);
        panel.ModeChanged(true);
        Assert.True(panel.SidePick(false, 5));
        panel.SetFromMaterial(3);
        panel.SetMaterial(11);
        panel.TickSidePanel();
        Assert.Empty(panel.SideMaterialState.Mix);
        panel.SideLightSlot(change: false);
        panel.PickMaterial(200, addToMix: true); panel.PickMaterial(200, addToMix: true);
        panel.TickSidePanel();
        Assert.Equal(["m11 ×1", "Oak ×2"], panel.SideMaterialState.Mix); // Oak was not among the panel's tiles

        for (int i = 0; i < 500; i++) panel.TickSidePanel();
        long[] windows = new long[3];
        for (int w = 0; w < windows.Length; w++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 500; i++) panel.TickSidePanel();
            windows[w] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.True(windows.Min() == 0, $"a steady tick allocates: {string.Join(", ", windows)} bytes per 500 ticks");

        panel.SidePickMaterial(5); panel.TickSidePanel(); // a plain pick ends it
        Assert.Empty(panel.SideMaterialState.Mix);
        Assert.Equal("m5", panel.SideMaterialState.Into);
    }

    [Fact]
    public void Swap_material_s_slots_stand_whole_and_need_no_scrolling_that_Paint_does_not()
    {
        foreach (string language in new[] { "en", "ko-kr" })
        {
            using var scope = ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), language));
            var words = SideWords.Read("F2");
            var worse = new List<string>();
            foreach (var (w, h) in Screens)
                foreach (float ts in TextSizes)
                {
                    SidePanelLayout Of(int tool) => SidePanelLayout.Build(new(w, h, Math.Min(w / 1920, h / 1080), ts, SideDock.Right, false, SideTab.Terrain, new(false, tool, false), true, 8, 0, 1), words, [], null, M);
                    SidePanelLayout paint = Of(4), swap = Of(5);
                    Assert.Empty(paint.Slots);
                    Assert.Equal(2, swap.Slots.Count);
                    Assert.True(swap.Slots[0].Box.Right < swap.Slots[1].Box.X && swap.Slots[1].Box.Right <= swap.Body.Width + .5f && swap.Slots[1].Box.Bottom < swap.MaterialTiles[0].Y);
                    Assert.Equal(paint.TextScale, swap.TextScale);
                    worse.Add($"{language} {w}x{h} {ts}: paint {paint.BodyHeight:0}/{paint.Body.Height:0} swap {swap.BodyHeight:0}/{swap.Body.Height:0}");
                    if (swap.Scrolls && !paint.Scrolls) worse[^1] += " SCROLLS";
                }
            Assert.True(worse.All(x => !x.EndsWith("SCROLLS")), string.Join("\n", worse));
        }
    }

    [Fact]
    public void A_ring_pick_shows_on_the_panel_and_another_tool_shows_the_using_line()
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session);
        panel.ModeChanged(true);
        Assert.Equal(SideTool.None, panel.SideTool);
        Assert.Null(panel.SideOtherLine);

        Assert.True(panel.Choose("ground", "ground.paint"));
        Assert.Equal(new SideTool(false, 4, false), panel.SideTool);
        Assert.True(panel.SideTool.Materials);
        Assert.True(panel.Choose("ground", "ground.replace"));
        Assert.True(panel.SideTool.Replace);
        Assert.True(panel.Choose("ground", "ground.area.lower"));
        Assert.Equal(new SideTool(true, 3, false), panel.SideTool);
        Assert.False(panel.SideTool.Materials);

        // Not a ground tool: the Terrain tab says what is in hand and offers the ground tools.
        var fill = ShaperJobs.ById("fill")!;
        Assert.True(panel.Choose("fill", fill.Variants[0].Id));
        Assert.True(panel.SideTool.Other);
        Assert.False(panel.SideTool.Picked);
        string line = panel.SideOtherLine!;
        Assert.Equal(ShaperLocale.Get("side_panel.other_tool", panel.ToolName ?? fill.Variants[0].Label ?? fill.Title), line);
        Assert.Contains("pick a ground tool here", line);
        // side-panel-fit: a card is not a tool in hand ("Using Settings"): the line only offers the ground tools
        Assert.True(panel.OpenJob("settings"));
        Assert.True(panel.SideTool.Other);
        Assert.Equal("Pick a ground tool here", panel.SideOtherLine);
        Assert.True(panel.Choose("fill", fill.Variants[0].Id));

        // and the panel's pick replaces it
        Assert.True(panel.SidePick(false, 2));
        Assert.Equal(new SideTool(false, 2, false), panel.SideTool);
        Assert.Null(panel.SideOtherLine);
    }

    [Fact]
    public void The_Brush_Area_switch_picks_the_group_s_first_tool_and_keeps_the_pointer()
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session);
        panel.ModeChanged(true);
        Assert.True(panel.SideSwitch(area: true));
        Assert.Equal("ground.area.smooth", panel.CurrentVariant!.Id);
        Assert.False(panel.SideSwitch(area: true)); // already there
        Assert.True(panel.SideSwitch(area: false));
        Assert.Equal("ground.add", panel.CurrentVariant!.Id);
    }

    [Fact]
    public void Materials_on_the_panel_put_recent_picks_first_then_the_ground_s_own()
    {
        MaterialChoice C(byte m, string category) => new(m, "m" + m, category, default, default);
        var all = new[] { C(9, "Stone"), C(3, "Ground"), C(5, "Ground"), C(1, "Wood"), C(12, "Ground") };
        var tiles = ShaperPanel.SideMaterialChoices(all, [9], 4);
        Assert.Equal(new byte[] { 9, 3, 5, 12 }, tiles.Select(t => t.Material));
        Assert.Equal(new byte[] { 3, 5, 12, 1, 9 }, ShaperPanel.SideMaterialChoices(all, [], 8).Select(t => t.Material));
    }

    [Fact]
    public void A_material_tile_holds_the_catalogue_s_own_choice_and_its_name()
    {
        // level-grass (Echo D. Void, 1.7.0): "when hovering over the material it doesn't show the name": the tip is this name.
        // The tiles hold the catalogue's own choices, names and all: nothing is copied or rebuilt for the panel.
        var all = new MaterialChoice[] { new(12, "Limestone", "Ground", default, default), new(15, "Clay", "Ground", default, default) };
        var tiles = ShaperPanel.SideMaterialChoices(all, [15], 8);
        Assert.Same(all[1], tiles[0]);
        Assert.Same(all[0].Name, tiles[1].Name);
    }

    // ---------------------------------------------------------------- layout: fits, never covers, never cuts

    private static readonly (float W, float H)[] Screens = [(1920, 1080), (1280, 720)];
    private static readonly float[] TextSizes = [1f, 1.4f];

    private static IEnumerable<SideTool> AllTools()
    {
        yield return SideTool.None;
        yield return new(false, -1, true);
        for (int i = 0; i < 6; i++) yield return new(false, i, false);
        for (int i = 0; i < 4; i++) yield return new(true, i, false);
    }

    private static readonly string[] LongNames =
        ["My hill", "Gatehouse with the long stairs and both towers", "Bridge", "Supercalifragilisticexpialidocious-bastion", "A", "Hut"];

    private static IEnumerable<SidePanelLayout> Every(string language)
    {
        var words = SideWords.Read("F2");
        foreach (var (w, h) in Screens)
        foreach (float ts in TextSizes)
        foreach (var dock in new[] { SideDock.Right, SideDock.Left })
        foreach (bool clickable in new[] { false, true })
        {
            float scale = Math.Min(w / 1920f, h / 1080f);
            yield return SidePanelLayout.Build(new(w, h, scale, ts, dock, true, SideTab.Terrain, SideTool.None, clickable, 0, 0, 1), words, [], null, M);
            foreach (var tool in AllTools())
                yield return SidePanelLayout.Build(new(w, h, scale, ts, dock, false, SideTab.Terrain, tool, clickable, 8, 0, 1), words, [],
                    tool.Other ? ShaperLocale.Get("side_panel.other_tool", language == "ko" ? "벽 채우기" : "Fill walls") : null, M);
            yield return SidePanelLayout.Build(new(w, h, scale, ts, dock, false, SideTab.Blueprints, SideTool.None, clickable, 8, 0, 1), words, [], null, M);
            yield return SidePanelLayout.Build(new(w, h, scale, ts, dock, false, SideTab.Blueprints, SideTool.None, clickable, 8, LongNames.Length, 1), words, LongNames, null, M);
        }
    }

    private static bool Overlaps(ShaperRect a, ShaperRect b) => a.X < b.Right - .5f && b.X < a.Right - .5f && a.Y < b.Bottom - .5f && b.Y < a.Bottom - .5f;

    internal static void CheckFits(SidePanelLayout l, string where)
    {
        var i = l.Input;
        float ts = l.Input.Folded ? ShaperTextScale.Of(i.TextScale) : l.TextScale;
        var hud = new ShaperUiLayout(i.Width, i.Height, i.Scale, ts);
        var w = l.Window;
        Assert.True(w.Width > 0 && w.Height > 0, $"{where}: empty panel {w}");
        Assert.True(w.X >= 0 && w.Y >= 0 && w.Right <= i.Width + .5f && w.Bottom <= i.Height + .5f, $"{where}: off screen {w}");
        Assert.True(w.X >= l.Room.X - .5f && w.Right <= l.Room.Right + .5f && w.Y >= l.Room.Y - .5f && w.Bottom <= l.Room.Bottom + .5f, $"{where}: outside its room {w} {l.Room}");
        foreach (var o in SidePanelLayout.Obstacles(i.Width, i.Height, i.Scale, ts, i.NavScale, i.CardScale, l.CardsKept, l.Dock))
            Assert.False(Overlaps(w, o), $"{where}: covers the ring or a card {w} {o}");
        Assert.False(Overlaps(w, hud.BadgeZone), $"{where}: covers the mode badge {w} {hud.BadgeZone}");
        Assert.False(Overlaps(w, hud.Strip), $"{where}: covers the tool strip {w} {hud.Strip}");
        Assert.False(Overlaps(w, hud.Hint), $"{where}: covers the hint row {w} {hud.Hint}");
        // Under Kiln's top-right status box, unless the body would scroll there: then it grows up from the same bottom, no further
        // than the mode badge and toast (checked above).
        var normal = SidePanelLayout.RoomFor(i.Width, i.Height, i.Scale, ts, l.Dock, false, i.NavScale, i.CardScale, l.CardsKept);
        // the ring, its tool list and the HUD always; the player's edge and the cards' first places unless the panel's words
        // need more room (the order: SidePanelEchoTests.CheckOrder)
        // (a folded tab sits on the open panel's edge: SidePanelEchoTests)
        Assert.True(i.Folded || l.Dock == i.Dock || SidePanelLayout.WholeWidth(i, i.Dock, ts, 0) < l.Window.Width, $"{where}: on the other edge without needing to");
        Assert.True(l.CardsKept == SidePanelLayout.Cards.Length || SidePanelLayout.WholeWidth(i, l.Dock, ts, SidePanelLayout.Cards.Length) < l.Window.Width,
            $"{where}: covers a card's first place without needing to ({l.CardsKept} kept)");
        if (w.Y < ShaperPanel.TopRightHudBottom * hud.HudUnit - .5f)
        {
            Assert.False(i.Folded, $"{where}: a folded tab over Kiln's top-right status box");
            Assert.True(w.Height > normal.Height + .5f && w.Bottom <= normal.Bottom + .5f, $"{where}: over Kiln's top-right status box without needing to be {w} {normal}");
        }
        if (i.Folded) return;
        Assert.True(l.Body.Height > 0, $"{where}: no room for the body");
        Assert.True(l.Footer.Bottom <= w.Bottom + .5f && l.Body.Bottom + SidePanelLayout.Bleed(l.Unit) <= l.Footer.Y + .5f && l.Body.Y >= l.Tabs.Max(t => t.Box.Bottom), $"{where}: header, body and footer overlap");
        foreach (var t in l.Tabs) Assert.True(t.Box.X >= w.X && t.Box.Right <= w.Right + .5f, $"{where}: a tab outside the panel");
        Assert.True(l.FoldButton.Right <= w.Right + .5f && l.FoldButton.X >= l.Tabs[1].Box.Right, $"{where}: fold button");
        foreach (var b in new[] { l.Undo!, l.Redo! }) Assert.True(b.Box.X >= w.X && b.Box.Right <= w.Right + .5f && b.Box.Bottom <= w.Bottom + .5f, $"{where}: undo/redo outside");
        foreach (var r in l.Switch.Concat(l.Tools).Concat(l.BlueprintTiles).Concat(l.Slots).Select(b => b.Box).Concat(l.MaterialTiles)
                     .Concat(l.Numbers.SelectMany(n => new[] { n.Less, n.Slider, n.More })))
            Assert.True(r.X >= -.5f && r.Right <= l.Body.Width + .5f && r.Width > 0, $"{where}: a body part wider than the body {r} {l.Body.Width}");
    }

    internal static void CheckNothingCut(SidePanelLayout l, string where)
    {
        foreach (var (line, room) in l.AllLines())
        {
            Assert.DoesNotContain("…", line.Text);
            Assert.True(line.Width <= room + .5f, $"{where}: \"{line.Text}\" is {line.Width} wide in {room}");
        }
    }

    [Fact]
    public void English_fits_beside_the_ring_cards_badge_hint_and_strip_at_every_screen_and_Text_size_and_nothing_is_cut()
    {
        int n = 0;
        foreach (var l in Every("en"))
        {
            string where = $"en {l.Input}";
            CheckFits(l, where);
            CheckNothingCut(l, where);
            n++;
        }
        Assert.True(n > 100);
    }

    [Fact]
    public void Korean_fits_and_wraps_and_nothing_is_cut()
    {
        using var korean = ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), "ko-kr"));
        Assert.Equal("지형", ShaperLocale.Get("side_panel.tabs.terrain"));
        foreach (var l in Every("ko"))
        {
            string where = $"ko {l.Input}";
            CheckFits(l, where);
            CheckNothingCut(l, where);
        }
    }

    [Fact]
    public void The_panel_is_never_narrow_where_there_is_room_and_grows_with_Text_size()
    {
        var words = SideWords.Read("F2");
        var at100 = SidePanelLayout.Build(new(1920, 1080, 1, 1, SideDock.Right, false, SideTab.Terrain, new(false, 0, false), false, 8, 0, 1), words, [], null, M);
        var at140 = SidePanelLayout.Build(new(1920, 1080, 1, 1.4f, SideDock.Right, false, SideTab.Terrain, new(false, 0, false), false, 8, 0, 1), words, [], null, M);
        var dig = SidePanelLayout.Build(at100.Input with { Tool = new(false, 1, false) }, words, [], null, M);
        Assert.Equal(SidePanelLayout.PreferredUnits, dig.Window.Width, 1);
        Assert.True(SidePanelLayout.Build(dig.Input with { TextScale = 1.4f }, words, [], null, M).Window.Width > dig.Window.Width);
        Assert.True(at100.Window.Right <= 1920 - SidePanelLayout.Margin + .5f);
        // At 1920×1080 every Terrain page fits without scrolling (Raise and Paint lay their tools and materials out in rows
        // across a wider panel beside the ring); at 140 % the tools and numbers still show above the materials.
        for (int i = 0; i < 6; i++)
        {
            var page = SidePanelLayout.Build(at100.Input with { Tool = new(false, i, false) }, words, [], null, M);
            Assert.True(page.Body.Height >= page.BodyHeight - .5f, $"brush {i}: {page.Body.Height} < {page.BodyHeight}");
            var big = SidePanelLayout.Build(at140.Input with { Tool = new(false, i, false) }, words, [], null, M);
            Assert.True(big.Body.Height >= big.Numbers[^1].Slider.Bottom - .5f, $"brush {i} at 140 %: {big.Body.Height} < {big.Numbers[^1].Slider.Bottom}");
        }
        // The number rows' sliders line up.
        Assert.Equal(at100.Numbers[0].Slider.X, at100.Numbers[1].Slider.X);
    }

    [Fact]
    public void At_1280x720_and_140_percent_the_panel_grows_up_before_its_body_scrolls()
    {
        // panel-review: the body scrolled while the space above the panel stayed empty (raise-1280x720-text140).
        var words = SideWords.Read("F2");
        float scale = 720f / 1080;
        foreach (var dock in new[] { SideDock.Right, SideDock.Left })
        {
            var normal = SidePanelLayout.RoomFor(1280, 720, scale, 1.4f, dock);
            var raise = SidePanelLayout.Build(new(1280, 720, scale, 1.4f, dock, false, SideTab.Terrain, new(false, 0, false), false, 8, 0, 1), words, [], null, M);
            Assert.True(raise.Body.Height >= raise.BodyHeight - .5f, $"{dock}: Raise still scrolls {raise.Body.Height} < {raise.BodyHeight}");
            Assert.True(raise.Window.Height > normal.Height, $"{dock}: no taller than before");
            Assert.InRange(normal.Bottom - raise.Window.Bottom, 0, 1); // it keeps its bottom (on a whole pixel) and grows up
            // a page that fits its room stays centred in it, under the status box
            var dig = SidePanelLayout.Build(raise.Input with { TextScale = 1, Tool = new(false, 1, false) }, words, [], null, M);
            Assert.True(dig.Window.Y >= ShaperPanel.TopRightHudBottom * new ShaperUiLayout(1280, 720, scale, 1).HudUnit);
        }
    }

    [Fact]
    public void Wrapping_keeps_every_letter_and_breaks_a_word_wider_than_the_line()
    {
        foreach (string text in new[] { "Supercalifragilisticexpialidocious", "Pick up the material you aim at", "모든설계도를한번에보기", "A B" })
        foreach (float width in new[] { 20f, 40f, 80f, 400f })
        {
            var lines = SidePanelLayout.Wrap(text, 12, width, M);
            Assert.Equal(text.Replace(" ", ""), string.Concat(lines).Replace(" ", ""));
            foreach (string line in lines)
                Assert.True(M(line, 12).Item1 <= width + .5f || System.Globalization.StringInfo.ParseCombiningCharacters(line).Length == 1, $"{line} in {width}");
        }
    }

    // ---------------------------------------------------------------- steady frames

    [Fact]
    public void The_panel_slides_in_from_its_edge_with_the_strip_s_tokens_and_settles()
    {
        float u = 1.5f;
        Assert.Equal(RingLook.StripSlideUnits * u, ShaperPanel.SideSlide(1000, 1000, u, SideDock.Right), 3);
        Assert.Equal(-RingLook.StripSlideUnits * u, ShaperPanel.SideSlide(1000, 1000, u, SideDock.Left), 3);
        float half = ShaperPanel.SideSlide(1000 + RingLook.StripEnterMs / 2, 1000, u, SideDock.Right);
        Assert.InRange(half, .01f, RingLook.StripSlideUnits * u / 2); // eased out: most of the way in by half time
        Assert.Equal(0, ShaperPanel.SideSlide(1000 + RingLook.StripEnterMs, 1000, u, SideDock.Right));
        Assert.Equal(0, ShaperPanel.SideSlide(1000, long.MinValue / 4, u, SideDock.Right)); // never shown: nothing moves
    }

    [Fact]
    public void A_steady_frame_lays_out_nothing_and_a_steady_tick_allocates_nothing()
    {
        var words = SideWords.Read("F2");
        var input = new SideLayoutInput(1920, 1080, 1, 1, SideDock.Right, false, SideTab.Terrain, new(false, 4, false), false, 8, 0, 1);
        int measured = 0;
        var layout = SidePanelLayout.Build(input, words, [], null, (t, s) => { measured++; return M(t, s); });
        Assert.True(measured > 0);
        // The draw keeps a layout while its input is equal: comparing the input allocates nothing.
        var same = input with { };
        bool changed = layout.Input != same; // the first compare makes the runtime's comparers once
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) changed |= layout.Input != same;
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.False(changed);
        Assert.NotEqual(input, input with { Tool = new(false, 5, false) });
        Assert.NotEqual(input, input with { WordsVersion = 2 });

        // The tick: once its words are read, ticks at the same time allocate nothing.
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session, now: 5_000);
        panel.ModeChanged(true);
        Assert.True(panel.Choose("ground", "ground.paint"));
        panel.TickSidePanel();
        Assert.True(panel.SideWordsRead); // the first tick reads the words (and a second later, again)
        for (int i = 0; i < 500; i++) panel.TickSidePanel(); // then the code is warm
        long[] windows = new long[3];
        for (int w = 0; w < windows.Length; w++)
        {
            before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 500; i++) panel.TickSidePanel();
            windows[w] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.True(windows.Min() == 0, $"a steady tick allocates: {string.Join(", ", windows)} bytes per 500 ticks");

        // The frame: laid out once, then kept without measuring a word or allocating, until its input changes.
        measured = 0;
        Func<string, float, (float, float)> measure = (t, units) => { measured++; return M(t, units); };
        var kept = panel.SideLayoutFor(input, measure);
        Assert.True(measured > 0);
        measured = 0;
        bool still = ReferenceEquals(kept, panel.SideLayoutFor(input, measure));
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) still &= ReferenceEquals(kept, panel.SideLayoutFor(input, measure));
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(still);
        Assert.Equal(0, measured);
        Assert.NotSame(kept, panel.SideLayoutFor(input with { TextScale = 1.4f }, measure));
    }

    // ---------------------------------------------------------------- settings and words

    [Fact]
    public void The_side_panel_is_on_on_the_right_and_open_by_default_and_its_choices_are_saved_in_the_client_settings_file()
    {
        var fresh = new ShaperClientSettings();
        Assert.True(fresh.SidePanel);
        Assert.False(fresh.SidePanelLeft);
        Assert.False(fresh.SidePanelFolded);
        Assert.Equal((true, SideDock.Right, false), SidePanelSettings.Read(null));
        Assert.False(SidePanelSettings.Save(null, SidePanelSettings.OnKey, false, out var error));
        Assert.NotEmpty(error);

        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "side-panel-test");
            Assert.Equal((true, SideDock.Right, false), SidePanelSettings.Read(config.Value));
            Assert.True(SidePanelSettings.Save(config, SidePanelSettings.OnKey, false, out var e1), e1);
            Assert.True(SidePanelSettings.Save(config, SidePanelSettings.LeftKey, true, out var e2), e2);
            Assert.True(SidePanelSettings.Save(config, SidePanelSettings.FoldedKey, true, out var e3), e3);
            Assert.Equal((false, SideDock.Left, true), SidePanelSettings.Read(config.Value));
            string file = File.ReadAllText(config.FilePath);
            Assert.Contains("\"sidePanel\"", file);
            Assert.Contains("\"sidePanelLeft\"", file);
            Assert.Contains("\"sidePanelFolded\"", file);
            Assert.True(SidePanelSettings.Save(config, SidePanelSettings.OnKey, true, out var e4), e4);
            Assert.True(SidePanelSettings.Save(config, SidePanelSettings.FoldedKey, false, out var e5), e5);
            Assert.Equal((true, SideDock.Left, false), SidePanelSettings.Read(config.Value));
        });
    }

    [Fact]
    public void Every_side_panel_text_is_in_English_and_Korean_with_the_same_placeholders()
    {
        string root = TuningTests.FindRoot();
        var en = JsonLocale.FromFolder(Path.Combine(root, "locales"));
        var ko = JsonLocale.FromFolder(Path.Combine(root, "locales"), "ko-kr");
        string[] keys =
        [
            "side_panel.tabs.terrain", "side_panel.tabs.blueprints", "side_panel.tab", "side_panel.fold",
            "side_panel.size", "side_panel.strength", "side_panel.more_materials", "side_panel.eyedropper", "side_panel.undo",
            "side_panel.redo", "side_panel.brush_hint", "side_panel.area_hint", "side_panel.area_note", "side_panel.use_key", "side_panel.back_key",
            "side_panel.blueprints_empty", "side_panel.open_blueprints", "side_panel.all_blueprints", "side_panel.other_tool",
            "side_panel.key", "side_panel.settings_heading", "side_panel.off", "side_panel.right", "side_panel.left",
            "side_panel.settings_note", "side_panel.pick_ground", "side_panel.toggle_key", "side_panel.hidden_toast", "side_panel.shown_toast",
            "side_panel.no_brushes", "side_panel.no_area_tools",
        ];
        var holes = new System.Text.RegularExpressions.Regex(@"\{\d+[^}]*\}");
        foreach (string key in keys)
        {
            string e = en.Text(key, []), k = ko.Text(key, []);
            Assert.NotEqual(key, e);
            Assert.NotEqual(key, k);
            Assert.NotEqual(e, k);
            Assert.Equal(holes.Matches(e).Select(m => m.Value).Order(), holes.Matches(k).Select(m => m.Value).Order());
            Assert.DoesNotContain("…", e);
            Assert.DoesNotContain("…", k);
        }
        // Every key the code asks for is one of these (nothing read that no file has).
        foreach (string file in new[] { "src/Panel/ShaperPanel.SidePanel.cs", "src/Panel/SidePanelLayout.cs" })
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(root, file)), "\"(side_panel\\.[a-z_.]+)\""))
                Assert.Contains(m.Groups[1].Value, keys);
    }
}
