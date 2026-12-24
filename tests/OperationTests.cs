using System.Numerics;
using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class OperationTests
{
    private static readonly EntityId Ada = new(3), Root = new(5);
    private readonly FakeWorld world = new();
    private readonly FakeGuard guard = new();
    private readonly FakePermissions perms = new();
    private readonly FakeLocator locator = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipe;
    private readonly ShaperServices services;

    public OperationTests()
    {
        services = new ShaperServices(world, guard, locator, () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        registry.RegisterStub("teststub", "Test action", ShaperTabs.Clipboard, "teststub");
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        perms.Grant(Ada, ShaperNodes.Use);
        perms.Grant(Root, ShaperNodes.Admin);
    }

    private OperationOutcome Sh(EntityId who, params string[] words) => Sh(who, 0, words);

    private OperationOutcome Sh(EntityId who, ulong steam, params string[] words)
    {
        var p = ShaperCommandLine.Parse(words, null, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(who, "p", steam, true), new ShaperRequest(1, p.Op, null, p.Args, p.Flags)).GetAwaiter().GetResult();
    }

    private CellBox? Box(EntityId who) => pipe.StateOf(who).Selection?.Bounds;

    [Fact]
    public void Discovery_finds_the_built_in_operations()
    {
        foreach (var id in new[] { "pos1", "pos2", "sel", "expand", "contract", "shift", "undo", "redo", "history", "wand", "help", "kept", "release" })
        {
            Assert.True(registry.TryGet(id, out _), id);
            Assert.False(registry.IsStub(id), id);
        }
        foreach (var id in new[] { "set", "replace", "walls", "outline", "floor", "ceiling", "hollow", "overlay", "excavate", "smooth",
                     "flatten", "raise", "lower", "tapestry", "masonry" })
            Assert.False(registry.IsStub(id), id);
        Assert.False(registry.IsStub("copy"));
        Assert.True(registry.IsStub("teststub"));
    }

    [Fact]
    public void Two_corners_make_a_box_selection()
    {
        var r1 = Sh(Ada, "pos1", "1", "2", "3");
        Assert.True(r1.Ok, r1.Text);
        Assert.Null(Box(Ada));
        var r2 = Sh(Ada, "pos2", "pos=4,2,0");
        Assert.True(r2.Ok, r2.Text);
        Assert.Equal(new CellBox(1, 2, 0, 4, 1, 4), Box(Ada));
        Assert.Contains("4 × 1 × 4 cells (2 × 0.5 × 2 m), 16 cells", r2.Text);
    }

    [Fact]
    public void A_corner_without_coordinates_is_where_the_player_stands()
    {
        locator.Positions[Ada.Value] = new WorldPosition(10.2, 5.0, -0.1);
        Assert.True(Sh(Ada, "pos1").Ok);
        Assert.Equal(new CellPos(20, 10, -1), pipe.StateOf(Ada).Pos1);
        Assert.Equal(RefusalCode.BadArguments, Sh(Root, "pos1").Code); // nowhere to stand
        Assert.Equal(RefusalCode.BadArguments, Sh(Ada, "pos1", "1", "x", "3").Code);
    }

    [Fact]
    public void Expand_contract_and_shift_by_named_direction()
    {
        Sh(Ada, "pos1", "0", "0", "0");
        Sh(Ada, "pos2", "3", "3", "3");
        Assert.True(Sh(Ada, "expand", "2", "up").Ok);
        Assert.Equal(new CellBox(0, 0, 0, 4, 6, 4), Box(Ada));
        Assert.True(Sh(Ada, "contract", "1", "all").Ok);
        Assert.Equal(new CellBox(1, 1, 1, 2, 4, 2), Box(Ada));
        Assert.True(Sh(Ada, "shift", "5", "north").Ok);
        Assert.Equal(new CellBox(1, 1, 6, 2, 4, 2), Box(Ada));
        var r = Sh(Ada, "shift", "-5", "north");
        Assert.Contains("5 cells south", r.Text);
        Assert.Equal(new CellBox(1, 1, 1, 2, 4, 2), Box(Ada));
        Assert.Equal(RefusalCode.BadArguments, Sh(Ada, "shift", "1", "all").Code);
        Assert.Equal(RefusalCode.BadArguments, Sh(Ada, "expand", "1", "sideways").Code);
    }

    [Fact]
    public async Task Typed_answers_say_where_the_area_starts_as_paste_takes_it()
    {
        Sh(Ada, "pos1", "103", "7", "-3");
        Sh(Ada, "pos2", "100", "4", "0");
        Assert.EndsWith(" Its lowest corner, for //paste: at=100,4,-3", Sh(Ada, "sel").Text);
        Assert.EndsWith(" Its lowest corner, for //paste: at=200,4,-3", Sh(Ada, "shift", "100", "east").Text);
        Assert.EndsWith(" Its lowest corner, for //paste: at=200,2,-3", Sh(Ada, "expand", "2", "down").Text);
        Assert.EndsWith(" Its lowest corner, for //paste: at=201,3,-2", Sh(Ada, "contract", "1", "all").Text);
        Assert.True(ShaperArgs.TryParseCell("201,3,-2", out var spot));
        Assert.Equal(Box(Ada)!.Value.Min, spot);
        // a card's or the wheel's answer stays short
        var clicked = await pipe.Submit(new ShaperCaller(Ada, "p"), new ShaperRequest(2, "shift", null, new ShaperArgs().Set("cells", 1).Set("face", "east"), RequestFlags.None));
        Assert.True(clicked.Ok, clicked.Text);
        Assert.DoesNotContain("at=", clicked.Text);
        var shown = await pipe.Submit(new ShaperCaller(Ada, "p"), new ShaperRequest(3, "sel", null, new ShaperArgs(), RequestFlags.None));
        Assert.StartsWith("Marked: box", shown.Text);
        Assert.DoesNotContain("at=", shown.Text);
        Sh(Ada, "sel", "clear");
        Assert.DoesNotContain("at=", Sh(Ada, "sel").Text);
    }

    [Theory]
    [InlineData("box")]
    [InlineData("ellipsoid")] // too big to count at once: its answer ends with the edge of the world
    public void An_area_past_the_edge_of_the_world_names_no_spot_to_paste_at(string shape)
    {
        KilnShaper.Adapters.CoreSelection.Register();
        world.Extent = new CellBox(0, 0, 0, 1000, 1000, 1000);
        Sh(Ada, "sel", shape);
        Sh(Ada, "pos1", "800", "0", "0");
        Sh(Ada, "pos2", "899", "99", "99");
        Assert.EndsWith(" at=900,0,0", Sh(Ada, "shift", "100", "east").Text);
        var past = Sh(Ada, "shift", "1", "east");
        Assert.True(past.Ok, past.Text);
        Assert.Equal(901, Box(Ada)!.Value.X);
        Assert.DoesNotContain("at=", past.Text);
        Assert.DoesNotContain("at=", Sh(Ada, "sel").Text);
        Assert.EndsWith(" at=900,0,0", Sh(Ada, "shift", "1", "west").Text);
    }

    [Fact]
    public void Without_a_direction_the_selection_follows_where_the_player_looks()
    {
        Sh(Ada, "pos1", "0", "0", "0");
        Sh(Ada, "pos2", "1", "1", "1");
        Assert.Equal(RefusalCode.BadArguments, Sh(Ada, "expand", "3").Code);
        locator.Aims[Ada.Value] = Vector3.Normalize(new Vector3(-1, 0.2f, 0.1f));
        Assert.True(Sh(Ada, "expand", "3").Ok);
        Assert.Equal(new CellBox(-3, 0, 0, 5, 2, 2), Box(Ada));
    }

    [Fact]
    public void Contract_never_passes_the_opposite_face()
    {
        Sh(Ada, "pos1", "0", "0", "0");
        Sh(Ada, "pos2", "3", "0", "0");
        Assert.True(Sh(Ada, "contract", "50", "east").Ok);
        Assert.Equal(new CellBox(0, 0, 0, 1, 1, 1), Box(Ada));
    }

    [Fact]
    public void Resizing_needs_a_selection()
    {
        Assert.Equal(RefusalCode.NoSelection, Sh(Ada, "expand", "1", "up").Code);
    }

    [Fact]
    public void Sel_clears_shows_and_changes_shape()
    {
        Adapters.CoreSelection.Register();
        Assert.Equal("Nothing is marked.", Sh(Ada, "sel").Text);
        Sh(Ada, "pos1", "0", "0", "0");
        Sh(Ada, "pos2", "4", "4", "4");
        Assert.True(Sh(Ada, "sel", "sphere").Ok);
        Assert.Equal(SelectionShape.Ellipsoid, pipe.StateOf(Ada).Selection!.Shape);
        Assert.True(pipe.StateOf(Ada).Selection!.CellCount < 125);
        Assert.True(Sh(Ada, "sel", "cylinder").Ok);
        Assert.Equal(SelectionShape.Cylinder, pipe.StateOf(Ada).Selection!.Shape);
        // an outline is drawn point by point: picking it keeps the held area until the first point
        Assert.True(Sh(Ada, "sel", "outline").Ok);
        Assert.Equal(KilnShaper.Selections.AreaForm.Outline, pipe.StateOf(Ada).Area);
        Assert.Equal(SelectionShape.Cylinder, pipe.StateOf(Ada).Selection!.Shape);
        Assert.Equal(RefusalCode.BadArguments, Sh(Ada, "sel", "blob").Code);
        Assert.True(Sh(Ada, "sel", "clear").Ok);
        Assert.Null(pipe.StateOf(Ada).Selection);
    }

    [Fact]
    public void A_selection_over_the_limit_is_kept_but_warned_about()
    {
        settings.Find("builder")!.MaxSelectionCells = 10;
        Sh(Ada, "pos1", "0", "0", "0");
        var r = Sh(Ada, "pos2", "9", "9", "9");
        Assert.True(r.Ok);
        Assert.Contains("more than you can change at once", r.Text);
    }

    [Fact]
    public void Undo_and_redo_use_the_players_own_history()
    {
        var r = Sh(Ada, "undo");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(["player:3"], world.Undos);
        Assert.Contains("Undid Fill", r.Text);
        Assert.Equal(RefusalCode.Nothing, Sh(Ada, "redo").Code); // nothing in the redo list: Kiln.Build is not asked
        Assert.Empty(world.Redos);
        world.NextUndo = null; // the list says yes, Kiln.Build says nothing left
        Assert.Equal(RefusalCode.Nothing, Sh(Ada, "undo").Code);
        Assert.Equal(RefusalCode.BadArguments, Sh(Ada, "undo", "0").Code);
    }

    [Fact]
    public async Task Undo_and_redo_previews_change_nothing()
    {
        var undo = await pipe.Submit(new ShaperCaller(Ada, "p"), new ShaperRequest(1, "undo", null, new ShaperArgs(), RequestFlags.Preview));
        Assert.True(undo.Ok, undo.Text);
        Assert.Contains("would change about 10 cells", undo.Text);
        Assert.Equal(0L, undo.CellsChanged);
        var redo = await pipe.Submit(new ShaperCaller(Ada, "p"), new ShaperRequest(2, "redo", null, new ShaperArgs(), RequestFlags.Preview));
        Assert.Equal(RefusalCode.Nothing, redo.Code);
        Assert.Empty(world.Undos);
        Assert.Empty(world.Redos);
        world.AssertUntouched();
    }

    [Fact]
    public async Task Undo_jumps_to_a_change_in_the_history()
    {
        world.HistoryList.AddRange([new(9, "Walls", 5, default), new(8, "Fill", 7, default), new(7, "Paste", 11, default)]);
        var preview = await pipe.Submit(new ShaperCaller(Ada, "p"),
            new ShaperRequest(1, "undo", null, new ShaperArgs().Set("to", 8), RequestFlags.Preview));
        Assert.Equal((2, 12L), (preview.Data!.GetInt("steps"), preview.Data.GetLong("cells")));
        Assert.Empty(world.Undos);
        var r = Sh(Ada, "undo", "to=8");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(2, world.Undos.Count);
        Assert.Equal(RefusalCode.BadArguments, Sh(Ada, "undo", "to=99").Code);
    }

    [Fact]
    public void An_undo_from_a_preview_stops_when_the_history_changed_since()
    {
        world.HistoryList.AddRange([new(9, "Walls", 5, default), new(8, "Fill", 7, default), new(7, "Paste", 11, default)]);
        string shown = "steps=1"; // the preview showed Fill alone; Walls came after it
        var r = Sh(Ada, "undo", "to=8", shown);
        Assert.Equal((RefusalCode.BadArguments, ShaperLocale.In("en", "ops.history_step.list_changed")), (r.Code, r.Text));
        Assert.Empty(world.Undos);
        Assert.True(Sh(Ada, "undo", "to=8", "steps=2").Ok);
        Assert.Equal(2, world.Undos.Count);
    }

    [Fact]
    public async Task Release_previews_the_area_as_a_box_and_changes_nothing()
    {
        services.Kept.Record(new CellBox(0, 0, 0, 4, 4, 4), 111);
        services.Kept.Record(new CellBox(1000, 0, 0, 4, 4, 4), 222);
        var preview = await pipe.Submit(new ShaperCaller(Ada, "p", 111, true),
            new ShaperRequest(1, "release", null, new ShaperArgs().Set("area", "1"), RequestFlags.Preview));
        Assert.True(preview.Ok, preview.Text);
        Assert.Empty(world.Released);
        Assert.Equal(2, services.Kept.Count);
        var d = preview.Data!;
        Assert.Equal("box", d.GetString(Panel.ShaperPreviewKeys.Marker));
        Assert.Equal("Release kept area", d.GetString(Panel.ShaperPreviewKeys.Name));
        // Kept areas cover whole 32-cell chunks: chunk 0 is 0..32 cells = 0..16 m, centre 8 m.
        Assert.Equal(8, d.GetDouble(Panel.ShaperPreviewKeys.X), 6);
        Assert.Equal(16, d.GetDouble(Panel.ShaperPreviewKeys.SizeX), 6);
        Assert.True(d.GetDouble(Panel.ShaperPreviewKeys.SizeY) > 0);
        // Checked exactly as an apply: someone else's area is refused in the preview too.
        var other = await pipe.Submit(new ShaperCaller(Ada, "p", 111, true),
            new ShaperRequest(2, "release", null, new ShaperArgs().Set("area", "2"), RequestFlags.Preview));
        Assert.Equal(RefusalCode.NoPermission, other.Code);
        Assert.Empty(world.Released);
        // The apply with the same argument releases it.
        var apply = await pipe.Submit(new ShaperCaller(Ada, "p", 111, true),
            new ShaperRequest(3, "release", null, new ShaperArgs().Set("area", "1"), RequestFlags.None));
        Assert.True(apply.Ok, apply.Text);
        Assert.Single(world.Released);
        Assert.Equal(1, services.Kept.Count);
    }

    [Fact]
    public void Undo_reports_cells_someone_changed_since()
    {
        world.NextUndo = new HistoryStep(3, "Fill", 8, 2, false, "kept");
        var r = Sh(Ada, "undo");
        Assert.Contains("2 cells were left alone", r.Text);
    }

    [Fact]
    public void History_lists_the_entries_for_the_panel()
    {
        var r = Sh(Ada, "history");
        Assert.True(r.Ok);
        Assert.Equal(1, r.Data!.GetInt("undo"));
        Assert.Equal("Fill", r.Data.Get("undo.0.label"));
    }

    [Fact]
    public void Wand_turns_shaper_mode_on_through_the_result()
    {
        var r = Sh(Ada, "wand");
        Assert.Equal("on", r.Data!.Get(WandOperation.ModeKey));
        Assert.Equal("off", Sh(Ada, "wand", "off").Data!.Get(WandOperation.ModeKey));
    }

    [Fact]
    public void Help_works_without_permission_and_lists_only_what_the_player_may_use()
    {
        var none = Sh(new EntityId(9), "help");
        Assert.True(none.Ok);
        Assert.Contains("can't use Kiln Shaper", none.Text);
        var ada = Sh(Ada, "help");
        Assert.Contains("/sh pos1", ada.Text);
        Assert.Contains("/sh set", ada.Text);
        Assert.DoesNotContain("/sh teststub", ada.Text); // a test-only stub
    }

    [Fact]
    public void A_stub_command_says_it_is_not_ready()
    {
        Assert.Equal(RefusalCode.NotReady, Sh(Ada, "teststub").Code);
    }

    [Fact]
    public void Kept_areas_list_and_release_only_your_own()
    {
        services.Kept.Record(new CellBox(0, 0, 0, 4, 4, 4), 111);
        services.Kept.Record(new CellBox(1000, 0, 0, 4, 4, 4), 222);
        var mine = Sh(Ada, 111, "kept");
        Assert.Equal((1, 2), (mine.Data!.GetInt("count"), mine.Data.GetInt("total")));
        int index = mine.Data.GetInt("area.0.index");
        int other = index == 1 ? 2 : 1;
        Assert.Equal(RefusalCode.NoPermission, Sh(Ada, 111, "release", other.ToString()).Code);
        Assert.Equal(RefusalCode.NoPermission, Sh(Ada, 111, "release", "selection").Code);
        Assert.True(Sh(Ada, 111, "release", index.ToString()).Ok);
        Assert.Single(world.Released);
        Assert.Equal(1, services.Kept.Count);
        Assert.Equal(1, Sh(Root, "kept").Data!.GetInt("count"));
        Assert.True(Sh(Root, "release", "1").Ok);
        Assert.Equal(0, services.Kept.Count);
    }

    [Fact]
    public void Kept_area_math_groups_neighbouring_chunks_and_skips_bases()
    {
        var k = new KeptAreas();
        k.Record(new CellBox(0, 0, 0, 40, 4, 4), 1);      // two neighbouring chunks
        k.Record(new CellBox(200, 0, 0, 2, 2, 2), 2);     // far away
        Assert.Equal(2, k.Count);
        Assert.Equal(2, k.Areas()[0].Chunks);
        Assert.Equal(0, k.Record(new CellBox(400, 0, 0, 4, 4, 4), 1, [new CellBox(384, -32, -32, 96, 96, 96)]));
        var copy = new KeptAreas();
        copy.Load(k.Data());
        Assert.Equal(k.Count, copy.Count);
        Assert.Equal(2, copy.Forget(new CellBox(0, 0, 0, 64, 1, 1)));
        Assert.Equal(1, copy.Count);
    }
}
