using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>protect-scope (Wulfhram, 12-21): a curve, sphere, cylinder or outline is checked for Flame Altars, full chests
/// and bases by the cells it really reaches, not by the rectangle around it. The world's cells are half a metre.</summary>
public sealed class ProtectScopeTests
{
    private static readonly EntityId Ada = new(3), Root = new(5);
    private static readonly EntityId Altar = new(99), Chest = new(77);
    private readonly FakeWorld world = new();
    private readonly FakeGuard guard = new();
    private readonly FakeLocator locator = new();
    private readonly FakePermissions perms = new();
    private readonly FakeReplies replies = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public ProtectScopeTests()
    {
        CoreSelection.Register();
        var services = new ShaperServices(world, guard, locator, () => settings, registry);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies);
        perms.Grant(Ada, ShaperNodes.Use);
        perms.Grant(Root, ShaperNodes.Admin);
    }

    private const OperationTraits Dig = OperationTraits.Edits | OperationTraits.NeedsSelection | OperationTraits.Destructive;

    /// <summary>A destructive edit acting on the selection's cells and <paramref name="border"/> around them, as a kernel does.</summary>
    private TestOp Shaped(int border = 1, string id = "dig")
    {
        var op = new TestOp(id, Dig) { FootprintOf = s => OperationFootprint.Of(s) with { Scope = new FootprintScope(s, border) } };
        registry.Register(op);
        return op;
    }

    private OperationOutcome Run(EntityId who, string op = "dig", RequestFlags flags = RequestFlags.None) =>
        pipe.Submit(new ShaperCaller(who, $"p{who.Value}"), new ShaperRequest(nextId++, op, null, new ShaperArgs(), flags))
            .GetAwaiter().GetResult();

    private void Select(EntityId who, ISelection s) => pipe.StateOf(who).SetSelection(s);

    private static ISelection Make(SelectionWire wire) => SelectionFactory.TryCreate(wire, out var why) ?? throw new InvalidOperationException(why);

    /// <summary>A round curve of radius 2 cells at height 10: east along z = 0 to x = 200, then north to z = 200 (an L).
    /// Its box is about 210 × 5 × 210 cells and almost all of it is empty.</summary>
    private static ISelection LCurve(params (int X, int Z)[] more)
    {
        // Core's curve is a spline through its points: points every 50 cells keep each leg straight away from the corner.
        var points = new List<(CellPos, int)>();
        for (int x = 0; x <= 200; x += 50) points.Add((new CellPos(x, 10, 0), 100));
        for (int z = 50; z <= 200; z += 50) points.Add((new CellPos(200, 10, z), 100));
        points.AddRange(more.Select(p => (new CellPos(p.X, 10, p.Z), 100)));
        return Make(new SelectionWire(SelectionShape.Curve, new CellBox(0, 0, 0, 1, 1, 1), 1, [], new CurveWire(0, false, 2, 6, 1, points)));
    }

    /// <summary>A protected object standing in the cell <paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>
    /// (its position in metres is that cell's corner), optionally with a measured body half a metre each way.</summary>
    private void Put(EntityId id, string name, int x, int y, int z, bool measured = false)
    {
        var at = new WorldPosition(x * 0.5, y * 0.5, z * 0.5);
        var o = new GuardedObject(id, name, at)
        {
            Extent = measured ? new WorldAabb(new(at.X - .5, at.Y - .5, at.Z - .5), new(at.X + .5, at.Y + .5, at.Z + .5)) : null,
        };
        guard.Protected.Add((new CellBox(x, y, z, 1, 1, 1), o));
    }

    [Fact]
    public void A_long_curve_passes_an_altar_inside_its_box_but_far_from_the_curve()
    {
        Shaped();
        Put(Altar, "Flame Altar", 20, 10, 180);
        Select(Ada, LCurve());
        var r = Run(Ada);
        Assert.True(r.Ok, r.Text);
    }

    [Fact]
    public void A_curve_passing_next_to_an_altar_is_refused_and_its_body_counts_not_just_its_centre()
    {
        var op = Shaped();
        // Its centre is 6 cells past the curve's edge (z = 2), but an altar is metres wide.
        Put(Altar, "Flame Altar", 100, 10, 8);
        Select(Ada, LCurve());
        var r = Run(Ada);
        Assert.Equal(RefusalCode.Protected, r.Code);
        Assert.Contains("Flame Altar", r.Text);
        Assert.Equal(0, op.Runs);
    }

    [Fact]
    public void A_curve_over_an_altar_is_refused()
    {
        Shaped();
        Put(Altar, "Flame Altar", 200, 10, 100, measured: true);
        Select(Ada, LCurve());
        Assert.Equal(RefusalCode.Protected, Run(Ada).Code);
    }

    [Fact]
    public void A_measured_body_is_used_and_without_one_a_fixed_reach_protects()
    {
        Shaped();
        // 5 m from the curve's line: the fixed 4 m reach (plus the curve's 1 m) touches it, its measured body doesn't.
        Put(Altar, "Flame Altar", 100, 10, 10);
        Select(Ada, LCurve());
        Assert.Equal(RefusalCode.Protected, Run(Ada).Code);
        guard.Protected.Clear();
        Put(Altar, "Flame Altar", 100, 10, 10, measured: true);
        var r = Run(Ada);
        Assert.True(r.Ok, r.Text);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(6, false)]
    public void The_edits_border_counts(int border, bool passes)
    {
        Shaped(border);
        // Its measured body (padded) spans cells z 7 to 13; the curve's cells reach z = 2.
        Put(Altar, "Flame Altar", 100, 10, 10, measured: true);
        Select(Ada, LCurve());
        var r = Run(Ada);
        Assert.Equal(passes, r.Ok);
        if (!passes) Assert.Equal(RefusalCode.Protected, r.Code);
    }

    [Fact]
    public void A_sphere_or_cylinder_passes_an_altar_in_a_corner_of_its_box_outside_the_round_shape()
    {
        Shaped();
        Put(Altar, "Flame Altar", 2, 2, 2, measured: true);
        Select(Ada, Make(new SelectionWire(SelectionShape.Ellipsoid, new CellBox(0, 0, 0, 60, 60, 60), 1, [])));
        var r = Run(Ada);
        Assert.True(r.Ok, r.Text);

        guard.Protected.Clear();
        Put(Altar, "Flame Altar", 2, 10, 2, measured: true);
        Select(Ada, Make(new SelectionWire(SelectionShape.Cylinder, new CellBox(0, 0, 0, 60, 20, 60), 1, [])));
        r = Run(Ada);
        Assert.True(r.Ok, r.Text);

        // Inside the sphere: refused.
        guard.Protected.Clear();
        Put(Altar, "Flame Altar", 30, 30, 30, measured: true);
        Select(Ada, Make(new SelectionWire(SelectionShape.Ellipsoid, new CellBox(0, 0, 0, 60, 60, 60), 1, [])));
        Assert.Equal(RefusalCode.Protected, Run(Ada).Code);
    }

    [Fact]
    public void A_plain_box_with_an_altar_inside_is_refused_as_before()
    {
        Shaped();
        Put(Altar, "Flame Altar", 1, 1, 1, measured: true);
        Select(Ada, new CuboidSelection(new CellBox(0, 0, 0, 60, 60, 60)));
        Assert.Equal(RefusalCode.Protected, Run(Ada).Code);
    }

    [Fact]
    public void A_chest_with_items_counts_the_same_way()
    {
        Shaped();
        Put(Chest, "Chest with items in it", 20, 10, 180);
        Select(Ada, LCurve());
        var r = Run(Ada);
        Assert.True(r.Ok, r.Text);

        Put(Chest, "Chest with items in it", 60, 10, 1);
        r = Run(Ada);
        Assert.Equal(RefusalCode.Protected, r.Code);
        Assert.Contains("Chest with items in it", r.Text);
    }

    [Fact]
    public void Something_the_server_cant_check_still_refuses()
    {
        Shaped();
        guard.Protected.Add((new CellBox(20, 10, 180, 1, 1, 1), new GuardedObject(EntityId.None, "something Shaper can't check", default)));
        Select(Ada, LCurve());
        Assert.Equal(RefusalCode.Protected, Run(Ada).Code);
    }

    [Fact]
    public void An_admin_including_protected_objects_still_overrides()
    {
        var op = Shaped();
        Put(Altar, "Flame Altar", 200, 10, 100, measured: true);
        Select(Root, LCurve());
        var refused = Run(Root);
        Assert.Equal(RefusalCode.Protected, refused.Code);
        var r = Run(Root, flags: RequestFlags.IncludeProtected);
        Assert.True(r.Ok, r.Text);
        Assert.True(op.Last!.Edit.IncludeProtected);
    }

    [Fact]
    public void The_admins_refusal_says_where_the_switch_is_in_its_own_words()
    {
        Shaped();
        Put(Altar, "Flame Altar", 200, 10, 100, measured: true);
        Select(Root, LCurve());
        var r = Run(Root);
        Assert.Contains(ShaperLocale.In("en", "panel.options.more"), r.Text);
        Assert.Contains(ShaperLocale.In("en", "panel.options.include_protected"), r.Text);
        foreach (var lang in new[] { "en", "ko" })
        {
            string admin = ShaperLocale.In(lang, "errors.protected.in_the_way_admin", "X");
            Assert.Contains(ShaperLocale.In(lang, "panel.options.more"), admin);
            Assert.Contains(ShaperLocale.In(lang, "panel.options.include_protected"), admin);
            string note = ShaperLocale.In(lang, "panel.curve.protected_note");
            Assert.Contains(ShaperLocale.In(lang, "panel.options.more"), note);
            Assert.Contains(ShaperLocale.In(lang, "panel.options.include_protected"), note);
        }
    }

    [Fact]
    public void A_brush_is_told_that_the_switch_stays_on_and_its_undo_still_names_what_is_protected()
    {
        registry.Register(new TestOp("dab", OperationTraits.Edits | OperationTraits.Destructive | OperationTraits.Brush)
            { FootprintOf = OperationFootprint.Of });
        Select(Root, LCurve());
        Put(Altar, "Flame Altar", 200, 10, 100, measured: true);
        var r = Run(Root, "dab");
        Assert.Equal(RefusalCode.Protected, r.Code);
        Assert.Contains("stays on until you turn it off", r.Text);
        Assert.DoesNotContain("after each change", r.Text);
        // An undo of dabs is refused in the brush's words; the History card names what stands there from them.
        Assert.StartsWith("Flame Altar", AnywayWords.Named(r.Text, "en"));
    }

    [Fact]
    public void An_admins_typed_command_is_told_about_dash_p_and_the_panel_about_its_switch()
    {
        Shaped();
        Put(Altar, "Flame Altar", 200, 10, 100, measured: true);
        Select(Root, LCurve());
        var typed = pipe.Submit(new ShaperCaller(Root, "root", 0, FromCommand: true), new ShaperRequest(nextId++, "dig", null, new ShaperArgs(), RequestFlags.None))
            .GetAwaiter().GetResult();
        Assert.Equal(RefusalCode.Protected, typed.Code);
        Assert.Contains("add -p to the command", typed.Text);
        Assert.DoesNotContain(ShaperLocale.In("en", "panel.options.include_protected"), typed.Text);
        var panel = Run(Root);
        Assert.Contains(ShaperLocale.In("en", "panel.options.include_protected"), panel.Text);
        Assert.DoesNotContain("-p", panel.Text);
        // A non-admin can't include it: no way round is named.
        Select(Ada, LCurve());
        Assert.EndsWith("is protected, so nothing was changed. Keep away from it, or ask an admin.", Run(Ada).Text);
    }

    [Fact]
    public void The_refusal_says_how_far_and_which_way_the_object_is()
    {
        Shaped();
        Put(Altar, "Flame Altar", 200, 10, 100, measured: true); // (100, 5, 50) m
        locator.Positions[Ada.Value] = new WorldPosition(90, 5, 40);
        Select(Ada, LCurve());
        var r = Run(Ada);
        Assert.Equal(RefusalCode.Protected, r.Code);
        Assert.Contains("Flame Altar (about 14 m north-east)", r.Text);

        locator.Positions[Ada.Value] = new WorldPosition(100.5, 5, 50);
        Assert.Contains("Flame Altar (right next to you)", Run(Ada).Text);
    }

    [Fact]
    public void Several_objects_in_the_way_name_the_nearest()
    {
        Shaped();
        Put(Altar, "Flame Altar", 200, 10, 100, measured: true);
        Put(Chest, "Chest with items in it", 60, 10, 1, measured: true);
        locator.Positions[Ada.Value] = new WorldPosition(30, 5, 0);
        var r = RunWith(Ada, LCurve());
        Assert.Contains("Chest with items in it (about 0 m", r.Text.Replace("right next to you", "about 0 m"));
        Assert.Contains("1 more", r.Text);
    }

    private OperationOutcome RunWith(EntityId who, ISelection s)
    {
        Select(who, s);
        return Run(who);
    }

    [Theory]
    [InlineData(0, 1, 0)] [InlineData(1, 1, 1)] [InlineData(1, 0, 2)] [InlineData(1, -1, 3)]
    [InlineData(0, -1, 4)] [InlineData(-1, -1, 5)] [InlineData(-1, 0, 6)] [InlineData(-1, 1, 7)]
    public void Compass_words_follow_shapers_faces(double east, double north, int sector)
    {
        string[] words = ["north", "north_east", "east", "south_east", "south", "south_west", "west", "north_west"];
        Assert.Equal(words[sector], RequestPipeline.Compass(east, north));
        Assert.NotEqual("errors.protected.dir." + words[sector], ShaperLocale.In("ko", "errors.protected.dir." + words[sector]));
    }

    // ---- bases ----

    [Fact]
    public void A_base_inside_the_curves_box_but_away_from_the_curve_no_longer_refuses()
    {
        Shaped();
        guard.Bases.Add(new("Bo's base", new CellBox(150, 0, 150, 30, 30, 30), false, ""));
        Select(Ada, LCurve());
        var r = Run(Ada);
        Assert.True(r.Ok, r.Text);

        guard.Bases.Add(new("Cy's base", new CellBox(90, 0, -10, 20, 30, 20), false, ""));
        r = Run(Ada);
        Assert.Equal(RefusalCode.Base, r.Code);
        Assert.Contains("Cy's base", r.Text);
    }

    [Fact]
    public void A_base_the_player_may_not_build_in_refuses_only_when_reached()
    {
        Shaped();
        perms.Grant(Ada, ShaperNodes.Bases);
        guard.Bases.Add(new("Bo's base", new CellBox(150, 0, 150, 30, 30, 30), false, "You can't build in Bo's base."));
        Select(Ada, LCurve());
        Assert.True(Run(Ada).Ok);
        guard.Bases.Add(new("Cy's base", new CellBox(195, 0, 90, 20, 30, 20), false, "You can't build in Cy's base."));
        var r = Run(Ada);
        Assert.Equal(RefusalCode.Base, r.Code);
        Assert.Contains("Cy's base", r.Text);
    }

    [Fact]
    public void Own_bases_only_lets_a_curve_through_that_stays_inside_own_bases_though_its_box_does_not()
    {
        Shaped();
        perms.Grant(Ada, ShaperNodes.Bases);
        settings.Find("builder")!.OwnBasesOnly = true;
        // Two own bases along the L's legs; the box's empty middle is in neither.
        guard.Bases.Add(new("Ada's base", new CellBox(-10, 0, -10, 220, 30, 20), true, ""));
        guard.Bases.Add(new("Ada's yard", new CellBox(190, 0, -10, 20, 30, 220), true, ""));
        Select(Ada, LCurve());
        var r = Run(Ada);
        Assert.True(r.Ok, r.Text);

        // A third leg back west along z = 200 leaves the bases: still refused.
        Select(Ada, LCurve((100, 200)));
        r = Run(Ada);
        Assert.Equal(RefusalCode.OutsideOwnBases, r.Code);
    }

    /// <summary>One line of cells along z = 0 in a box 20 cells deep.</summary>
    private static CountingSelection Line => new(new CellBox(0, 0, 0, 40, 4, 20), p => p.Z == 0);

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void The_border_counts_for_what_is_near_not_for_the_cells_an_edit_writes(int border, bool reachesZ3)
    {
        static CellBox Row(int z, int width = 40) => new(0, 0, z, width, 4, 1);
        var footprint = OperationFootprint.Of(Line) with { Scope = new FootprintScope(Line, border) };
        var reach = FootprintReach.For(footprint)!;
        Assert.Equal(reachesZ3, reach.Reaches(Row(3)));
        Assert.True(reach.Reaches(Row(0), written: true));
        Assert.False(reach.Reaches(Row(1), written: true));
        Assert.True(reach.Covered([Row(0)]));
        Assert.False(reach.Covered([Row(0, width: 39)]));
        var water = FootprintReach.For(footprint, sides: 1)!; // counts the cell beside it, and no more
        Assert.True(water.Reaches(Row(1), written: true));
        Assert.False(water.Reaches(Row(2), written: true));
    }

    [Fact]
    public void A_shape_goes_as_near_to_a_base_as_a_box_does()
    {
        var op = Shaped();
        perms.Grant(Ada, ShaperNodes.Bases);
        foreach (ISelection s in new ISelection[] { Line, new CuboidSelection(new CellBox(0, 0, 0, 40, 4, 1)) })
        {
            Select(Ada, s);
            guard.Found("Bob's base", new CellBox(0, 0, 2, 40, 4, 10), mine: false); // one free row
            var r = Run(Ada);
            Assert.True(r.Ok, r.Text);
            guard.Bases.Clear();
            guard.Found("Bob's base", new CellBox(0, 0, 1, 40, 4, 10), mine: false); // it touches the base
            r = Run(Ada);
            Assert.Equal((RefusalCode.Base, "You can't build in Bob's base."), (r.Code, r.Text));
            guard.Bases.Clear();
        }

        // Own bases only: up to the last row of one's own base, on every side.
        settings.Find("builder")!.OwnBasesOnly = true;
        Select(Ada, Line);
        guard.Found("Ada's base", new CellBox(0, 0, 0, 40, 4, 1), mine: true);
        var own = Run(Ada);
        Assert.True(own.Ok, own.Text);
        Assert.True(op.Last!.Edit.InBases);
        guard.Bases.Clear();
        guard.Found("Ada's base", new CellBox(0, 0, 0, 40, 3, 1), mine: true);
        Assert.Equal(RefusalCode.OutsideOwnBases, Run(Ada).Code);
    }

    [Fact]
    public void Own_bases_only_with_a_plain_box_is_as_before()
    {
        Shaped();
        perms.Grant(Ada, ShaperNodes.Bases);
        settings.Find("builder")!.OwnBasesOnly = true;
        guard.Bases.Add(new("Ada's base", new CellBox(0, 0, 0, 10, 10, 10), true, ""));
        Select(Ada, new CuboidSelection(new CellBox(5, 0, 0, 10, 5, 5)));
        Assert.Equal(RefusalCode.OutsideOwnBases, Run(Ada).Code);
        Select(Ada, new CuboidSelection(new CellBox(1, 1, 1, 5, 5, 5)));
        Assert.True(Run(Ada).Ok);
    }

    // ---- cost ----

    [Fact]
    public void A_huge_shape_tests_only_the_cells_near_each_object()
    {
        var op = Shaped();
        // A billion-cell box holding one line of cells along z = 0; 50 altars far from it.
        var line = new CountingSelection(new CellBox(0, 0, 0, 4000, 64, 4000), p => p.Z == 0);
        for (int i = 0; i < 50; i++) Put(new EntityId(1000u + (uint)i), "Flame Altar", 40 + i * 70, 30, 1000 + i * 50, measured: true);
        Select(Root, line);
        world.Kept = []; // Kiln lists its kept chunks, so the edit's own cells aren't gone through for them afterwards
        var r = Run(Root);
        Assert.True(r.Ok, r.Text);
        Assert.Equal(1, op.Runs);
        // Each measured body is 3 m (7 cells) a side, plus the border: at most 9³ tests each, never the billion-cell box.
        Assert.InRange(line.Tests, 1, 50L * 9 * 9 * 9);
    }

    [Fact]
    public void Out_of_budget_counts_as_reaching_and_as_not_covered()
    {
        var line = new CountingSelection(new CellBox(0, 0, 0, 4000, 64, 4000), p => p.Z == 0);
        var footprint = OperationFootprint.Of(line) with { Scope = new FootprintScope(line, 1) };
        var reach = FootprintReach.For(footprint, budget: 10_000)!;
        Assert.True(reach.Reaches(new CellBox(0, 0, 1000, 4000, 64, 10)));
        Assert.True(reach.OutOfBudget);
        Assert.Equal(0, line.Tests);
        Assert.False(reach.Covered([new CellBox(0, 0, 0, 4000, 64, 2)]));
    }

    [Fact]
    public void A_plain_box_or_no_scope_keeps_the_box_check()
    {
        var box = new CuboidSelection(new CellBox(0, 0, 0, 10, 10, 10));
        Assert.Null(FootprintReach.For(OperationFootprint.Of(box) with { Scope = new FootprintScope(box, 1) }));
        Assert.Null(FootprintReach.For(OperationFootprint.Of(LCurve())));
        // A scope whose selection pokes out of the footprint's box: the box check stays.
        var curve = LCurve();
        Assert.Null(FootprintReach.For(new OperationFootprint(new CellBox(0, 0, 0, 5, 5, 5), 1) { Scope = new FootprintScope(curve, 1) }));
    }

    [Fact]
    public void Objects_an_edit_takes_are_reached_wherever_they_stand()
    {
        var curve = LCurve();
        var taken = new CellBox(20, 10, 180, 2, 2, 2);
        var footprint = new OperationFootprint(curve.Bounds, 1) { Scope = new FootprintScope(curve, 1, [taken]) };
        var reach = FootprintReach.For(footprint)!;
        Assert.True(reach.Reaches(new CellBox(18, 8, 178, 5, 5, 5)));
        Assert.False(reach.Reaches(new CellBox(40, 8, 150, 5, 5, 5)));
    }

    // ---- protect-review ----

    [Fact]
    public void An_object_well_below_or_above_says_so_and_is_not_right_next_to_you()
    {
        Shaped();
        Put(Altar, "Flame Altar", 200, 10, 100, measured: true); // (100, 5, 50) m
        locator.Positions[Ada.Value] = new WorldPosition(100, 30, 50.5);
        Select(Ada, LCurve());
        var r = Run(Ada);
        Assert.Equal(RefusalCode.Protected, r.Code);
        Assert.Contains("Flame Altar (about 25 m below you)", r.Text);

        locator.Positions[Ada.Value] = new WorldPosition(103, -20, 50);
        Assert.Contains("Flame Altar (about 25 m above you)", Run(Ada).Text);
    }

    [Theory]
    [InlineData(0, -5, 1, "below")]
    [InlineData(1, 5, 0, "above")]
    [InlineData(4, -3, 0, "east")]
    [InlineData(-3, 2, -3, "south_west")]
    public void Direction_is_below_or_above_when_more_up_or_down_than_to_one_side(double east, double up, double north, string word)
    {
        Assert.Equal(word, RequestPipeline.Direction(east, up, north));
        Assert.NotEqual("errors.protected.dir." + word, ShaperLocale.In("ko", "errors.protected.dir." + word));
    }

    [Fact]
    public void An_outlines_cell_tests_cost_a_quarter_of_its_corners_each()
    {
        // 64 corners on a circle: core's outline test looks at every edge, a quarter of its corners per cell.
        var corners = Enumerable.Range(0, 64)
            .Select(i => ((int)Math.Round(100 + 90 * Math.Cos(i * Math.PI / 32)), (int)Math.Round(100 + 90 * Math.Sin(i * Math.PI / 32))))
            .ToArray();
        var outline = Make(new SelectionWire(SelectionShape.PolygonPrism, new CellBox(0, 0, 0, 1, 4, 1), 1, corners));
        var footprint = OperationFootprint.Of(outline) with { Scope = new FootprintScope(outline, 1) };
        // 12 x 4 x 12 = 576 cells to search: 9,216 in edge tests.
        var area = new CellBox(95, 0, 95, 10, 4, 10);
        var tight = FootprintReach.For(footprint, budget: 5_000)!;
        Assert.True(tight.Reaches(area));
        Assert.True(tight.OutOfBudget);
        var enough = FootprintReach.For(footprint, budget: 10_000)!;
        Assert.True(enough.Reaches(area));
        Assert.False(enough.OutOfBudget);
    }

    [Fact]
    public void The_boxes_of_objects_an_edit_takes_are_counted_in_the_budget()
    {
        var curve = LCurve();
        var taken = Enumerable.Range(0, 100).Select(i => new CellBox(i, 10, 0, 1, 1, 1)).ToArray();
        var footprint = new OperationFootprint(curve.Bounds, 1) { Scope = new FootprintScope(curve, 1, taken) };
        var reach = FootprintReach.For(footprint, budget: 50)!;
        // Far from the curve and from every taken object, but 100 box tests don't fit in 50: counted as reaching.
        Assert.True(reach.Reaches(new CellBox(40, 8, 150, 5, 5, 5)));
        Assert.True(reach.OutOfBudget);
    }

    [Fact]
    public void The_guard_adds_objects_whose_body_meets_the_box_though_their_centre_is_outside()
    {
        var inside = Prop(1, new(1, 1, 1));
        var outside = Prop(2, new(-2, 1, 1));
        var body = new WorldAabb(new(-3, 0, 0), new(0.5, 3, 2));
        var overlapping = new List<PropGeometry>
        {
            new(inside, null, null, "") { Collider = new WorldAabb(new(0.5, 0, 0.5), new(1.5, 2, 1.5)), ColliderKnown = true },
            new(outside, null, null, "") { Collider = body, ColliderKnown = true },
        };
        IReadOnlyList<PlacedProp> byPosition = [inside];
        var all = KilnWorldGuard.WithOverlapping(byPosition, overlapping, out var bodies);
        Assert.Equal(new uint[] { 1, 2 }, all.Select(p => p.Entity.Value).ToArray());
        Assert.Equal(body, bodies[2]);
        // Nothing overlapping: the props found by position, as they were.
        Assert.Same(byPosition, KilnWorldGuard.WithOverlapping(byPosition, [], out var none));
        Assert.Empty(none);

        static PlacedProp Prop(uint id, WorldPosition at) =>
            new(new(id), Guid.Empty, "Altar", at, System.Numerics.Quaternion.Identity, System.Numerics.Vector3.One, 0u, TemplateKind.Other, PropFlags.Placed);
    }

    /// <summary>A shape given by a rule, counting the cells asked about.</summary>
    private sealed class CountingSelection(CellBox bounds, Func<CellPos, bool> inside) : ISelection
    {
        public long Tests { get; private set; }
        public SelectionShape Shape => SelectionShape.Curve;
        public CellBox Bounds { get; } = bounds;
        public long CellCount => 4000;
        public bool Contains(CellPos cell)
        {
            Tests++;
            return Bounds.Contains(cell) && inside(cell);
        }
        public ISelection Expand(ShaperFace face, int cells) => throw new NotSupportedException();
        public ISelection Contract(ShaperFace face, int cells) => throw new NotSupportedException();
        public ISelection Shift(CellPos delta) => throw new NotSupportedException();
        public SelectionWire ToWire() => new(SelectionShape.Cuboid, Bounds, 1, []);
    }
}

