using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Site;
using KilnShaper.Tests.Fakes;
using Xunit;
using SiteFixture = KilnShaper.Tests.Site.SitePlacementTests.SiteFixture;

namespace KilnShaper.Tests.Site;

/// <summary>What a Site fit preview costs the server's tick, and Site fit for buildings that come from a file.</summary>
public sealed class SitePreviewWorkTests
{
    private const byte Dirt = 3;
    private static readonly EntityId Player = new(5);
    private static readonly string[] Fit = ["site=yes", "site.clear=auto", "site.support=none"];

    private static string[] At(int x, int y, int z) => [.. Fit, $"at={x},{y},{z}"];

    private static void Ground(SiteFixture f, int x0, int z0)
    {
        for (int z = z0; z < z0 + 5; z++)
        for (int x = x0; x < x0 + 5; x++)
            f.World.Cells[new CellPos(x, 29, z)] = Voxel.Of(Dirt);
    }

    private static ClipboardStore Store(SiteFixture f) => (ClipboardStore)f.Pipe.StateOf(Player).Clipboard!;

    /// <summary>As a Blueprint from a file: the objects are there, the room they take isn't.</summary>
    private static void ForgetRooms(SiteFixture f)
    {
        var store = Store(f);
        Assert.True(store.TrySet(store.Value!.WithPropBounds(null), store.Offset));
    }

    [Fact]
    public async Task Aiming_a_site_plans_off_the_tick_and_resolves_the_building_once()
    {
        using var tick = new TickThread();
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron(includeChair: true);
        Ground(f, 50, 50); Ground(f, 60, 60);
        var tasks = new PoolTasks();
        f.Services.Tasks = tasks;
        foreach (int at in (int[])[50, 60, 50])
        {
            var r = await tick.Run(() => f.RunFlags("paste", RequestFlags.Preview, At(at, 30, at)));
            Assert.True(r.Ok, r.Text);
            Assert.Equal(1, r.Data!.GetInt(SiteArgs.ResultOk));
        }
        // Kiln.Build's own planner reads and compares every cell on the tick: only applying needs it.
        Assert.Equal(0, f.World.SitePlanCalls);
        Assert.Single(tasks.Runs, t => t.Name == "shaper.site.prepare");
        Assert.Equal(3, tasks.Runs.Count(t => t.Name == "shaper.site.plan"));
        Assert.All(tasks.Runs, t => Assert.NotEqual(tick.ThreadId, t.Thread));
        // Different options are another building.
        var other = await tick.Run(() => f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.clear=none", "site.support=none", "at=50,30,50"));
        Assert.True(other.Ok, other.Text);
        Assert.Equal(2, tasks.Runs.Count(t => t.Name == "shaper.site.prepare"));
    }

    /// <summary>After a few drains of a big lake .NET holds nearly all of the 512 MB with little in use: the first try of a job finds no
    /// room for one big list, the next one does.</summary>
    [Theory]
    [InlineData(RequestFlags.Preview, true)]
    [InlineData(RequestFlags.Preview, false)]
    [InlineData(RequestFlags.None, true)]
    public async Task A_site_that_runs_out_of_memory_is_tried_once_more_before_it_is_refused(RequestFlags flags, bool passes)
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron(includeChair: true);
        Ground(f, 50, 50);
        f.Services.Tasks = new PoolTasks();
        int tries = 0, failed = 0;
        try
        {
            // each job fails at its first try (or, the other time, at every one)
            BlueprintMemory.Trying.Value = () => { if (tries++ % 2 == 0 || !passes) { failed++; throw new OutOfMemoryException(); } };
            var r = await f.RunFlags("paste", flags, At(50, 30, 50));
            if (passes)
            {
                Assert.True(r.Ok, r.Text);
                Assert.True(failed >= 2, $"{failed} jobs were tried again");
                Assert.Equal(2 * failed, tries);
                return;
            }
            Assert.Equal((RefusalCode.TooLarge, "Paste needs more memory than is free now. Mark a smaller area, or do it in parts."), (r.Code, r.Text));
            Assert.Equal(2, tries);
        }
        finally { BlueprintMemory.Trying.Value = null; }
        Assert.Equal(0, f.World.SiteApplyCalls);
        BlueprintMemory.Trying.Value = null;
        Assert.True((await f.RunFlags("paste", flags, At(50, 30, 50))).Ok);
    }

