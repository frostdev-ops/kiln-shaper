using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using Xunit;
using PropGeometry = KilnShaper.Props.PropGeometry;

namespace KilnShaper.Tests;

/// <summary>Shaper's invisible walls and floors at work: placed and resized on the server, listed and named, and in the tool's
/// hand.</summary>
public sealed class InvisiblePieceOpsTests
{
    private static InvisiblePiece P(int one, int other, bool water = false) => InvisiblePieces.Of(one, other, water)!;

    private static PropCatalogue Catalogue(Func<IReadOnlyList<string>>? blocked = null) => new(
        [PropsCatalogueTests.Chair, P(4, 3).Template, P(8, 3).Template, P(4, 3, water: true).Template,
            new(Guid.Parse("0a0a0a0a-0000-4000-8000-000000000001"), "Collider_OpenWorld_Blocking", "Blocking collider", InvisiblePieces.Category, 0)],
        blocked ?? (() => []));

    // ---------------------------------------------------------------- the server

    private static PropsFixture Fixture(out PlacedProp piece)
    {
        var f = new PropsFixture();
        f.Props.Catalogue = Catalogue();
        piece = new(new(10), P(4, 3).Id, P(4, 3).Name, new(1, 2, 3), Quaternion.CreateFromYawPitchRoll(.5f, 0, 0), Vector3.One, 0, TemplateKind.Prop,
            PropFlags.Placed);
        f.Props.Live[piece.Entity] = piece;
        return f;
    }

    private static ShaperArgs Held(double x, string? piece, int? quarter)
    {
        var args = PropsFixture.Position(x, 2, 3).Set("entity", 10).Set("held", "t1");
        if (piece is not null) args.Set("piece", piece);
        if (quarter is { } q) args.Set("quarter", q);
        return args;
    }

    private static async Task<OperationOutcome> Run(IShaperOperation op, OperationContext context)
    {
        op.Footprint(context, out var refusal);
        return refusal ?? await op.RunAsync(context);
    }