/// <summary>protect-scope: the kernels' own footprint carries the selection and border, so a real Shape tab edit on a curve
/// is checked by the curve's cells.</summary>
public sealed class ProtectScopeKernelTests
{
    private static readonly EntityId Root = new(5);
    private readonly FakeWorld world = new();
    private readonly FakeGuard guard = new();
    private readonly FakePermissions perms = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipe;

    public ProtectScopeKernelTests()
    {
        CoreSelection.Register();
        var services = new ShaperServices(world, guard, new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        perms.Grant(Root, ShaperNodes.Admin);
    }

    private OperationOutcome Smooth(ISelection s)
    {
        pipe.StateOf(Root).SetSelection(s);
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse([], "smooth", false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(1, p.Op, null, p.Args, p.Flags | RequestFlags.Preview, 1)).GetAwaiter().GetResult();
    }

    private static ISelection Curve() => SelectionFactory.TryCreate(new SelectionWire(SelectionShape.Curve, new CellBox(0, 0, 0, 1, 1, 1), 1, [],
        new CurveWire(0, false, 2, 6, 1, [(new CellPos(0, 0, 0), 100), (new CellPos(40, 0, 0), 100), (new CellPos(80, 0, 0), 100),
            (new CellPos(120, 0, 0), 100), (new CellPos(120, 0, 40), 100), (new CellPos(120, 0, 80), 100), (new CellPos(120, 0, 120), 100)])), out _)!;

    [Fact]
    public void Smooth_on_a_curve_passes_a_far_altar_and_is_refused_by_a_near_one()
    {
        guard.Protected.Add((new CellBox(10, 0, 110, 1, 1, 1), new GuardedObject(new EntityId(99), "Flame Altar", new WorldPosition(5, 0, 55))));
        var far = Smooth(Curve());
        Assert.NotEqual(RefusalCode.Protected, far.Code);

        guard.Protected.Add((new CellBox(60, 0, 3, 1, 1, 1), new GuardedObject(new EntityId(98), "Flame Altar", new WorldPosition(30, 0, 1.5))));
        Assert.Equal(RefusalCode.Protected, Smooth(Curve()).Code);
    }

    private OperationOutcome Preview(ISelection s, string op, params string[] words)
    {
        pipe.StateOf(Root).SetSelection(s);
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(1, p.Op, null, p.Args, p.Flags | RequestFlags.Preview, 1)).GetAwaiter().GetResult();
    }

