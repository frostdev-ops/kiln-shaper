using System.Numerics;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>1.5.1 (player report 12-11): a copy of a Shroud Elixir Well's entry tower brought the pillars and the spiked log
/// but not the crescent crown on top, and said nothing. The crown is the game's <c>Elixir_Well_Prop</c>, a plain model
/// entity whose name is on none of the world's object families (so the copy skipped it as world logic), standing on a
/// point 43 m below the crown. And the answers that say so stay up long enough to read, and go to chat.</summary>
public sealed class LandmarkCopyTests
{
    private static readonly Guid CrownId = new("7b1dde1c-97b3-4cf0-86e1-1d8da046a564");
    private static readonly Guid StatueId = new("00000000-0000-4000-8000-000000000042");

    private static PropCatalogue Catalogue()
    {
        var templates = new[]
        {
            new TemplateInfo(CrownId, "Elixir_Well_Prop", "", TemplateKind.Other, false, true, false),
            new TemplateInfo(StatueId, "Desert_Deco_Statue_01_a", "", TemplateKind.Other, false, true, false),
        };
        return new PropCatalogue([PropsCatalogueTests.Chair], () => [])
        {
            AreaTemplates = PropCatalogue.AreaTemplatesOf(templates, new HashSet<Guid>(), _ => "Prop").ToArray(),
        };
    }

    private static PlacedProp Piece(uint id, Guid template, string name, WorldPosition at) =>
        new(new EntityId(id), template, name, at, Quaternion.Identity, Vector3.One, 0, TemplateKind.Other, PropFlags.Saved);

    private static (ClipboardFixture F, PropsBackendFake Props) Fixture()
    {
        var props = new PropsBackendFake { Catalogue = Catalogue() };
        var f = new ClipboardFixture();
        foreach (var op in new ClipboardOperation[] { new CopyOperation(props), new PasteOperation(props) })
            f.Services.Registry.Register(op);
        return (f, props);
    }

    [Theory]
    [InlineData("Elixir_Well_Prop", "Prop", true)]
    [InlineData("Ancients_Deco_Statue_01_a", "Prop", true)]
    [InlineData("Desert_Deco_Statue_03_b", "Prop", true)]
    [InlineData("Underworld_Deco_Statue_02", "Prop", true)]
    [InlineData("Ancients_Lore_Monolith_01_a", "Prop", true)]
    [InlineData("Animated_Watermill_03_AbsolutelyHuge", "Prop", true)]
    [InlineData("Animated_Plattform_4m_round", "Switch", false)]
    [InlineData("LoreText_ancientLands_Ancients_Ministory_02_elixirCultivation_01", "Prop", false)]
    [InlineData("Teleport_Platform_SavePoint_Gameplay", "Teleporter", false)]
    public void The_games_landmark_pieces_are_world_objects(string name, string family, bool taken)
    {
        var t = new TemplateInfo(Guid.NewGuid(), name, "", TemplateKind.Other, false, true, false);
        Assert.Equal(taken, PropCatalogue.AreaTemplatesOf([t], new HashSet<Guid>(), _ => family).Any());
    }

    [Fact]
    public async Task A_crown_whose_point_is_in_the_area_is_copied()
    {
        var (f, props) = Fixture();
        await f.Select(0, 0, 0, 9, 9, 9);
        props.Live[new(40)] = Piece(40, CrownId, "Elixir_Well_Prop", new(2.5, 1, 2.5));
        var result = await f.Run("copy");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("and 1 objects", result.Text);
        Assert.DoesNotContain("large game piece", result.Text);
        Assert.True((await f.Run("paste", "at=40,0,0")).Ok);
        Assert.Equal(CrownId, Assert.Single(props.PlacedTemplates));
    }