    private static void Same(Quaternion expected, Quaternion actual)
    {
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            Assert.True(Vector3.Distance(Vector3.Transform(axis, expected), Vector3.Transform(axis, actual)) < .001f, $"{expected} isn't {actual}");
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task A_held_piece_put_down_in_another_size_is_replaced_in_one_undo_step(bool movesInPlace, int quarter)
    {
        var f = Fixture(out var old);
        f.Props.MoveInPlaceAvailable = movesInPlace; // it can't keep the old object: that one has the old size
        var result = await Run(new MovePropsOperation(f.Props), f.Context("prop-move", Held(4, P(8, 3).Id.ToString("D"), quarter)));
        Assert.True(result.Ok, result.Text);
        Assert.Equal(P(8, 3).Id, Assert.Single(f.Props.PlacedTemplates));
        var placed = Assert.Single(f.Props.Placements);
        Assert.Equal(new WorldPosition(4, 2, 3), placed.Position);
        Same(PiecePlacing.Turned(old.Rotation, quarter), placed.Rotation);
        Assert.Equal(new[] { old.Entity }, f.Props.Removed);
        Assert.Empty(f.Props.MovedInPlace);
        Assert.Equal(1, f.World.Groups); // one undo brings the old one back, with its size and place
    }

    /// <summary>What stands in a world lets water through until its player turns the switch on: then the one that holds water takes its
    /// place, at the same size.</summary>
    [Fact]
    public async Task A_held_piece_that_shall_hold_water_is_replaced_by_one_that_does()
    {
        var f = Fixture(out var old);
        f.Props.MoveInPlaceAvailable = true;
        var result = await Run(new MovePropsOperation(f.Props), f.Context("prop-move", Held(4, P(4, 3, water: true).Id.ToString("D"), 0)));
        Assert.True(result.Ok, result.Text);
        Assert.Equal(P(4, 3, water: true).Id, Assert.Single(f.Props.PlacedTemplates));
        Same(old.Rotation, Assert.Single(f.Props.Placements).Rotation);
        Assert.Equal(new[] { old.Entity }, f.Props.Removed);
        Assert.Equal(1, f.World.Groups);
    }

    [Fact]
    public async Task A_copy_in_another_size_leaves_the_original()
    {
        var f = Fixture(out var old);
        var result = await Run(new DuplicatePropsOperation(f.Props), f.Context("prop-duplicate", Held(4, P(8, 3).Id.ToString("D"), 0)));
        Assert.True(result.Ok, result.Text);
        Assert.Equal(P(8, 3).Id, Assert.Single(f.Props.PlacedTemplates));
        Assert.Empty(f.Props.Removed);
        Assert.Equal(old, f.Props.Live[old.Entity]);
    }

    [Fact]
    public async Task A_piece_moved_with_its_own_size_stays_the_same_object_where_the_server_can()
    {
        var f = Fixture(out var old);
        f.Props.MoveInPlaceAvailable = true;
        var result = await Run(new MovePropsOperation(f.Props), f.Context("prop-move", Held(4, null, null)));
        Assert.True(result.Ok, result.Text);
        Assert.Equal(old.Entity, Assert.Single(f.Props.MovedInPlace).Entity);
        Assert.Empty(f.Props.Placements);
    }

    [Fact]
    public void Only_a_piece_becomes_another_size_and_only_into_a_piece()
    {
        var f = Fixture(out _);
        var bigger = P(8, 3).Id.ToString("D");
        string again = ShaperLocale.Get("props.hands.pick_again");
        void Refused(ShaperArgs args)
        {
            new MovePropsOperation(f.Props).Footprint(f.Context("prop-move", args), out var refusal);
            Assert.Contains(again, refusal!.Text);
        }
        Refused(Held(4, PropsCatalogueTests.ChairId.ToString("D"), 0));
        Refused(Held(4, Guid.NewGuid().ToString("D"), 0));
        Refused(Held(4, bigger, 2));
        Refused(Held(4, bigger, null).Set("quarter", "x"));
        Refused(Held(4, null, 1)); // a turn alone names no size
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        Refused(Held(4, bigger, 0)); // a chair in the hand never turns into a wall
        Assert.Equal(0, f.World.Groups);
    }

    /// <summary>A size this server leaves out, or the game had no room for: said as that, not as nothing chosen.</summary>
    [Fact]
    public void A_size_that_is_not_there_is_named_as_that()
    {
        var f = Fixture(out _);
        string none = ShaperLocale.Get("props.refusals.no_size"), size = P(32, 32).Id.ToString("D");
        new MovePropsOperation(f.Props).Footprint(f.Context("prop-move", Held(4, size, 0)), out var refusal);
        Assert.Contains(none, refusal!.Text);
        new PlacePropOperation(f.Props).Footprint(f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", size)), out refusal);
        Assert.Contains(none, refusal!.Text);
        // the size is there, but not one that holds water
        new PlacePropOperation(f.Props).Footprint(f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", P(8, 3, water: true).Id.ToString("D"))), out refusal);
        Assert.Contains(ShaperLocale.Get("props.refusals.no_size_water"), refusal!.Text);
        new PlacePropOperation(f.Props).Footprint(f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", "Prop_Nothing")), out refusal);
        Assert.Contains(ShaperLocale.Get("props.refusals.pick_prop"), refusal!.Text);
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        new MovePropsOperation(f.Props).Footprint(f.Context("prop-move", Held(4, size, 0)), out refusal);
        Assert.Contains(ShaperLocale.Get("props.hands.pick_again"), refusal!.Text); // a chair has no size to choose
    }

    [Fact]
    public async Task A_new_piece_gets_its_quarter_turn_and_no_other_kind_does()
    {
        var f = Fixture(out _);
        foreach (var template in new[] { P(8, 3).Name, "Prop_Chair" })
        {
            var result = await Run(new PlacePropOperation(f.Props),
                f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", template).Set("quarter", 1)));
            Assert.True(result.Ok, result.Text);
        }
        Same(PiecePlacing.Turned(Quaternion.Identity, 1), f.Props.Placements[0].Rotation);
        Same(Quaternion.Identity, f.Props.Placements[1].Rotation);
    }

    // ---------------------------------------------------------------- the list and the names

    [Fact]
    public void The_list_shows_two_pictures_for_all_the_sizes_and_words_find_them()
    {
        var list = Catalogue();
        string[] Names(string search, string? category = null, string language = "en") => list.Pictures(search, category, language).Select(t => t.Name).ToArray();
        string wall = InvisiblePieces.WallTile.Name, floor = InvisiblePieces.FloorTile.Name, games = "Collider_OpenWorld_Blocking";

        Assert.Equal([wall, floor, games], Names("", InvisiblePieces.Category));
        Assert.Equal(4, Names("").Length); // two pictures, the game's wall and the chair: no single size
        Assert.Equal(["Prop_Chair"], Names("", "Furniture"));
        foreach (string word in new[] { "floor", "roof", "Ceiling" }) Assert.Equal([floor], Names(word));
        Assert.Equal([wall, games], Names("wall"));
        Assert.Equal([wall, floor, games], Names("invisible"));
        Assert.Empty(Names("invisible wall 4"));
        Assert.Equal([floor], Names("지붕", language: "ko-kr"));
        Assert.NotNull(list.Resolve(P(8, 3).Name));
        Assert.NotNull(list.Resolve(P(8, 3).Id.ToString()));
        Assert.Contains(InvisiblePieces.Category, list.Categories);

        var none = Catalogue(() => [P(4, 3).Id.ToString(), P(8, 3).Id.ToString(), P(4, 3, water: true).Id.ToString()]);
        Assert.Equal([games], none.Pictures("", InvisiblePieces.Category, "en").Select(t => t.Name));
    }

    [Fact]
    public void The_two_pictures_are_drawn_and_not_the_same()
    {
        Assert.True(PanelArt.HasGlyph("piece.wall") && PanelArt.HasGlyph("piece.floor"));
        Assert.NotEqual(PanelArt.Glyph("piece.wall", 255, 251, 236), PanelArt.Glyph("piece.floor", 255, 251, 236));
    }

    [Fact]
    public void A_name_says_the_size_the_way_the_piece_stands_or_lies()
    {
        var piece = P(8, 3);
        string Named(Quaternion? turn) => PropNames.Shown(piece.Name, "?", turn, null);
        Assert.Equal("Invisible wall 8 × 3 m", Named(null));
        Assert.Equal("Invisible wall 8 × 3 m", Named(Quaternion.Identity));
        Assert.Equal("Invisible wall 3 × 8 m", Named(PiecePlacing.Turned(Quaternion.Identity, 1)));
        Assert.Equal("Invisible floor 8 × 3 m", Named(PropGeometry.Rotation(0, 90, 0, false)));
        piece = P(8, 3, water: true);
        Assert.Equal("Invisible wall 3 × 8 m, holds water", Named(PiecePlacing.Turned(Quaternion.Identity, 1)));
        Assert.Equal("Invisible floor 8 × 3 m, holds water", Named(PropGeometry.Rotation(0, 90, 0, false)));
        Assert.Equal("Invisible wall", PropNames.Of(InvisiblePieces.WallTile));
        Assert.Equal("Invisible floor", PropNames.Of(InvisiblePieces.FloorTile));
        Assert.Equal("Game's invisible wall 8 × 12 m", PropNames.Shown("Collider_OpenWorld_Blocking", "?", null, null));
        Assert.Equal("Game's invisible wall 32 × 12 m", PropNames.Shown("Collider_OpenWorld_Blocking_Wide", "?", null, null));
        Assert.Equal("Game's invisible block 2 m", PropNames.Shown("Collider_OpenWorld_Blocking_mini", "?", null, null));
        Assert.Equal("Wooden chair", PropNames.Of(PropsCatalogueTests.Chair));
        // under a picture the game's walls take fewer words; every other name is the same there
        Assert.Equal("Game's wall 32 × 12 m", PropNames.Tile(new(Guid.NewGuid(), "Collider_OpenWorld_Blocking_Wide", "?", "Invisible walls", 0)));
        Assert.Equal("Game's block 2 m", PropNames.Tile(new(Guid.NewGuid(), "Collider_OpenWorld_Blocking_mini", "?", "Invisible walls", 0)));
        Assert.Equal("Invisible floor", PropNames.Tile(InvisiblePieces.FloorTile));
    }

    [Fact]
    public void In_the_hand_the_name_has_the_sides_the_card_has_whichever_way_it_is_turned()
    {
        var tool = new PropsToolSettings(Template: InvisiblePieces.FloorTile, Yaw: 90, Pitch: 90) { Floor = new(8, 3) };
        Assert.Equal("Invisible floor 8 × 3 m", PropNames.InHand(tool, null));
        Assert.Equal("Invisible floor 8 × 3 m, holds water", PropNames.InHand(tool with { HoldsWater = true }, null));
        Assert.Equal("Invisible wall 4 × 3 m", PropNames.InHand(new(Template: InvisiblePieces.WallTile), null));
        Assert.Null(PropNames.InHand(new(Template: PropsCatalogueTests.Chair), null));
    }

    // ---------------------------------------------------------------- the tool

    private static PropsClientModel Model() => new(new PropsClientTests.Session(), action => action());

    private static (PropsClientTests.Session Session, PropsClientModel Model) Aimed(PropLook look)
    {
        var session = new PropsClientTests.Session();
        var model = new PropsClientModel(session, action => action());
        model.SendWalls(new(5, 2, 3), 5);
        session.Answer(1, "props-walls", new ShaperArgs().Set(PropLook.Key, look.Encode()));
        return (session, model);
    }

    private static PropLook Looked(InvisiblePiece piece, Quaternion turn) => new(10, "Invisible", piece.Template, new(5, 2, 3), turn, 1, 0);

    [Fact]
    public void A_picture_stands_the_wall_up_lays_the_floor_flat_and_gives_the_players_turn_back()
    {
        using var model = Model();
        model.Tool = new(Yaw: 45, Pitch: 10);
        model.ChoosePiece(InvisiblePieces.FloorTile);
        Assert.Equal((45d, 90d, 0d), (model.Tool.Yaw, model.Tool.Pitch, model.Tool.Roll));
        Assert.Equal(P(4, 4).Id, model.Tool.Actual!.Id);
        model.ChoosePiece(InvisiblePieces.WallTile);
        Assert.Equal((45d, 0d, 0d), (model.Tool.Yaw, model.Tool.Pitch, model.Tool.Roll));
        Assert.Equal(P(4, 3).Id, model.Tool.Actual!.Id);
        model.Edit(t => t with { Template = PropsCatalogueTests.Chair });
        Assert.Equal((45d, 10d, 0d), (model.Tool.Yaw, model.Tool.Pitch, model.Tool.Roll));
    }

    [Fact]
    public void Turning_freely_stays_on_when_a_picture_is_chosen()
    {
        using var model = Model();
        model.Tool = new(Yaw: 45, FreeRotation: true);
        model.ChoosePiece(InvisiblePieces.WallTile);
        Assert.True(model.Tool.FreeRotation);
        model.ChoosePiece(InvisiblePieces.FloorTile);
        Assert.True(model.Tool.FreeRotation);
        model.Tool = new(Yaw: 45);
        model.ChoosePiece(InvisiblePieces.WallTile);
        Assert.False(model.Tool.FreeRotation);
    }

    [Fact]
    public void Walls_and_floors_keep_their_own_last_sizes()
    {
        using var model = Model();
        model.ChoosePiece(InvisiblePieces.WallTile);
        model.Edit(t => t.Sized(new(12, 24)));
        model.ChoosePiece(InvisiblePieces.FloorTile);
        Assert.Equal(new PieceSides(4, 4), model.Tool.Sides);
        model.Edit(t => t.Sized(new(6, 8)));
        model.ChoosePiece(InvisiblePieces.WallTile);
        Assert.Equal(new PieceSides(12, 24), model.Tool.Sides);
        Assert.Equal(1, model.Tool.Quarter); // the height is the longer side
        Assert.Equal(P(24, 12).Id, model.Tool.Actual!.Id);
    }

    [Fact]
    public void A_picked_up_piece_asks_for_another_size_only_when_one_was_set_and_put_back_forgets_it()
    {
        var (_, model) = Aimed(Looked(P(4, 3), Quaternion.Identity));
        using var lease = model;
        model.Tool = new(Template: PropsCatalogueTests.Chair);
        Assert.Null(model.PickUp(copy: false));
        Assert.Equal(InvisiblePieces.WallTile.Id, model.Tool.Template!.Id);
        Assert.Equal(new PieceSides(4, 3), model.Tool.Wall);
        Assert.False(model.HeldDraft(new(1, 2, 3), false, false)!.Parameters!.ContainsKey("piece"));

        model.Edit(t => t with { Wall = new(3, 8) });
        var bigger = model.HeldDraft(new(1, 2, 3), false, false)!.Parameters!;
        Assert.Equal(P(8, 3).Id.ToString("D"), bigger["piece"]);
        Assert.Equal("1", bigger["quarter"]);

        Assert.True(model.PutBack());
        Assert.Equal(PropsCatalogueTests.ChairId, model.Tool.Template!.Id);
        Assert.Equal(new PieceSides(4, 3), model.Tool.Wall);
    }

    [Fact]
    public void A_size_set_on_a_piece_that_is_put_down_stays_the_last_one()
    {
        var (session, model) = Aimed(Looked(P(4, 3), Quaternion.Identity));
        using var lease = model;
        model.PickUp(copy: false);
        model.Edit(t => t with { Wall = new(8, 3) });
        var draft = model.HeldDraft(new(1, 2, 3), false, false)!;
        session.Answer(2, "prop-move", new ShaperArgs().Set("kind", "prop-held").Set("held", draft.Parameters!["held"]));
        Assert.Null(model.Held);
        Assert.Equal(new PieceSides(8, 3), model.Tool.Wall);
    }

    [Fact]
    public void Whether_it_holds_water_is_one_switch_for_walls_and_floors_and_part_of_what_is_placed()
    {
        using var model = Model();
        model.ChoosePiece(InvisiblePieces.WallTile);
        Assert.Equal(P(4, 3).Id, model.Tool.Actual!.Id); // off until the player turns it on
        var was = model.Tool;
        model.Edit(now => PropsClientModel.Merge(now, was, was with { HoldsWater = true }));
        Assert.Equal(P(4, 3, water: true).Id, model.Tool.Actual!.Id);
        model.ChoosePiece(InvisiblePieces.FloorTile);
        Assert.Equal(P(4, 4, water: true).Id, model.Tool.Actual!.Id);
        model.Edit(t => t with { Template = PropsCatalogueTests.Chair });
        Assert.Equal(PropsCatalogueTests.ChairId, model.Tool.Actual!.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_picked_up_piece_brings_its_switch_and_turning_it_asks_for_the_other_one(bool water)
    {
        var (session, model) = Aimed(Looked(P(8, 3, water), Quaternion.Identity));
        using var lease = model;
        model.Tool = new() { HoldsWater = !water };
        model.PickUp(copy: false);
        Assert.Equal(water, model.Tool.HoldsWater);
        Assert.False(model.HeldDraft(new(1, 2, 3), false, false)!.Parameters!.ContainsKey("piece")); // as it stands
        model.PutBack();
        Assert.Equal(!water, model.Tool.HoldsWater); // the player's own again

        model.Tool = new() { HoldsWater = water, Wall = new(2, 2) };
        model.PickUp(copy: false);
        model.Edit(t => t with { HoldsWater = !water });
        var draft = model.HeldDraft(new(1, 2, 3), false, false)!;
        Assert.Equal((P(8, 3, !water).Id.ToString("D"), "0"), (draft.Parameters!["piece"], draft.Parameters["quarter"]));
        session.Answer(2, "prop-move", new ShaperArgs().Set("kind", "prop-held").Set("held", draft.Parameters["held"]));
        // what the player turned stays, the size they never touched doesn't
        Assert.Equal((!water, new PieceSides(2, 2)), (model.Tool.HoldsWater, model.Tool.Wall));
    }

    /// <summary>The same piece stood on its other side is another size to the player.</summary>
    [Fact]
    public void Sides_swapped_on_a_piece_that_is_put_down_stay_the_last_ones()
    {
        var (session, model) = Aimed(Looked(P(6, 2), Quaternion.Identity));
        using var lease = model;
        model.PickUp(copy: false);
        model.Edit(t => t with { Wall = new(2, 6) });
        var draft = model.HeldDraft(new(1, 2, 3), false, false)!;
        Assert.Equal((P(6, 2).Id.ToString("D"), "1"), (draft.Parameters!["piece"], draft.Parameters["quarter"]));
        session.Answer(2, "prop-move", new ShaperArgs().Set("kind", "prop-held").Set("held", draft.Parameters["held"]));
        Assert.Null(model.Held);
        Assert.Equal(new PieceSides(2, 6), model.Tool.Wall);
    }

    [Fact]
    public void Place_more_takes_the_pieces_size_and_turn()
    {
        var turn = PiecePlacing.Turned(PropGeometry.Rotation(0, 90, 0, false), 1); // a floor, its long side along Z
        var (_, model) = Aimed(Looked(P(8, 3), turn));
        using var lease = model;
        Assert.Null(model.PlaceMore());
        Assert.Equal(InvisiblePieces.FloorTile.Id, model.Tool.Template!.Id);
        Assert.Equal(new PieceSides(3, 8), model.Tool.Floor);
        Assert.Equal(P(8, 3).Id, model.Tool.Actual!.Id);
        Same(turn, PiecePlacing.Turn(model.Tool, null));
        Assert.False(model.Tool.HoldsWater);

        (_, var other) = Aimed(Looked(P(8, 3, water: true), turn));
        using var second = other;
        Assert.Null(other.PlaceMore());
        Assert.Equal(P(8, 3, water: true).Id, other.Tool.Actual!.Id);
    }

    [Fact]
    public void Shift_and_the_wheel_step_the_sides_of_a_piece_and_nothing_else()
    {
        using var model = Model();
        var tool = new PropsPlacementTool(model, new PropsClientTests.Session(), _ => true);
        model.ChoosePiece(InvisiblePieces.WallTile);
        Assert.True(tool.TryWheel(1, KeyMods.Shift, false));
        Assert.Equal(new PieceSides(6, 3), model.Tool.Wall);
        Assert.True(tool.TryWheel(-1, KeyMods.Shift, true));
        Assert.Equal(new PieceSides(6, 2), model.Tool.Wall);
        Assert.Equal(0, model.Tool.Height);
        Assert.True(tool.TryWheel(99, KeyMods.Shift, false));
        Assert.Equal(32, model.Tool.Wall.Width);
        Assert.True(tool.TryWheel(1, 0, true)); // the height key alone still lifts
        Assert.Equal(.5, model.Tool.Height);
        Assert.Equal(new PieceSides(32, 2), model.Tool.Wall);

        model.Tool = new(Template: PropsCatalogueTests.Chair);
        var before = model.Tool;
        Assert.True(tool.TryWheel(1, KeyMods.Shift, false));
        Assert.Equal(before, model.Tool);
    }

    /// <summary>With the free hammer the game's own piece is what is placed: no size of the picture chosen before.</summary>
    [Fact]
    public void The_free_hammer_has_no_sizes_and_aims_as_before()
    {
        using var model = Model();
        var tool = new PropsPlacementTool(model, new PropsClientTests.Session(), _ => true);
        model.ChoosePiece(InvisiblePieces.WallTile);
        model.Edit(t => t with { FreeHammer = true });
        var sides = model.Tool.Wall;
        tool.TryWheel(1, KeyMods.Shift, false);
        Assert.Equal(sides, model.Tool.Wall);
        Assert.DoesNotContain(ShaperLocale.Get("props.hints.width"), (PropsPlacementTool.Hint(model) ?? []).Select(h => h.Label));
        var at = new WorldPosition(3.25, 51.125, 8.75);
        Assert.Equal(at, PropsClientRuntime.Pointed(new(Template: InvisiblePieces.WallTile, FreeHammer: true), default, .5, at, false, Vector3.UnitY));
    }

    [Fact]
    public void The_hint_row_says_how_to_size_a_piece_and_only_a_piece()
    {
        using var model = Model();
        model.ChoosePiece(InvisiblePieces.WallTile);
        string[] Labels() => PropsPlacementTool.Hint(model)?.Select(h => h.Label).ToArray() ?? [];
        Assert.Contains(ShaperLocale.Get("props.hints.width"), Labels());
        Assert.Contains(ShaperLocale.Get("props.hints.height"), Labels());
        model.ChoosePiece(InvisiblePieces.FloorTile);
        Assert.Contains(ShaperLocale.Get("props.hints.length"), Labels());
        model.Tool = new(Template: PropsCatalogueTests.Chair);
        Assert.DoesNotContain(ShaperLocale.Get("props.hints.width"), Labels());
    }

    /// <summary>Which way a surface faces moves a piece off it; every other prop goes where it always went.</summary>
    [Fact]
    public void Other_props_go_where_they_went_before_whatever_the_surface_faces()
    {
        var at = new WorldPosition(3.25, 51.125, 8.75);
        var chair = new PropsToolSettings(Template: PropsCatalogueTests.Chair, Height: 1);
        Assert.Equal(new WorldPosition(3.25, 52.125, 8.75), PropsClientRuntime.Pointed(chair, default, .5, at, false, Vector3.UnitX));
        var wall = new PropsToolSettings(Template: InvisiblePieces.WallTile, Height: 1);
        Assert.NotEqual(PropsClientRuntime.Pointed(chair, default, .5, at, false, Vector3.UnitX), PropsClientRuntime.Pointed(wall, default, .5, at, false, Vector3.UnitX));
    }
}