    [Fact]
    public void Masonry_on_a_curve_builds_in_its_whole_box_so_the_whole_box_is_checked()
    {
        // protect-review: masonry fits a box or a cylinder to the curve's bounds, not the curve: an altar far from the curve
        // but in its box is in the way. Fill on the same curve changes only the curve's cells and passes it.
        guard.Protected.Add((new CellBox(10, 0, 110, 1, 1, 1), new GuardedObject(new EntityId(99), "Flame Altar", new WorldPosition(5, 0, 55))));
        Assert.Equal(RefusalCode.Protected, Preview(Curve(), "masonry", "210").Code);
        Assert.Equal(RefusalCode.Protected, Preview(Curve(), "masonry", "210", "roundwalls").Code);
        Assert.NotEqual(RefusalCode.Protected, Preview(Curve(), "set", "210").Code);
        Assert.NotEqual(RefusalCode.Protected, Preview(Curve(), "walls", "210").Code);
    }

    [Fact]
    public async Task Masonry_on_a_curve_is_refused_by_a_base_in_its_box_away_from_the_curve()
    {
        var ada = new EntityId(3);
        perms.Grant(ada, ShaperNodes.Use);
        guard.Bases.Add(new("Bo's base", new CellBox(20, -2, 60, 30, 5, 30), false, ""));
        pipe.StateOf(ada).SetSelection(Curve());
        Task<OperationOutcome> Try(string op) => pipe.Submit(new ShaperCaller(ada, "ada"),
            new ShaperRequest(2, op, null, new ShaperArgs().Set("#0", "210"), RequestFlags.Preview, 1));
        Assert.Equal(RefusalCode.Base, (await Try("masonry")).Code);
        Assert.NotEqual(RefusalCode.Base, (await Try("set")).Code);
    }

