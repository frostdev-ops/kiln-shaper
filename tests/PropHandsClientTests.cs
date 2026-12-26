using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>prop-hands, client side: the aimed object, picking up, the hint row, putting back and Place more.</summary>
public sealed class PropHandsClientTests
{
    private static readonly PropTemplate Chest = new(Guid.Parse("4f1f7a3e-2d6b-4c55-9d8e-0b5a1c2d3e4f"), "Prop_Storage_Chest", "Wooden chest", "Storage", 77);

    private static (PropsClientTests.Session Session, PropsClientModel Model) Aimed(PropLook look, uint clientEntity = 5)
    {
        var session = new PropsClientTests.Session();
        var model = new PropsClientModel(session, action => action());
        model.SendWalls(new(4.8, 2.2, 3), clientEntity);
        var sent = Assert.Single(session.Sent);
        Assert.Equal("props-walls", sent.Op);
        Assert.Equal(4.8, sent.Args.GetDouble(PropLook.X));
        session.Answer(1, "props-walls", new ShaperArgs().Set(PropLook.Key, look.Encode()));
        Assert.Equal(clientEntity, model.Snapshot.Look!.ClientEntity);
        return (session, model);
    }

    private static PropLook ChairLook(float size = 1, string? move = null, string? brief = null) =>
        new(10, "Wooden chair", PropsCatalogueTests.Chair, new(5, 2, 3), Quaternion.CreateFromYawPitchRoll(.5f, 0, 0), size, 123, move, brief);

    [Fact]
    public void A_picked_up_object_follows_the_placement_tool_and_the_click_stages_its_put_down()
    {
        var (session, model) = Aimed(ChairLook());
        using var lease = model;
        model.Tool = new(Yaw: 45, Distance: 9);
        Assert.Null(model.PickUp(copy: false));
        var held = model.Held!;
        Assert.Equal(10u, held.Entity);
        Assert.False(held.Copy);
        Assert.Equal(PropsCatalogueTests.ChairId, model.Tool.Template!.Id);
        Assert.Equal(0, model.Tool.Yaw); // the turn starts from the object's own
        Assert.Equal(9, model.Tool.Distance);
        model.Target(new(7.5, 2, 3), Vector3.UnitY);
        var drafts = new List<PanelDraft>();
        var tool = new PropsPlacementTool(model, session, d => { drafts.Add(d); return true; });
        tool.Primary(new(new(2, 4, 6), true, 0, false));
        var draft = Assert.Single(drafts);
        Assert.Equal("prop-move", draft.Operation);
        Assert.Equal("10", draft.Parameters!["entity"]);
        Assert.Equal("7.5", draft.Parameters["x"]);
        Assert.Equal(held.Token, draft.Parameters["held"]);
        Assert.False(draft.Refund);
        Assert.True(model.Held!.Staged);
        Assert.Single(session.Sent); // only the walls request: the client never writes the world
    }

    [Fact]
    public void Putting_it_back_restores_the_tool_and_has_the_server_forget_a_staged_put_down()
    {
        var (session, model) = Aimed(ChairLook());
        using var lease = model;
        model.Tool = new(Yaw: 45);
        model.PickUp(copy: false);
        Assert.True(model.PutBack());
        Assert.Null(model.Held);
        Assert.Null(model.Tool.Template);
        Assert.Equal(45, model.Tool.Yaw);
        Assert.Single(session.Sent); // nothing was staged: nothing to forget
        Assert.Contains("stays where it was", model.Snapshot.Status);

        model.PickUp(copy: false);
        string token = model.Held!.Token;
        model.Target(new(7, 2, 3), Vector3.UnitY);
        new PropsPlacementTool(model, session, _ => true).Primary(new(new(2, 4, 6), true, 0, false));
        Assert.True(model.PutBack());
        var forget = session.Sent[^1];
        Assert.Equal("props-held", forget.Op);
        Assert.Equal(token, forget.Args.GetString("drop"));
        Assert.False(model.PutBack());
    }

    [Fact]
    public void Fine_turning_a_held_prop_restores_FreeRotation_on_put_back_and_put_down()
    {
        var (session, model) = Aimed(ChairLook());
        using var lease = model;
        model.Tool = new(Yaw: 30, FreeRotation: false);
        Assert.Null(model.PickUp(copy: false));
        model.Tool = PropTurn.By(model.Tool, 0, 1.5);
        Assert.True(model.Tool.FreeRotation);
        Assert.True(model.PutBack());
        Assert.False(model.Tool.FreeRotation);
        Assert.Equal(30, model.Tool.Yaw);

        // Completing a put-down also restores the pre-pickup FreeRotation state.
        model.Tool = new(Yaw: 12.5, FreeRotation: true);
        Assert.Null(model.PickUp(copy: false));
        string token = model.Held!.Token;
        model.Tool = PropTurn.Snap(model.Tool);
        Assert.False(model.Tool.FreeRotation);
        session.Answer(9, "prop-move", new ShaperArgs().Set("kind", "prop-held").Set("held", token));
        Assert.Null(model.Held);
        Assert.True(model.Tool.FreeRotation);
        Assert.Equal(12.5, model.Tool.Yaw);
    }

