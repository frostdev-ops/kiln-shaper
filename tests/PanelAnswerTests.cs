using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;
namespace KilnShaper.Tests;

/// <summary>audit-ring: whatever the player asks from a card, the ring or a brush, the server's answer reaches them: in the
/// card's footer, and as a toast when the panel is closed (nobody can see the footer then).</summary>
[Collection("PanelBrushFactory")]
public sealed class PanelAnswerTests
{
    private static readonly MaterialChoice Stone = new(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4));
    private static readonly MaterialChoice Sand = new(12, "Sand", "Ground", new(78), new(4, 3, 2, 1));

    private static (PanelSessionTests.Session Session, ShaperPanel Panel, List<string> Said) Rig(Func<long>? clock = null)
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        var panel = new ShaperPanel(session) { Clock = clock ?? (() => 1000), Say = said.Add, EscapeToast = _ => { } };
        panel.SetMaterials([Stone, Sand]);
        panel.SetGrid(.5, default);
        return (session, panel, said);
    }

    private static ShaperToolClick Click(bool repeat = false) => new(new(1, 2, 3), false, KeyMods.None, repeat);

    // ---- the card's own buttons ----

    [Fact] public void A_refused_Copy_says_why_instead_of_still_copying()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        p.OpenJob("copy");
        Assert.True(p.Choose("copy", "copy.copy"));
        p.Tick();
        var sent = Assert.Single(session.Sent, s => s.Op == "copy");
        session.Refuse(sent.Id, RefusalCode.NoSelection, "Mark an area first.");
        p.Tick();
        Assert.Equal("Mark an area first.", p.Message);
    }

    [Fact] public void A_finished_Copy_says_what_it_copied_and_how_to_paste_it()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        p.OpenJob("copy");
        p.Choose("copy", "copy.copy");
        p.Tick();
        session.Answer(session.Sent.Single(s => s.Op == "copy").Id);
        p.Tick();
        Assert.StartsWith("Done", p.Message);
        Assert.Contains(ShaperLocale.Key("paste"), p.Message);
    }

    [Fact] public void A_refused_corner_from_the_card_says_why()
    {
        var (session, panel, said) = Rig();
        using var p = panel;
        p.OpenJob("area");
        session.Aim = new(1, 2, 3);
        p.AtAim("pos1");
        p.Tick();
        session.Refuse(session.Sent.Single(s => s.Op == "pos1").Id, RefusalCode.BadArguments, "That spot is outside the world.");
        p.Tick();
        Assert.Equal("That spot is outside the world.", p.Message);
        Assert.Empty(said);                              // the card is open: its footer says it
    }

    [Fact] public void A_refusal_that_arrives_after_the_panel_closed_shows_as_a_toast()
    {
        var (session, panel, said) = Rig();
        using var p = panel;
        p.OpenJob("copy");
        p.Choose("copy", "copy.copy");
        p.Tick();
        p.Close();
        session.Refuse(session.Sent.Single(s => s.Op == "copy").Id, RefusalCode.TooLarge, "That area is too big to copy.");
        p.Tick();
        Assert.Equal(["That area is too big to copy."], said);
    }

    [Fact] public void An_answer_for_another_card_is_not_said_on_this_one()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        p.OpenJob("copy");
        p.Choose("copy", "copy.copy");
        p.Tick();
        p.OpenJob("fill");
        session.Answer(session.Sent.Single(s => s.Op == "copy").Id);
        p.Tick();
        Assert.DoesNotContain("Done", p.Message);
    }

    [Fact] public void A_shape_the_server_turns_down_with_the_card_closed_says_why()
    {
        // Aimed tools work with the card closed: only a red flash showed before, never the reason.
        var (session, panel, said) = Rig();
        using var p = panel;
        p.OpenJob("shapes");
        p.Choose("shapes", "shapes.sphere");
        Assert.False(p.IsOpen);
        p.ArmedTool!.Primary(Click());
        session.Refuse(p.State.PreviewId); p.Tick();
        Assert.Equal(["You cannot build here."], said);
    }

    [Fact] public void A_change_turned_down_after_Enter_with_the_card_closed_says_why()
    {
        var (session, panel, said) = Rig();
        using var p = panel;
        Assert.True(p.Stage(new("set")));
        session.Answer(1); p.Tick();
        Assert.True(p.Apply());
        session.Refuse(session.Sent[^1].Id); p.Tick();
        Assert.Equal(["You cannot build here."], said);
    }

    [Fact] public void A_tool_the_player_may_not_use_says_why_when_the_small_cards_menu_picks_it()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        session.Grant = session.Grant with { Tabs = ShaperTabs.Shape };   // the whole-area ground tools, not the brushes
        p.OpenJob("ground");
        var before = p.CurrentVariant;
        var dig = ShaperJobs.ById("ground")!.Variants.Single(v => v.Id == "ground.dig");
        p.PickTile(dig);
        Assert.Same(before, p.CurrentVariant);
        Assert.Equal(ShaperPanel.WhyVariant(dig, session.Grant), p.Message);
        Assert.NotEmpty(p.Message);
    }

    // ---- brushes ----

    [Fact] public void A_dab_on_ground_the_player_may_not_change_says_so_once_per_stroke()
    {
        long now = 1000;
        var (session, panel, said) = Rig(() => now);
        using var p = panel;
        p.OpenJob("ground");
        Assert.True(p.Choose("ground", "ground.dig"));
        Assert.False(p.IsOpen);
        var tool = p.ArmedTool!;
        tool.Primary(Click());
        for (int i = 0; i < 5; i++)
        {
            session.Refuse(session.Sent[^1].Id); p.Tick();
            now += 100;
            tool.Primary(Click(repeat: true));
        }
        Assert.Equal(["You cannot build here."], said);
        session.Refuse(session.Sent[^1].Id); p.Tick();
        now += 5000;
        tool.Primary(Click());                            // a new stroke later: said again
        session.Refuse(session.Sent[^1].Id); p.Tick();
        Assert.Equal(2, said.Count);
    }

    [Fact] public void A_stroke_past_a_protected_object_says_so_once_though_its_distance_changes()
    {
        long now = 1000;
        var (session, panel, said) = Rig(() => now);
        using var p = panel;
        p.Choose("ground", "ground.dig");
        var tool = p.ArmedTool!;
        tool.Primary(Click());
        for (int metres = 12; metres > 6; metres--)
        {
            session.Refuse(session.Sent[^1].Id, RefusalCode.Protected, $"Flame Altar (about {metres} m north) is protected: move the selection."); p.Tick();
            now += 100;
            tool.Primary(Click(repeat: true));
        }
        Assert.Equal(["Flame Altar (about 12 m north) is protected: move the selection."], said);
        session.Refuse(session.Sent[^1].Id, RefusalCode.TooLarge, "Too big for one dab."); p.Tick();   // another reason is news
        Assert.Equal(2, said.Count);
    }

    [Fact] public void A_dab_that_found_no_ground_is_left_to_the_clients_own_hint()
    {
        var (session, panel, said) = Rig();
        using var p = panel;
        p.Choose("ground", "ground.dig");
        p.ArmedTool!.Primary(Click());
        session.Refuse(session.Sent[^1].Id, RefusalCode.Nothing, "Nothing there."); p.Tick();
        Assert.Empty(said);
    }

    [Fact] public void Swap_material_asks_for_the_material_to_change_before_it_dabs()
    {
        var (session, panel, said) = Rig();
        using var p = panel;
        p.OpenJob("ground");
        Assert.True(p.Choose("ground", "ground.replace"));
        var line = p.EnterLine();
        Assert.False(line.Ready);
        Assert.Equal(ShaperLocale.Get("panel.enter.pick_from"), line.Reason);
        p.ArmedTool!.Primary(Click());
        p.ArmedTool!.Primary(Click(repeat: true));
        p.Tick();
        Assert.DoesNotContain(session.Sent, s => s.Op == "brush");   // the server would only refuse each dab
        Assert.Equal([ShaperLocale.Get("panel.enter.pick_from")], said);
        p.SetFromMaterial(12);
        Assert.True(p.EnterLine().Ready);
        p.ArmedTool!.Primary(Click());
        Assert.Equal("12", session.Sent.Single(s => s.Op == "brush").Args.GetString("from"));
    }

    // ---- Enter ----

    [Fact] public void Enter_while_the_preview_still_builds_says_so()
    {
        var (session, panel, said) = Rig();
        using var p = panel;
        Assert.True(p.Stage(new("set")));
        Assert.False(p.Apply());
        Assert.Equal([ShaperLocale.Get("toasts.preview_not_ready")], said);
        session.Answer(1); p.Tick();
        Assert.True(p.Apply());
    }

    [Fact] public void Enter_too_early_with_the_card_open_is_said_once_in_its_footer()
    {
        var (_, panel, said) = Rig();
        using var p = panel;
        p.OpenJob("fill");
        Assert.True(p.Stage(new("set")));
        Assert.False(p.Apply());
        Assert.Equal(ShaperLocale.Get("toasts.preview_not_ready"), p.Message);
        Assert.Empty(said);                               // no toast with the same words over the card
    }

    [Fact] public void A_big_area_gets_longer_than_a_small_one_before_its_preview_counts_as_lost()
    {
        Assert.Equal(25_000, ShaperPanel.PreviewPatienceMs(8));
        Assert.True(ShaperPanel.PreviewPatienceMs(500_000_000) >= 120_000);
        Assert.Equal(ShaperPanel.PreviewPatienceMs(long.MaxValue), ShaperPanel.PreviewPatienceMs(100_000_000_000));   // bounded
    }

    // ---- a mix of materials ----

    [Fact] public void Picking_one_material_ends_the_mix_and_the_change_uses_that_material()
    {
        var (_, panel, _) = Rig();
        using var p = panel;
        p.OpenJob("fill"); p.Choose("fill", "fill.set");
        p.SetMaterial(9);
        p.OpenMaterialPicker();
        p.PickMaterial(12, addToMix: true);
        var fill = ShaperJobs.ById("fill")!.Variants.Single(v => v.Id == "fill.set");
        Assert.Equal("9:1,12:1", p.DraftFor(fill).Parameters!["pattern"]);
        p.PickMaterial(12, addToMix: false);
        Assert.False(p.DraftFor(fill).Parameters!.ContainsKey("pattern"));
        Assert.Equal("12", p.DraftFor(fill).Parameters!["material"]);
        Assert.Empty(p.CurrentMix);
    }

    [Fact] public void The_card_says_it_will_use_the_mix_while_one_is_set()
    {
        var (_, panel, _) = Rig();
        using var p = panel;
        p.OpenJob("fill"); p.Choose("fill", "fill.set");
        p.SetMaterial(9);
        p.PickMaterial(12, addToMix: true);
        string line = p.EnterLine().Text;
        Assert.Contains("Stone Block ×1", line);
        Assert.Contains("Sand ×1", line);
    }

    // ---- the material picker ----

    [Fact] public void The_picker_has_every_material_the_server_sent()
    {
        var (_, panel, _) = Rig();
        using var p = panel;
        p.SetMaterials(Enumerable.Range(1, 200).Select(i => new MaterialChoice((byte)i, $"Material {i:000}", i < 128 ? "Ground" : "Blocks", new((uint)i), default)));
        p.OpenMaterialPicker();
        Assert.Equal(200, p.PickerPageNow().List.Count);
    }

    [Theory]
    [InlineData(0f, 0, 6)]            // at the top: the four rows in view and two more
    [InlineData(-1000f, 8, 16)]       // scrolled ten rows down
    [InlineData(-100000f, 25, 25)]    // past the end (a shorter list after a search): nothing
    public void Only_the_rows_in_view_and_a_margin_are_drawn(float top, int first, int end) =>
        Assert.Equal((first, end), PanelLayout.RowsInView(top, 100, 25, 0, 400));

    [Fact] public void The_picker_starts_at_its_first_row_after_a_new_search_or_tab()
    {
        var (_, panel, _) = Rig();
        using var p = panel;
        p.OpenMaterialPicker();
        p.PickerPageNow(); p.PickerMoved();                  // as it opens
        Assert.False(p.PickerMoved());                       // the same page next frame keeps its scroll
        p.PickMaterial(12, addToMix: true);
        Assert.False(p.PickerMoved());                       // and so does a pick, on a list that didn't change
        p.SearchMaterials("sand");
        Assert.True(p.PickerMoved());
        Assert.False(p.PickerMoved());
        p.ShowPickerTab(0);                                  // All again (it opened on the first group: nothing recent yet)
        Assert.True(p.PickerMoved());
    }

    [Fact] public void Materials_have_this_players_names_and_the_search_finds_both()
    {
        var names = new Dictionary<uint, string>();
        var session = new PanelSessionTests.Session();
        long now = 10_000;
        using var p = new ShaperPanel(session) { Clock = () => now, EscapeToast = _ => { }, ItemName = id => names.GetValueOrDefault(id.Value) };
        p.SetMaterials([Stone, Sand]);
        p.Tick();
        Assert.Equal("Stone Block", p.Materials.Of(9)!.Name);            // the game's texts aren't loaded yet
        names[77] = "돌 블록";
        now += 5000; p.Tick();
        Assert.Equal("돌 블록", p.Materials.Of(9)!.Name);
        Assert.Equal("Sand", p.Materials.Of(12)!.Name);
        Assert.Equal((byte)9, Assert.Single(p.Materials.Find("All", "돌")).Material);
        Assert.Equal((byte)9, Assert.Single(p.Materials.Find("All", "stone")).Material);
        names[77] = "Stone Block";                                       // the player goes back to English
        now += 5000; p.Tick();
        Assert.Equal("Stone Block", p.Materials.Of(9)!.Name);
    }

    // ---- History ----

    [Fact] public void Undo_picked_on_the_ring_reads_the_list_its_card_shows()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        p.OpenJob("fill"); p.Tick();
        Assert.True(p.Choose("history", "history.undo"));
        Assert.Contains(session.Sent, s => s.Op == "history");
        string says = p.Message;
        session.Answer(session.Sent.Single(s => s.Op == "history").Id, data: new ShaperArgs().Set("offset", 0).Set("next", -1).Set("more", false)
            .Set("undo", 1).Set("redo", 0).Set("undo.0.id", 5).Set("undo.0.label", "Fill").Set("undo.0.cells", 10));
        p.Tick();
        Assert.Equal("Fill", Assert.Single(p.History.Entries).Name);
        Assert.Equal(says, p.Message);                       // the undo's preview keeps the footer
    }

    [Fact] public void An_undo_from_the_History_card_reads_the_list_again_and_adds_no_row_of_its_own()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        p.OpenJob("history"); p.Tick();
        session.Answer(session.Sent.Single(s => s.Op == "history").Id, data: new ShaperArgs().Set("offset", 0).Set("next", -1).Set("more", false)
            .Set("undo", 1).Set("redo", 0).Set("undo.0.id", 5).Set("undo.0.label", "Fill").Set("undo.0.cells", 10));
        p.Tick();
        Assert.True(p.Stage(new("undo")));
        session.Answer(p.State.PreviewId, data: new ShaperArgs().Set("steps", 1).Set("cells", 10).Set("to", 5)); p.Tick();
        Assert.True(p.Apply());
        uint undo = session.Sent[^1].Id;
        session.AnswerAs(undo, "undo", 5, "Undid Fill."); p.Tick();
        Assert.DoesNotContain(p.History.Entries, e => e.Name == "Undo");
        Assert.Equal("history", session.Sent[^1].Op);        // the list is read again
        session.Answer(session.Sent[^1].Id, data: new ShaperArgs().Set("offset", 0).Set("next", -1).Set("more", false)
            .Set("undo", 0).Set("redo", 1).Set("redo.0.id", 5).Set("redo.0.label", "Fill").Set("redo.0.cells", 10));
        p.Tick();
        var row = Assert.Single(p.History.Entries);
        Assert.True(row.Undone);
        Assert.Equal("Undid Fill.", p.Message);              // the undo's own words stay
    }

    [Fact] public void After_a_new_change_only_what_the_server_can_still_redo_is_listed()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        p.OpenJob("history"); p.Tick();
        session.Answer(session.Sent.Single(s => s.Op == "history").Id, data: HistoryPage(0, [4], [5], 2)); p.Tick();
        Make(9);
        Assert.Equal("history", session.Sent[^1].Op);
        session.Answer(session.Sent[^1].Id, data: HistoryPage(0, [9, 4], [], 2)); p.Tick();
        Assert.Equal([(9L, false), (4L, false)], p.History.Entries.Select(e => (e.Id, e.Undone)));
        Make(10);                                            // nothing undone in the list: the new row is all there is to know
        Assert.NotEqual("history", session.Sent[^1].Op);
        Assert.Equal([10L, 9, 4], p.History.Entries.Select(e => e.Id));

        void Make(long journal)
        {
            Assert.True(p.Stage(new("set")));
            session.Answer(p.State.PreviewId, 10); session.Surface(p.State.PreviewId); p.Tick();
            Assert.True(p.Apply());
            session.AnswerAs(session.Sent[^1].Id, "set", journal, "Filled."); p.Tick();
        }
    }

    [Fact] public void Opening_the_History_card_again_reads_what_happened_meanwhile()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        p.OpenJob("history"); p.Tick();
        p.OpenToolSettings();                                // closes it
        Assert.False(p.IsOpen);
        int before = session.Sent.Count(s => s.Op == "history");
        p.OpenToolSettings(); p.Tick();
        Assert.True(p.IsOpen);
        Assert.Equal(before + 1, session.Sent.Count(s => s.Op == "history"));
    }

    private static ShaperArgs HistoryPage(int offset, long[] undo, long[] redo, int total)
    {
        var data = new ShaperArgs().Set("offset", offset).Set("undo", undo.Length).Set("redo", redo.Length);
        int next = offset + undo.Length + redo.Length;
        data.Set("next", next < total ? next : -1).Set("more", next < total);
        for (int i = 0; i < undo.Length; i++) data.Set($"undo.{i}.id", undo[i]).Set($"undo.{i}.label", "Fill").Set($"undo.{i}.cells", 10);
        for (int i = 0; i < redo.Length; i++) data.Set($"redo.{i}.id", redo[i]).Set($"redo.{i}.label", "Fill").Set($"redo.{i}.cells", 10);
        return data;
    }

    [Fact] public void A_long_history_keeps_its_length_while_its_pages_are_read_again()
    {
        // The list is what the card scrolls: cut to its first page, it would jump up to row 12 after every undo.
        var (session, panel, _) = Rig();
        using var p = panel;
        void Page(int offset, long[] undo, long[] redo) { session.Answer(session.Sent[^1].Id, data: HistoryPage(offset, undo, redo, 30)); p.Tick(); }
        long[] ids = [.. Enumerable.Range(0, 30).Select(i => 130L - i)];
        p.OpenJob("history"); p.Tick();
        Page(0, ids[..12], []);
        Assert.Equal(12, p.History.Entries.Count);           // nothing to keep yet: rows show as they come
        Page(12, ids[12..24], []); Page(24, ids[24..], []);
        Assert.Equal(ids, p.History.Entries.Select(e => e.Id));
        p.RefreshHistory();                                  // two changes were undone
        Page(0, ids[2..14], []);
        Assert.Equal(30, p.History.Entries.Count);
        Assert.Equal(ids[2..14], p.History.Entries.Take(12).Select(e => e.Id));
        Assert.Equal(30, p.History.Entries.Select(e => e.Id).Distinct().Count());
        Page(12, ids[14..26], []);
        Assert.Equal(30, p.History.Entries.Count);
        Page(24, ids[26..], ids[..2]);
        Assert.Equal([.. ids[2..], .. ids[..2]], p.History.Entries.Select(e => e.Id));   // applied first, then undone
        Assert.Equal(2, p.History.Entries.Count(e => e.Undone));
    }

    [Fact] public void The_History_card_says_why_it_cannot_read_the_list_and_leaves_its_summary_to_the_list()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        Assert.True(p.Choose("history", "history.undo"));    // reads the list without a word
        p.OpenJob("history"); p.Tick();
        string before = p.Message;
        session.AnswerAs(session.Sent.Last(s => s.Op == "history").Id, "history", 0, "You can undo 3 changes."); p.Tick();
        Assert.Equal(before, p.Message);                     // the rows say it, and the card says once that a restart empties them
        p.OpenJob("fill"); p.OpenJob("history"); p.Tick();
        session.Refuse(session.Sent.Last(s => s.Op == "history").Id, RefusalCode.WorldRefused, "The list can't be read now."); p.Tick();
        Assert.Equal("The list can't be read now.", p.Message);
    }

    // ---- another server ----

    [Fact] public void Nothing_from_the_last_server_is_said_or_sent_on_the_next_one()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        session.Grant = session.Grant with { Admin = true };
        p.OpenJob("fill");
        p.SetIncludeProtected(true);
        p.PickTile(ShaperJobs.ById("fill")!.Variants[0]);
        Assert.True(p.DraftFor(p.CurrentVariant!).IncludeProtected);
        p.Stage(new("set"));
        session.Refuse(p.State.PreviewId); p.Tick();
        Assert.Equal("You cannot build here.", p.Message);
        session.Connected = false; session.GrantChange(); p.Tick();
        session.Connected = true;
        session.Grant = session.Grant with { Admin = false };
        session.GrantChange(); p.Tick();
        p.OpenJob("fill");
        Assert.DoesNotContain("You cannot build here.", p.Message);
        // the switch only admins see would make this server turn every change down
        Assert.False(p.DraftFor(p.CurrentVariant!).IncludeProtected);
    }

    [Fact] public void Losing_admin_rights_turns_Include_protected_off_in_the_tool_in_hand_too()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        session.Grant = session.Grant with { Admin = true };
        p.OpenJob("shapes");
        p.SetIncludeProtected(true);
        p.Choose("shapes", "shapes.sphere");
        session.Grant = session.Grant with { Admin = false };
        session.GrantChange(); p.Tick();
        p.ArmedTool!.Primary(Click());
        Assert.False(session.Sent[^1].Flags.HasFlag(RequestFlags.IncludeProtected));
    }

    [Fact] public void A_change_is_named_in_the_games_language()
    {
        Assert.Equal(ShaperLocale.Get("tools.fill.variants.set"), ShaperPanel.PlainOperation("set"));
        foreach (string op in new[] { "walls", "sphere", "raise", "hollowsphere", "clearcube", "masonry" })
            Assert.Equal(ShaperLocale.Get("ops." + op + ".name"), ShaperPanel.PlainOperation(op)); // text-keys: ops.*.name
        Assert.Equal("Something-else", ShaperPanel.PlainOperation("something-else"));
        Assert.Equal(ShaperLocale.Get("panel.history.edit"), ShaperPanel.PlainOperation(""));
    }

    // ---- the cards' scale ----

    [Fact] public void Switching_Kilns_UI_scale_setting_reaches_the_side_panel_before_a_card_opens()
    {
        var (_, panel, _) = Rig();
        using var p = panel;
        p.ReadCardScale(false);
        Assert.True(p.CardsAtDpi);
        p.ReadCardScale(null);                           // a Kiln that doesn't say: what was known stays
        Assert.True(p.CardsAtDpi);
        p.ReadCardScale(true);
        Assert.False(p.CardsAtDpi);
        p.OpenJob("fill");
        p.ReadCardScale(false);                          // an open card measures its own window's scale
        Assert.False(p.CardsAtDpi);
    }

    [Fact] public void A_brush_turned_down_to_nothing_leaves_Smooth_area_and_Level_area_a_strength_the_server_takes()
    {
        var (_, panel, _) = Rig();
        using var p = panel;
        p.OpenJob("ground");
        p.SideNumber("strength", 0);
        var ground = ShaperJobs.ById("ground")!;
        foreach (var v in ground.Group("area").Where(v => v.Op is "smooth" or "flatten"))
            Assert.Equal("0.01", p.DraftFor(v).Parameters!["strength"]);
        Assert.Equal("0", p.DraftFor(ground.Variants.First(v => v.Op == "brush")).Parameters!["strength"]);
    }

    [Fact] public void A_curve_thickness_let_go_just_before_the_card_closed_is_still_sent()
    {
        var (session, panel, _) = Rig();
        using var p = panel;
        p.OpenJob("area");
        p.Choose("area", "area.curve");
        p.Tick();
        session.Sent.Clear();
        p.CurveThickness.Change("radius", 7.5, Environment.TickCount64);
        p.Close();
        p.Tick();
        var sent = Assert.Single(session.Sent, s => s.Op == "curve");
        Assert.Equal(7.5, sent.Args.GetDouble("radius"));
    }
}