    private OperationOutcome Dab(string kind, CellPos at, RequestFlags flags = RequestFlags.None) =>
        pipe.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(1, "brush", null,
            new ShaperArgs().Set("kind", kind).Set("size", 2).Set("material", 9).Set("from", 3).Set("at", at).Set(KilnShaper.Ops.BrushAim.StrokeKey, 7), flags, 1))
            .GetAwaiter().GetResult();

    [Theory]
    [InlineData("add")]
    [InlineData("dig")]
    [InlineData("smooth")]
    [InlineData("paint")]
    [InlineData("flatten")]
    [InlineData("replace")]
    public void Brush_dabs_and_their_previews_never_measure_bodies(string kind)
    {
        // brush-stutter (Wulfhram, 12-21): measuring bodies reads every loaded entity; a held brush asks up to 60 times a second.
        for (int i = 0; i < 5; i++) Assert.NotEqual(RefusalCode.Protected, Dab(kind, new(i, 0, 0)).Code);
        Dab(kind, new(9, 0, 0), RequestFlags.Preview);
        Assert.Equal(6, guard.ProtectedCalls);
        Assert.Equal(6, guard.LightCalls);
    }

    [Fact]
    public void A_brush_dab_still_stops_at_an_altar_in_its_box()
    {
        guard.Protected.Add((new CellBox(1, 0, 1, 1, 1, 1), new GuardedObject(new EntityId(99), "Flame Altar", new WorldPosition(0.5, 0, 0.5))));
        Assert.Equal(RefusalCode.Protected, Dab("flatten", new(0, 0, 0)).Code);
        world.AssertUntouched();
        Assert.NotEqual(RefusalCode.Protected, Dab("flatten", new(20, 0, 0)).Code);
        Assert.NotEqual(RefusalCode.Protected, Dab("flatten", new(0, 0, 0), RequestFlags.IncludeProtected).Code);
    }

    private OperationOutcome BigDab(EntityId who) => pipe.Submit(new ShaperCaller(who, "p"), new ShaperRequest(1, "brush", null,
        new ShaperArgs().Set("kind", "paint").Set("size", 40).Set("material", 9).Set("at", new CellPos(0, 0, 0)), RequestFlags.Preview, 1)).GetAwaiter().GetResult();

    [Fact]
    public void A_big_dab_passes_an_altar_in_a_corner_of_its_box_and_stops_at_one_in_its_ball()
    {
        guard.Protected.Add((new CellBox(39, 39, 39, 1, 1, 1), new GuardedObject(new EntityId(99), "Flame Altar", new WorldPosition(19.5, 19.5, 19.5))));
        Assert.NotEqual(RefusalCode.Protected, BigDab(Root).Code);
        guard.Protected.Add((new CellBox(39, 0, 0, 1, 1, 1), new GuardedObject(new EntityId(98), "Flame Altar", new WorldPosition(19.5, 0, 0))));
        Assert.Equal(RefusalCode.Protected, BigDab(Root).Code);
        Assert.Equal(2, guard.LightCalls); // still the light check, and one a dab
        Assert.Equal(2, guard.ProtectedCalls);
    }

    [Fact]
    public void A_big_dab_passes_a_base_in_a_corner_of_its_box_and_stops_at_one_in_its_ball()
    {
        var ada = new EntityId(3);
        perms.Grant(ada, ShaperNodes.Use);
        guard.Bases.Add(new("Bo's base", new CellBox(30, 30, 30, 30, 30, 30), false, ""));
        Assert.NotEqual(RefusalCode.Base, BigDab(ada).Code);
        guard.Bases.Add(new("Cy's base", new CellBox(30, -5, -5, 30, 30, 30), false, ""));
        Assert.Equal(RefusalCode.Base, BigDab(ada).Code);
    }

    [Theory]
    [InlineData]
    [InlineData("width=3", "search=4", "clear=8")] // narrower than the curve itself
    [InlineData("width=20")]
    public void A_path_passes_what_stands_inside_its_bend_and_stops_at_what_stands_on_it(params string[] settings)
    {
        guard.Protected.Add((new CellBox(10, 0, 110, 1, 1, 1), new GuardedObject(new EntityId(99), "Flame Altar", new WorldPosition(5, 0, 55))));
        guard.Protected.Add((new CellBox(90, 0, 40, 1, 1, 1), new GuardedObject(new EntityId(97), "Flame Altar", new WorldPosition(45, 0, 20))));
        // Level ground, so that there is a path to make: what doesn't change stops nothing.
        for (int x = -12; x < 134; x++) for (int z = -12; z < 134; z++) world.Cells[new(x, 0, z)] = Voxel.Of(5, 255);
        var beside = Preview(Curve(), "path", ["9", .. settings]);
        Assert.True(beside.Ok, beside.Text);
        guard.Protected.Add((new CellBox(120, 0, 100, 1, 1, 1), new GuardedObject(new EntityId(98), "Flame Altar", new WorldPosition(60, 0, 50))));
        Assert.Equal(RefusalCode.Protected, Preview(Curve(), "path", ["9", .. settings]).Code);
    }

    [Fact]
    public void An_area_edit_still_measures_bodies()
    {
        Smooth(Curve());
        Smooth(new CuboidSelection(new CellBox(0, -2, 0, 4, 4, 4)));
        Assert.Equal(2, guard.ProtectedCalls);
        Assert.Equal(0, guard.LightCalls);
    }

    [Fact]
    public void Smooth_on_a_box_still_checks_the_whole_box()
    {
        guard.Protected.Add((new CellBox(1, 0, 1, 1, 1, 1), new GuardedObject(new EntityId(99), "Flame Altar", new WorldPosition(0.5, 0, 0.5))));
        Assert.Equal(RefusalCode.Protected, Smooth(new CuboidSelection(new CellBox(0, -2, 0, 4, 4, 4))).Code);
    }
}