    [Fact]
    public async Task A_crown_reaching_into_the_area_from_far_below_is_left_out_in_words()
    {
        var (f, props) = Fixture();
        await f.Select(0, 0, 0, 9, 9, 9);   // 5 m cube at the tower's top
        props.Live[new(40)] = Piece(40, CrownId, "Elixir_Well_Prop", new(2.5, -40, 2.5));     // its crown spans 3.4..21.8 m
        props.Live[new(41)] = Piece(41, StatueId, "Desert_Deco_Statue_01_a", new(60, -10, 60)); // far beside: not in the area
        props.Live[new(42)] = Piece(42, CrownId, "Elixir_Well_Prop", new(2.5, -80, 2.5));     // its crown ends under the area
        props.Geometry = [new(props.Live[new(40)], new WorldAabb(new(1, 3.4, 1), new(4, 21.8, 4)), true, "")];
        var result = await f.Run("copy");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("and 0 objects", result.Text);
        Assert.Contains("1 large game piece was left out", result.Text);
        Assert.Equal(new WorldAabb(new(0, 0, 0), new(5, 5, 5)), Assert.Single(props.OverlapQueries));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_piece_of_any_name_can_reach_in_by_its_real_extents_but_never_moves_inside(bool collider)
    {
        var (f, props) = Fixture();
        await f.Select(0, 0, 0, 9, 9, 9);
        var outside = Piece(44, PropsCatalogueTests.Chair.Id, "Prop_Chair", new(103, 1, 2.5));
        var inside = Piece(45, CrownId, "Elixir_Well_Prop", new(1, 1, 1));
        props.Live[outside.Entity] = outside;
        props.Live[inside.Entity] = inside;
        var extent = new WorldAabb(new(4.9, 1, 2), new(104, 2, 3));
        props.Geometry = [
            collider ? new Kiln.PropGeometry(outside, null, null, "") { Collider = extent, ColliderKnown = true }
                     : new Kiln.PropGeometry(outside, extent, true, ""),
            new(inside, new WorldAabb(new(0, 0, 0), new(2, 2, 2)), true, "")];
        var result = await f.Run("copy");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("1 large game piece was left out", result.Text);
        Assert.True((await f.Run("paste", "at=40,0,0")).Ok);
        Assert.Equal(CrownId, Assert.Single(props.PlacedTemplates));
        Assert.Empty(props.Removed);
    }

    [Fact]
    public async Task Unknown_bounds_do_not_invent_a_warning_from_the_template_name()
    {
        var (f, props) = Fixture();
        await f.Select(0, 0, 0, 9, 9, 9);
        var crown = Piece(40, CrownId, "Elixir_Well_Prop", new(2.5, -40, 2.5));
        props.Live[crown.Entity] = crown;
        props.Geometry = [new(crown, null, null, "Model unavailable")];
        var result = await f.Run("copy");
        Assert.True(result.Ok, result.Text);
        Assert.DoesNotContain("large game piece", result.Text);
    }

    [Fact]
    public void A_round_area_is_reached_only_where_it_has_selected_cells()
    {
        CoreSelection.Register();
        var world = new KilnShaper.Tests.Fakes.FakeWorld();
        var box = new CellBox(0, 0, 0, 10, 10, 10);
        var cuboid = SelectionFactory.TryCreate(new SelectionWire(SelectionShape.Cuboid, box, 1, []), out var why)!;
        var sphere = SelectionFactory.TryCreate(new SelectionWire(SelectionShape.Ellipsoid, box, 1, []), out why)!;
        var corner = new WorldAabb(new(4.9, 4.9, 4.9), new(6, 6, 6));
        Assert.True(SelectionOverlap.ReachesInto(corner, cuboid, world));
        Assert.False(SelectionOverlap.ReachesInto(corner, sphere, world));
        Assert.True(SelectionOverlap.ReachesInto(new(new(2, 2, 2), new(3, 3, 3)), sphere, world));
        Assert.False(SelectionOverlap.ReachesInto(new(new(5, 2, 2), new(9, 3, 3)), cuboid, world));
        Assert.False(SelectionOverlap.ReachesInto(new(new(-5, 2, 2), new(0, 3, 3)), cuboid, world));
        Assert.True(SelectionOverlap.ReachesInto(new(new(-1e21, 2, 2), new(1e21, 3, 3)), sphere, world));
        Assert.False(SelectionOverlap.ReachesInto(new(new(double.NaN, 2, 2), new(1, 3, 3)), sphere, world));
        // Flat (zero-thickness) model bounds strictly inside the area still reach in, while face-touching and inverted boxes do not.
        Assert.True(SelectionOverlap.ReachesInto(new(new(2, 2.5, 2), new(3, 2.5, 3)), cuboid, world));
        Assert.True(SelectionOverlap.ReachesInto(new(new(2, 2.5, 2), new(3, 2.5, 3)), sphere, world));
        Assert.False(SelectionOverlap.ReachesInto(new(new(2, 5, 2), new(3, 5, 3)), cuboid, world));
        Assert.False(SelectionOverlap.ReachesInto(new(new(2, 0, 2), new(3, 0, 3)), cuboid, world));
        Assert.True(SelectionOverlap.ReachesInto(new(new(4.9, 4.9, 4.9), new(5.5, 4.9, 5.5)), cuboid, world));
        Assert.False(SelectionOverlap.ReachesInto(new(new(4.9, 4.9, 4.9), new(5.5, 4.9, 5.5)), sphere, world));
        Assert.False(SelectionOverlap.ReachesInto(new(new(3, 2, 2), new(2, 3, 3)), cuboid, world));
    }

    [Fact]
    public void Messages_stay_up_long_enough_to_read()
    {
        string longer = "Copied 4,096 cells and 3 objects. 1 large game piece was left out: it reaches into the area, but the point it stands on is outside it (often far below). Make the area reach down to that point to copy it.";
        Assert.Equal(ShaperToastSlot.MostMs, ShaperToastSlot.ShowMsFor(new string('a', 2000)));
        Assert.Equal(ShaperToastSlot.ShowMs, ShaperToastSlot.ShowMsFor("Preview dropped"));
        Assert.InRange(ShaperToastSlot.ShowMsFor(longer), 10_000, 15_000);
        var slot = new ShaperToastSlot();
        slot.Show(longer, 0);
        Assert.NotNull(slot.At(ShaperToastSlot.ShowMs + 1000));
    }

    [Fact]
    public void Only_a_long_answer_of_several_sentences_to_an_edit_or_copy_also_goes_to_chat()
    {
        string notes = "Copied 4,096 cells and 3 objects. 1 large game piece was left out: it reaches into the area, but the point it stands on is outside it.";
        ShaperRequest Request(string op, RequestFlags flags = RequestFlags.None) => new(1, op, null, ShaperArgs.Empty, flags);
        Assert.True(ShaperServer.AlsoToChat(Request("copy"), OperationTraits.Read, OperationOutcome.Done(notes)));
        Assert.True(ShaperServer.AlsoToChat(Request("cut"), OperationTraits.Edits, OperationOutcome.Refused(RefusalCode.Protected, notes)));
        Assert.False(ShaperServer.AlsoToChat(Request("copy", RequestFlags.Preview), OperationTraits.Read, OperationOutcome.Done(notes)));
        Assert.False(ShaperServer.AlsoToChat(Request("brush"), OperationTraits.Edits | OperationTraits.Brush, OperationOutcome.Done(notes)));
        Assert.False(ShaperServer.AlsoToChat(Request("help"), OperationTraits.Read, OperationOutcome.Done(notes)));
        Assert.False(ShaperServer.AlsoToChat(Request("copy"), OperationTraits.Read, OperationOutcome.Done("Copied 4,096 cells and 3 objects.")));
    }

    [Fact]
    public void Answers_in_chat_are_a_short_burst_then_one_every_few_seconds_per_player()
    {
        var a = new PlayerShaperState(new EntityId(1));
        var b = new PlayerShaperState(new EntityId(2));
        for (int i = 0; i < ShaperServer.ChatEchoBurst; i++) Assert.True(ShaperServer.TakeChatEcho(a, 1_000 + i));
        Assert.False(ShaperServer.TakeChatEcho(a, 1_100));
        Assert.False(ShaperServer.TakeChatEcho(a, 4_000));
        Assert.True(ShaperServer.TakeChatEcho(b, 1_100));                       // another player has their own
        Assert.True(ShaperServer.TakeChatEcho(a, 1_000 + (long)(ShaperServer.ChatEchoSeconds * 1000) + 100));
        Assert.False(ShaperServer.TakeChatEcho(a, 1_000 + (long)(ShaperServer.ChatEchoSeconds * 1000) + 200));
    }
}