    [Fact]
    public async Task One_site_preview_asks_once_which_objects_are_in_the_way()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        Ground(f, 50, 50);
        int before = f.Props.OverlapCalls;
        Assert.True((await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50))).Ok);
        Assert.Equal(before + 1, f.Props.OverlapCalls);
        // With an object in the way it is still one question, and the refusal names the object.
        var id = new EntityId(77);
        f.Props.Live[id] = SitePropsBackendFake.MakeProp(id, SitePropsBackendFake.ChestGuid, "Prop_StorageChest", new(26.25, 15, 26.25));
        f.Props.Colliders[id] = new WorldAabb(new(26, 15, 26), new(26.5, 15.5, 26.5));
        var blocked = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        Assert.Equal(before + 2, f.Props.OverlapCalls);
        Assert.Equal(1, blocked.Data!.GetInt(SiteArgs.ResultBlocked));
        Assert.Equal("Occupied", blocked.Data.GetString(SiteArgs.ResultRefusalCode));
        Assert.Contains("Storage Chest", blocked.Data.GetString(SiteArgs.ResultRefusal));
        Assert.Equal(1, blocked.Data.GetInt(SiteArgs.ResultPropsRisk));
        Assert.False(blocked.Data.Has("preview.token"));
    }

    /// <summary>The guard as on a server: it and the site look at the same objects, and each question to Kiln counts.</summary>
    private sealed class SameWorld(SitePropsBackendFake props) : IGuardSource
    {
        public bool Available => true;
        public IEnumerable<(string? Name, CellBox Area, CellBox Inside, Func<BaseRight> Right)> Bases(EntityId player) => [];
        public IEnumerable<EntityId> Altars => [];
        public IReadOnlyList<PlacedProp> Props(CellBox box) => props.Query(box);
        public bool FindsBodies => true;
        public IReadOnlyList<PropGeometry> Overlapping(CellBox box) => props.OverlapsCollider(CornerOf(box.Min), CornerOf(box.End)).Matches;
        public bool MeasuresBodies => true;
        public WorldAabb? Body(EntityId entity) => props.MeasureCollider(entity);
        public InventoryContents? Contents(EntityId entity) => null;
        public Func<Guid, string>? FamilyOf => null;
        public WorldPosition CornerOf(CellPos c) => new(c.X * .5, c.Y * .5, c.Z * .5);
        public IReadOnlyList<ProtectionZone> Zones => [];
        public ProtectionZone? DeniedAt(EntityId player, WorldPosition at) => null;
    }

    /// <summary>What stands right on top of the site isn't in it, but it keeps the ground it stands on.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_site_keeps_the_ground_under_an_altar_on_top_of_it(bool measured)
    {
        var f = new SiteFixture(guard: props => new KilnWorldGuard(new SameWorld(props)));
        await f.CopyCottageWithYardApron();
        f.World.Cells[new(12, 23, 12)] = Voxel.Of(Dirt, 100); // a thin patch of ground in the roof
        Assert.True((await f.Run("copy")).Ok);
        Ground(f, 50, 50);
        var id = new EntityId(78);
        CellPos under = new(52, 33, 52);
        void Stand(double foot)
        {
            f.Props.Live[id] = SitePropsBackendFake.MakeProp(id, SitePropsBackendFake.ChairGuid, "Prop_FlameAltar", new(26.25, foot, 26.25));
            if (measured) f.Props.Colliders[id] = new WorldAabb(new(26.05, foot, 26.05), new(26.45, foot + .5, 26.45));
        }

        // The patch replaces solid ground: some of it goes.
        f.World.Cells[under] = Voxel.Of(Dirt);
        Stand(17.02);
        int calls = f.Props.OverlapCalls;
        var blocked = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        Assert.Equal(calls + 1, f.Props.OverlapCalls);
        Assert.Contains("Flame Altar", blocked.Data!.GetString(SiteArgs.ResultRefusal));
        Assert.False(blocked.Data.Has("preview.token"));
        var refused = await f.Run("paste", At(50, 30, 50));
        Assert.Equal(RefusalCode.Protected, refused.Code);
        Assert.Contains("Flame Altar", refused.Text);
        Assert.Empty(f.World.Written);

        // On a shelf of its own it isn't on the site.
        Stand(17.5);
        Assert.True((await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50))).Data!.Has("preview.token"));

        // The patch fills a hollow up under it: nothing goes. Taking it back leaves the altar the ground it had, but not one that came since.
        f.World.Cells[under] = Voxel.Of(Dirt, 50);
        Stand(17.02);
        var preview = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        var built = await f.Run("paste", [.. At(50, 30, 50), $"preview.token={preview.Data!.GetString("preview.token")}"]);
        Assert.True(built.Ok, built.Text);
        f.Props.Live.Remove(id); f.Props.Colliders.Remove(id);
        id = new EntityId(79);
        Stand(17.02);
        Assert.Equal(RefusalCode.Protected, (await f.Run("undo")).Code);
        f.Props.Live.Remove(id); f.Props.Colliders.Remove(id);
        id = new EntityId(78);
        Stand(17.02);
        var back = await f.Run("undo");
        Assert.True(back.Ok, back.Text);
        Assert.Equal(Voxel.Of(Dirt, 50), f.World.Cells[under]);
        Assert.True((await f.Run("redo")).Ok); // that only puts it there again
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_check_for_protected_objects_uses_the_same_answer(bool offTick)
    {
        var f = new SiteFixture(guard: props => new KilnWorldGuard(new SameWorld(props)));
        await f.CopyCottageWithYardApron();
        Ground(f, 50, 50);
        f.World.OffTickPlans = offTick;
        // Kiln.Build's own planner asks once itself.
        int planner = offTick ? 0 : 1, before = f.Props.OverlapCalls;
        var clear = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        Assert.Equal(1, clear.Data!.GetInt(SiteArgs.ResultOk));
        Assert.Equal(before + 1 + planner, f.Props.OverlapCalls);

        // An altar that stands beside the site and reaches into it.
        var id = new EntityId(78);
        f.Props.Live[id] = SitePropsBackendFake.MakeProp(id, SitePropsBackendFake.ChairGuid, "Prop_FlameAltar", new(29, 15, 26.25));
        f.Props.Colliders[id] = new WorldAabb(new(26, 15, 26), new(30, 15.5, 26.5));
        before = f.Props.OverlapCalls;
        var blocked = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        Assert.Contains("Flame Altar", blocked.Data!.GetString(SiteArgs.ResultRefusal));
        Assert.Equal(1, blocked.Data.GetInt(SiteArgs.ResultBlocked));
        Assert.InRange(f.Props.OverlapCalls - before, 1, 1 + planner);
        Assert.Equal(0, f.Props.MeasureCalls);

        // Applying looks at the world as it is then, whatever the preview saw.
        f.Props.Live.Remove(id); f.Props.Colliders.Remove(id, out var body);
        var preview = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        f.Props.Live[id] = SitePropsBackendFake.MakeProp(id, SitePropsBackendFake.ChairGuid, "Prop_FlameAltar", new(29, 15, 26.25));
        f.Props.Colliders[id] = body!;
        var applied = await f.Run("paste", [.. At(50, 30, 50), $"preview.token={preview.Data!.GetString("preview.token")}"]);
        Assert.False(applied.Ok);
        Assert.Contains("Flame Altar", applied.Text);
    }

    [Fact]
    public async Task A_preview_near_a_protected_place_or_with_direct_reads_off_is_still_answered_by_Kiln()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        Ground(f, 50, 50);
        f.World.DeniedZone = new CellBox(50, 30, 50, 5, 5, 5);
        var denied = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        Assert.Equal((1, 1), (f.World.SitePlanCalls, denied.Data!.GetInt(SiteArgs.ResultBlocked)));
        Assert.Equal("It reaches into a protected area.", denied.Data.GetString(SiteArgs.ResultRefusal));
        f.World.DeniedZone = null;
        f.World.OffTickPlans = false;
        var plain = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        Assert.Equal((2, 1), (f.World.SitePlanCalls, plain.Data!.GetInt(SiteArgs.ResultOk)));
    }

    [Fact]
    public async Task A_previewed_site_is_applied_only_while_the_place_is_the_same()
    {
        foreach (bool changed in (bool[])[false, true])
        {
            var f = new SiteFixture();
            await f.CopyCottageWithYardApron(includeChair: true);
            Ground(f, 50, 50);
            var preview = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
            string token = preview.Data!.GetString("preview.token");
            Assert.NotEqual("", token);
            if (changed) f.World.Cells[new CellPos(52, 31, 52)] = Voxel.Of(Dirt);
            var applied = await f.Run("paste", [.. At(50, 30, 50), $"preview.token={token}"]);
            Assert.Equal(!changed, applied.Ok);
            Assert.Equal(changed ? 0 : 1, f.Props.Placements.Count);
        }
    }

    [Fact]
    public async Task A_Blueprint_with_objects_from_a_file_fits_a_site()
    {
        // UXB-10: a file's own numbers aren't trusted, so the server measures each kind of object itself.
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron(includeChair: true);
        ForgetRooms(f);
        f.Props.Rooms[SitePropsBackendFake.ChairGuid] = (new Vector3(-0.15f, 0, -0.15f), new Vector3(0.15f, 0.45f, 0.15f));
        Ground(f, 50, 50);
        var preview = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(1, preview.Data!.GetInt(SiteArgs.ResultOk));
        Assert.Equal(1, preview.Data.GetInt(SiteArgs.ResultProps));
        var applied = await f.Run("paste", [.. At(50, 30, 50), $"preview.token={preview.Data.GetString("preview.token")}"]);
        Assert.True(applied.Ok, applied.Text);
        Assert.Single(f.Props.Placements);
        Assert.True((await f.Run("undo")).Ok);
        Assert.Single(f.Props.Live); // the copied chair
    }

    [Fact]
    public async Task An_object_the_server_cant_measure_is_named_in_the_players_language()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron(includeChair: true);
        ForgetRooms(f);
        Ground(f, 50, 50);
        string Reason(OperationOutcome r) => r.Data!.GetString(SiteArgs.ResultRefusal);
        var english = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        Assert.Contains("Wooden Chair", Reason(english));
        Assert.DoesNotContain("PropBounds", Reason(english));
        f.Pipe.StateOf(Player).Language = "ko";
        var korean = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        Assert.Contains(Reason(korean), c => c is >= '가' and <= '힣');
        Assert.Contains("Wooden Chair", Reason(korean));
        // The game's data may only just have loaded: it is asked again.
        f.Pipe.StateOf(Player).Language = "";
        f.Props.Rooms[SitePropsBackendFake.ChairGuid] = (new Vector3(-0.15f, 0, -0.15f), new Vector3(0.15f, 0.45f, 0.15f));
        Assert.Equal(1, (await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50))).Data!.GetInt(SiteArgs.ResultOk));
    }

    [Fact]
    public async Task Every_reason_a_site_is_refused_for_is_said_in_the_players_language()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        Ground(f, 50, 50);
        f.Pipe.StateOf(Player).Language = "ko";
        foreach (string code in (string[])["Occupied", "Depth", "Uncertain", "Coverage", "Outside", "Unloaded", "Protected", "Changed", "History", "Size", "Write"])
        {
            f.World.CustomApplyOverride = _ => new SchematicSiteResult([], [], 0, new SiteConflict(code, "An internal note.", new CellPos(51, 30, 51)), []);
            var r = await f.Run("paste", At(50, 30, 50));
            Assert.False(r.Ok);
            Assert.DoesNotContain("internal note", r.Text);
            Assert.Contains(r.Text, c => c is >= '가' and <= '힣');
        }
    }

    [Theory]
    [InlineData("a streaming cell of the box is not loaded", "Wait a moment or go closer, then try again")]
    [InlineData("some props' collider extents are unknown", "can't check every object that stands around here")]
    public async Task A_site_Kiln_cannot_check_says_why_and_its_preview_does_not_ask_twice(string kilns, string said)
    {
        // The lab, 12-22: "Leave objects out" for a building without any, after two searches and a plan in one tick of two seconds.
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        Ground(f, 50, 50);
        f.Props.Unfinished = kilns;
        int before = f.Props.OverlapCalls;
        var preview = await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50));
        Assert.Equal(before + 1, f.Props.OverlapCalls);
        Assert.Equal(0, f.World.SitePlanCalls);
        Assert.Equal(1, preview.Data!.GetInt(SiteArgs.ResultBlocked));
        Assert.Equal("Coverage", preview.Data.GetString(SiteArgs.ResultRefusalCode));
        Assert.Contains(said, preview.Data.GetString(SiteArgs.ResultRefusal));
        var enter = await f.Run("paste", At(50, 30, 50));
        Assert.False(enter.Ok);
        Assert.Contains(said, enter.Text);
        // What is known to stand in the way is named first.
        var id = new EntityId(77);
        f.Props.Live[id] = SitePropsBackendFake.MakeProp(id, SitePropsBackendFake.ChestGuid, "Prop_StorageChest", new(26.25, 15, 26.25));
        f.Props.Colliders[id] = new WorldAabb(new(26, 15, 26), new(26.5, 15.5, 26.5));
        Assert.Contains("Storage Chest", (await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50))).Data!.GetString(SiteArgs.ResultRefusal));
        // Looked at in full again: it goes.
        f.Props.Live.Remove(id);
        f.Props.Unfinished = null;
        Assert.Equal(1, (await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50))).Data!.GetInt(SiteArgs.ResultOk));
    }

    [Fact]
    public async Task Enter_says_that_a_place_is_still_loading_as_its_preview_does()
    {
        const string Kilns = "a prop's parts could not be followed", Wait = "Wait a moment or go closer", Never = "can't check every object";
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        Ground(f, 50, 50);
        f.World.CoverageReason = Kilns;
        foreach (var (search, said) in new[] { (Kilns + "; it may be not loaded yet", Wait), (Kilns, Never) })
        {
            f.Props.Unfinished = search;
            foreach (bool offTick in new[] { true, false }) // a preview Kiln.Build plans, too
            {
                f.World.OffTickPlans = offTick;
                Assert.Contains(said, (await f.RunFlags("paste", RequestFlags.Preview, At(50, 30, 50))).Data!.GetString(SiteArgs.ResultRefusal));
            }
            var enter = await f.Run("paste", At(50, 30, 50));
            Assert.False(enter.Ok);
            Assert.Contains(said, enter.Text);
        }
    }

    [Fact]
    public async Task A_building_too_big_for_one_step_with_its_supports_says_so()
    {
        // 160 x 96 x 260 cells grew to 160 x 101 x 260: "The server refused it here. Its log says why." (lab, 12-22)
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        Ground(f, 50, 50);
        f.World.CustomApplyOverride = _ => new SchematicSiteResult([], [], 0, new SiteConflict("Size", "cell box is empty or too big"), []);
        var r = await f.Run("paste", At(50, 30, 50));
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Contains("4,194,304 cells at most, and 4,096 along one side", r.Text);
    }

    [Fact]
    public async Task A_site_write_that_breaks_off_says_what_stands()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        Ground(f, 50, 50);
        f.World.AfterApply = () => throw new BuildException("the server is going away");
        var r = await f.Run("paste", At(50, 30, 50));
        Assert.DoesNotContain("Nothing was changed", r.Text);
        Assert.StartsWith("Stopped partway", r.Text);
        Assert.NotEqual(0, r.JournalId);
        Assert.True((await f.Run("undo")).Ok);
        Assert.Equal(Voxel.Air, f.World.Cells.GetValueOrDefault(new CellPos(51, 30, 51)));
    }
}