    [Fact]
    public void The_put_down_answer_ends_the_hold_and_a_shift_copy_stays_in_hand()
    {
        var (session, model) = Aimed(ChairLook());
        using var lease = model;
        model.PickUp(copy: true);
        string token = model.Held!.Token;
        model.Target(new(7, 2, 3), Vector3.UnitY);
        var tool = new PropsPlacementTool(model, session, _ => true);
        tool.Primary(new(new(2, 4, 6), true, KeyMods.Shift, false));
        session.Answer(9, "prop-duplicate", new ShaperArgs().Set("kind", "prop-held").Set("held", token));
        Assert.NotNull(model.Held);
        Assert.False(model.Held!.Staged);
        Assert.Contains("Still copying", model.Snapshot.Status);
        tool.Primary(new(new(2, 4, 6), true, 0, false));
        session.Answer(10, "prop-duplicate", new ShaperArgs().Set("kind", "prop-held").Set("held", token));
        Assert.Null(model.Held);
        Assert.Null(model.Tool.Template);

        model.Tool = model.Tool with { KeepCopying = true };
        model.PickUp(copy: true);
        session.Answer(11, "prop-duplicate", new ShaperArgs().Set("kind", "prop-held").Set("held", model.Held!.Token));
        Assert.NotNull(model.Held);
    }

    [Fact]
    public void A_move_answer_for_another_pick_up_changes_nothing()
    {
        var (session, model) = Aimed(ChairLook());
        using var lease = model;
        model.PickUp(copy: false);
        session.Answer(9, "prop-move", new ShaperArgs().Set("kind", "prop-held").Set("held", "someone-else"));
        Assert.NotNull(model.Held);
        session.Answer(10, "prop-move", new ShaperArgs().Set("kind", "prop-held").Set("held", model.Held!.Token));
        Assert.Null(model.Held);
    }

    [Fact]
    public void Refused_objects_say_why_and_nothing_is_picked_up()
    {
        var (_, model) = Aimed(ChairLook(move: "Flame Altars can't be picked up."));
        using var lease = model;
        Assert.Equal("Flame Altars can't be picked up.", model.PickUp(copy: false));
        Assert.Null(model.Held);
        Assert.Equal("Flame Altars can't be picked up.", model.Snapshot.Status);
        model.ClearLook();
        Assert.Equal("Aim at an object first.", model.PickUp(copy: true));
        Assert.Equal("Aim at an object first.", model.PlaceMore());
    }

    [Fact]
    public void The_hint_row_names_the_aimed_object_and_the_keys_or_why_not()
    {
        var (_, model) = Aimed(ChairLook());
        using var lease = model;
        Assert.Equal(new[] { ShaperHint.Press("F", "Pick up Wooden chair"), ShaperHint.Press("C", "Copy"), ShaperHint.Press("E", "Place more") },
            PropsPlacementTool.Hint(model));
        model.Tool = new(Template: PropsCatalogueTests.Chair);
        Assert.Equal(ShaperHint.Left("Preview here"), PropsPlacementTool.Hint(model)![0]);
        // A key the player unbound on Kiln's Keys page isn't offered; a rebound one shows its new key.
        var hints = PropsPlacementTool.Hint(model, k => k == PropHandKey.PickUp ? null : k == PropHandKey.Copy ? "G" : "E")!;
        Assert.DoesNotContain(hints, h => h.Label.StartsWith("Pick up", StringComparison.Ordinal));
        Assert.Contains(ShaperHint.Press("G", "Copy"), hints);

        var (_, chest) = Aimed(new PropLook(11, "Wooden chest", Chest, new(5, 2, 3), Quaternion.Identity, 1, 77, "It has items.", "has items"));
        using var chestLease = chest;
        Assert.Equal(new[] { ShaperHint.Press("F", "Can't pick up Wooden chest: has items"), ShaperHint.Press("C", "Copy"), ShaperHint.Press("E", "Place more") },
            PropsPlacementTool.Hint(chest));
        var (_, altar) = Aimed(new PropLook(12, "Flame Altar", null, new(5, 2, 3), Quaternion.Identity, 1, 0,
            "Flame Altars can't be picked up.", null, "Flame Altars can't be copied.", null, "Flame Altars can't be placed."));
        using var altarLease = altar;
        Assert.Equal(new[] { ShaperHint.Press("F", "Can't pick up Flame Altar") }, PropsPlacementTool.Hint(altar));
        // A long name stays whole: the row shrinks to fit (ShaperHintBoard.Lay).
        const string Long = "Large ornate bookshelf with candles and old maps";
        var (_, shelf) = Aimed(new PropLook(13, Long, Chest, new(5, 2, 3), Quaternion.Identity, 1, 77));
        using var shelfLease = shelf;
        Assert.Contains(ShaperHint.Press("F", "Pick up " + Long), PropsPlacementTool.Hint(shelf)!);
    }

