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
        var result = await f.Run("copy");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("and 0 objects", result.Text);
        Assert.Contains("1 large game piece was left out", result.Text);
    }

    [Fact]
    public void Reach_looks_deep_enough_below_the_area()
    {
        var box = LandmarkReach.SearchBox(new CellBox(10, 100, 10, 4, 4, 4), 0.5);
        Assert.True(box.Y <= 100 - 61.8 / 0.5);
        Assert.Equal(104, box.Y + box.SizeY);
        Assert.True(box.X <= 10 - 11.9 / 0.5);
        Assert.Null(LandmarkReach.Of("Prop_Chair"));
    }

    [Fact]
    public void A_round_area_is_reached_only_where_it_has_selected_cells()
    {
        CoreSelection.Register();
        var world = new KilnShaper.Tests.Fakes.FakeWorld();
        var box = new CellBox(0, 0, 0, 10, 10, 10);   // 5 m
        var cuboid = SelectionFactory.TryCreate(new SelectionWire(SelectionShape.Cuboid, box, 1, []), out var why)!;
        var sphere = SelectionFactory.TryCreate(new SelectionWire(SelectionShape.Ellipsoid, box, 1, []), out why)!;
        // The crown's sideways reach (11.9 m) just touches the far corner of the box, which a sphere leaves out.
        var corner = Piece(1, CrownId, "Elixir_Well_Prop", new(16.8, -40, 16.8));
        Assert.True(LandmarkReach.ReachesInto(corner, cuboid, world));
        Assert.False(LandmarkReach.ReachesInto(corner, sphere, world));
        var middle = Piece(2, CrownId, "Elixir_Well_Prop", new(2.5, -40, 2.5));
        Assert.True(LandmarkReach.ReachesInto(middle, sphere, world));
    }

    [Fact]
    public void Messages_stay_up_long_enough_to_read()
    {
        Assert.Equal(4, ShaperUiMotion.ReadSeconds("Copied 12 cells and 1 objects."));
        string longer = "Copied 4,096 cells and 3 objects. 1 large game piece was left out: it reaches into the area, but the point it stands on is outside it (often far below). Select down to that point to copy it.";
        Assert.InRange(ShaperUiMotion.ReadSeconds(longer), 12, 15);
        Assert.Equal(15, ShaperUiMotion.ReadSeconds(new string('a', 2000)));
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