    [Fact]
    public void Holding_says_where_the_click_puts_it()
    {
        var (session, model) = Aimed(ChairLook());
        using var lease = model;
        model.PickUp(copy: false);
        var tool = new PropsPlacementTool(model, session, _ => true);
        Assert.Null(tool.Hints); // the clicks are the same as for every other tool: Shaper's own row says them
        Assert.Equal("Moving Wooden chair", tool.Name);
        Assert.Equal((HandKind.HeldObject, "Moving Wooden chair"), (tool.InHand!.Value.Kind, tool.InHand.Value.Name));
        model.PutBack();
        model.PickUp(copy: true);
        Assert.Equal(new[] { ShaperHint.Left("Preview here"), ShaperHint.Left("Keep copying", "Shift") }, tool.Hints);
        Assert.Equal(new[] { ShaperHint.Left("Place it"), ShaperHint.Left("Keep copying", "Shift"), ShaperHint.Right("Pick it up") },
            PropsPlacementTool.Hint(model, aim: HandAim.OnPreview));
        Assert.Equal(ShaperHint.Left("Move preview here"), PropsPlacementTool.Hint(model, aim: HandAim.Elsewhere)![0]);
    }

    [Fact]
    public void Place_more_loads_the_kind_and_size_and_the_click_asks_for_that_size()
    {
        var (session, model) = Aimed(ChairLook(size: 2));
        using var lease = model;
        Assert.Null(model.PlaceMore());
        Assert.Equal(PropsCatalogueTests.ChairId, model.Tool.Template!.Id);
        Assert.Equal(2f, model.Tool.Scale);
        Assert.Null(model.Held);
        model.Target(new(7, 2, 3), Vector3.UnitY);
        var drafts = new List<PanelDraft>();
        new PropsPlacementTool(model, session, d => { drafts.Add(d); return true; }).Primary(new(new(2, 4, 6), true, 0, false));
        var draft = Assert.Single(drafts);
        Assert.Equal("prop-place", draft.Operation);
        Assert.Equal(PropsCatalogueTests.ChairId.ToString("D"), draft.Parameters!["template"]);
        Assert.Equal("2", draft.Parameters["scale"]);
    }

    [Fact]
    public void Another_edit_tool_or_a_new_world_puts_the_held_object_back()
    {
        var (session, model) = Aimed(ChairLook());
        using var lease = model;
        model.PickUp(copy: false);
        string token = model.Held!.Token;
        model.Target(new(7, 2, 3), Vector3.UnitY);
        new PropsPlacementTool(model, session, _ => true).Primary(new(new(2, 4, 6), true, 0, false));
        session.Answer(9, "set", new ShaperArgs());
        Assert.Null(model.Held);
        Assert.Equal(("props-held", token), (session.Sent[^1].Op, session.Sent[^1].Args.GetString("drop")));

        model.SendWalls(new(4.8, 2.2, 3), 5);
        session.Answer((uint)session.Sent.Count, "props-walls", new ShaperArgs().Set(PropLook.Key, ChairLook().Encode()));
        model.PickUp(copy: false);
        model.ClearWorld();
        Assert.Null(model.Held);
        Assert.Null(model.Snapshot.Look);
    }

    [Fact]
    public void The_panel_applies_only_what_it_changed_so_a_pick_up_in_its_frame_stays()
    {
        var (_, model) = Aimed(ChairLook());
        using var lease = model;
        model.Tool = new(Yaw: 45, Distance: 9);
        var frame = model.Tool; // the Props tab's copy at the start of its frame
        Assert.Null(model.PickUp(copy: false)); // a key press on the client thread, mid-frame
        var edited = frame with { Distance = 12 }; // the tab's distance slider
        model.Edit(now => PropsClientModel.Merge(now, frame, edited));
        Assert.NotNull(model.Held);
        Assert.Equal(PropsCatalogueTests.ChairId, model.Tool.Template!.Id);
        Assert.Equal(0, model.Tool.Yaw);
        Assert.Equal(12, model.Tool.Distance);
    }

    [Fact]
    public void The_panel_merge_carries_every_setting()
    {
        var was = new PropsToolSettings();
        var edited = new PropsToolSettings(PropsCatalogueTests.Chair, 7, 1, 15, 30, 45, true, PropSnap.Free, true, true, true, 3, 2, true, true, true);
        var now = new PropsToolSettings(Chest, 8, 2, 16, 31, 46, false, PropSnap.Grid, false, false, false, 4, 3, false, false, false);
        Assert.Equal(edited, PropsClientModel.Merge(now, was, edited));
        Assert.Equal(now, PropsClientModel.Merge(now, was, was));
        // A setting added to PropsToolSettings later must be added to Merge too (this count fails until it is).
        Assert.Equal(16, typeof(PropsToolSettings).GetConstructors().Max(c => c.GetParameters().Length));
    }

    [Fact]
    public void A_walls_answer_without_a_look_clears_the_aimed_object()
    {
        var (session, model) = Aimed(ChairLook());
        using var lease = model;
        model.SendWalls(new(9, 2, 3), 6);
        session.Answer(2, "props-walls", new ShaperArgs());
        Assert.Null(model.Snapshot.Look);
    }
}
