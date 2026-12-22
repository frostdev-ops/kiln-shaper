using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tools;
using Xunit;
using CoreCell = KilnShaper.Core.Cell;
using SCellBox = KilnShaper.Core.CellBox;
using SCellPos = KilnShaper.Core.CellPos;
using SCellVolume = KilnShaper.Core.CellVolume;
using SinglePattern = KilnShaper.Core.Patterns.SinglePattern;

namespace KilnShaper.Tests;

/// <summary>s1-tools item 3: <c>//fill &lt;material&gt; &lt;radius&gt; [depth]</c>, a bounded flood fill from the player's feet
/// that fills the air below the level they stand on.</summary>
public sealed class ToolsFillTests
{
    private const byte Dirt = 5, Sand = 7;
    private static readonly CoreCell Ground = CoreCell.Of(Dirt);

    // ---- the flood (pure) ----

    /// <summary>Solid ground below y=0 in a box around the origin, with the given cells dug out.</summary>
    private static SCellVolume Terrain(SCellBox box, Func<int, int, int, bool> dug)
    {
        var cells = new CoreCell[box.Count];
        for (int z = 0; z < box.SizeZ; z++)
        for (int y = 0; y < box.SizeY; y++)
        for (int x = 0; x < box.SizeX; x++)
        {
            int wx = box.X + x, wy = box.Y + y, wz = box.Z + z;
            cells[box.Index(x, y, z)] = wy < 0 && !dug(wx, wy, wz) ? Ground : CoreCell.Air;
        }
        return new SCellVolume(box, cells);
    }

    private static FloodResult Flood(SCellVolume v, int radius, int depth, long max = long.MaxValue) =>
        FloodFill.Run(v, new SCellPos(0, 0, 0), radius, depth, new SinglePattern(CoreCell.Of(Sand)), max);

    [Fact]
    public void It_fills_the_pit_up_to_the_level_below_the_feet_and_nothing_else()
    {
        var box = FloodFill.Bounds(new SCellPos(0, 0, 0), 6, 6);
        // a 3-deep pit two cells across, beside the player
        var v = Terrain(box, (x, y, z) => x is >= 2 and <= 3 && z is >= 0 and <= 1 && y >= -3);
        var r = Flood(v, 6, 6);
        Assert.False(r.TooMany);
        Assert.False(r.StartBlocked);
        Assert.Equal(2 * 2 * 3, r.Changes.Count);
        Assert.All(r.Changes, c =>
        {
            Assert.True(c.Before.IsAir);
            Assert.Equal(CoreCell.Of(Sand), c.After);
            Assert.InRange(c.Position.Y, -3, -1); // never at the feet's level
        });
    }

    [Fact]
    public void A_canceled_fill_stops_looking()
    {
        var v = Terrain(FloodFill.Bounds(new SCellPos(0, 0, 0), 4, 2), (_, _, _) => true);
        Assert.Throws<OperationCanceledException>(() => FloodFill.Run(v, new SCellPos(0, 0, 0), 4, 2, new SinglePattern(CoreCell.Of(Sand)), long.MaxValue, new CancellationToken(true)));
    }

    [Fact]
    public void It_stays_inside_the_radius_and_the_depth()
    {
        var box = FloodFill.Bounds(new SCellPos(0, 0, 0), 4, 2);
        Assert.Equal(new SCellBox(-4, -2, -4, 9, 3, 9), box);
        // everything below is a big open hole
        var v = Terrain(box, (_, _, _) => true);
        var r = Flood(v, 4, 2);
        Assert.NotEmpty(r.Changes);
        Assert.All(r.Changes, c =>
        {
            Assert.True(c.Position.X * c.Position.X + c.Position.Z * c.Position.Z <= 4 * 4 + 4, $"{c.Position} is outside the radius");
            Assert.InRange(c.Position.Y, -2, -1);
        });
        // a full disc, two layers
        int disc = 0;
        for (int x = -4; x <= 4; x++)
        for (int z = -4; z <= 4; z++)
            if (FloodFill.InRadius(x, z, 4)) disc++;
        Assert.Equal(disc * 2, r.Changes.Count);
    }

    [Fact]
    public void A_basin_open_to_the_side_does_not_leak_past_the_radius()
    {
        // a pit with a trench running far east at the bottom; the read box is the fill's own bounds
        var box = FloodFill.Bounds(new SCellPos(0, 0, 0), 5, 5);
        var wide = new SCellBox(box.X, box.Y, box.Z, box.SizeX + 60, box.SizeY, box.SizeZ);
        var v = Terrain(wide, (x, y, z) => (x is >= -1 and <= 1 && z is >= -1 and <= 1 && y >= -2) || (y == -2 && z == 0 && x >= 0));
        var r = Flood(v, 5, 5);
        Assert.NotEmpty(r.Changes);
        Assert.All(r.Changes, c => Assert.True(FloodFill.InRadius(c.Position.X, c.Position.Z, 5), $"{c.Position} leaked"));
        Assert.DoesNotContain(r.Changes, c => c.Position.X > 5);
        Assert.Equal(9 * 2 + 4, r.Changes.Count); // the pit (3×3×2) and the trench east of it inside the radius (x 2..5 at y -2)
    }

    [Fact]
    public void It_never_climbs_into_a_pocket_above_a_tunnel()
    {
        var box = FloodFill.Bounds(new SCellPos(0, 0, 0), 4, 5);
        // a shaft down to y=-4, a tunnel east to x=3, and a pocket at (3,-3,0) reachable only by going up
        var v = Terrain(box, (x, y, z) => (x == 0 && z == 0 && y >= -4) || (y == -4 && z == 0 && x is >= 0 and <= 3) || (x == 3 && y == -3 && z == 0));
        var r = Flood(v, 4, 5);
        Assert.DoesNotContain(r.Changes, c => c.Position == new SCellPos(3, -3, 0));
        Assert.Contains(r.Changes, c => c.Position == new SCellPos(3, -4, 0));
        Assert.Equal(4 + 3, r.Changes.Count);
    }

    [Fact]
    public void It_stops_at_the_cap_and_says_so()
    {
        var box = FloodFill.Bounds(new SCellPos(0, 0, 0), 6, 3);
        var v = Terrain(box, (_, _, _) => true);
        var r = Flood(v, 6, 3, max: 20);
        Assert.True(r.TooMany);
        Assert.Empty(r.Changes);
        Assert.False(Flood(v, 6, 3).TooMany);
    }

    [Fact]
    public void A_start_inside_something_solid_is_refused()
    {
        var box = FloodFill.Bounds(new SCellPos(0, 0, 0), 2, 2);
        var cells = new CoreCell[box.Count];
        Array.Fill(cells, Ground);
        Assert.True(Flood(new SCellVolume(box, cells), 2, 2).StartBlocked);
    }

    // ---- the operation ----

    private static readonly EntityId Root = new(5), Ada = new(3);
    private readonly FakeWorld world = new() { ApplyEdits = true };
    private readonly FakeLocator locator = new();
    private readonly FakePermissions perms = new();
    private readonly FakeReplies replies = new();
    private readonly ShaperServerSettings settings = new();
    private RequestPipeline? pipe;
    private uint nextId = 1;

    private RequestPipeline Pipe()
    {
        if (pipe is not null) return pipe;
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), locator, () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        perms.Grant(Root, ShaperNodes.Admin);
        perms.Grant(Ada, ShaperNodes.Use);
        return pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies);
    }

    /// <summary>Ground below y=0 from -8 to 8, with a 2×2×3 pit at x 2..3, z 0..1; the player stands at the origin.</summary>
    private void PitWorld(EntityId who)
    {
        for (int x = -8; x <= 8; x++)
        for (int z = -8; z <= 8; z++)
        for (int y = -6; y < 0; y++)
            if (!(x is >= 2 and <= 3 && z is >= 0 and <= 1 && y >= -3))
                world.Cells[new CellPos(x, y, z)] = Voxel.Of(Dirt, 255);
        locator.Positions[who.Value] = new WorldPosition(0.25, 0.0, 0.25);
    }

    private Task<OperationOutcome> Fill(EntityId who, RequestFlags flags, params string[] words)
    {
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, "fill", false, out var error) ?? throw new InvalidOperationException(error);
        return Pipe().Submit(new ShaperCaller(who, "p", 0, true), new ShaperRequest(nextId++, p.Op, null, p.Args, flags | p.Flags, 7));
    }

    [Fact]
    public async Task Fill_writes_the_pit_in_one_job_and_answers_in_plain_words()
    {
        PitWorld(Root);
        var r = await Fill(Root, RequestFlags.None, "5", "6");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Filled 12 cells. //undo takes it back.", r.Text);
        Assert.Single(world.Jobs);
        Assert.Equal(12, world.Written.Count);
        Assert.All(world.Written, kv =>
        {
            Assert.InRange(kv.Key.Y, -3, -1);
            Assert.Equal(Dirt, kv.Value.Material);
        });
    }

    [Fact]
    public async Task Fill_offers_no_undo_where_undo_is_off()
    {
        settings.HistoryEntries = 0;
        PitWorld(Root);
        var r = await Fill(Root, RequestFlags.None, "5", "6");
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("Filled 12 cells.", r.Text);
        Assert.DoesNotContain("undo", r.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Fill_takes_building_materials_and_leaves_cells_that_changed_since_the_read()
    {
        PitWorld(Root);
        world.BeforeJob = () => world.Cells[new CellPos(2, -1, 0)] = Voxel.Of(Dirt, 255); // filled by someone else meanwhile
        var r = await Fill(Root, RequestFlags.None, "200", "6");
        Assert.True(r.Ok, r.Text);
        Assert.Single(world.Jobs);
        Assert.Equal(11, world.Written.Count);
        Assert.All(world.Written, kv => Assert.Equal(200, kv.Value.Material));
        Assert.Equal(Dirt, world.Cells[new CellPos(2, -1, 0)].Material);
    }

    [Fact]
    public async Task The_preview_is_what_the_fill_does_and_changes_nothing()
    {
        PitWorld(Root);
        var before = new Dictionary<CellPos, Voxel>(world.Cells);
        var preview = await Fill(Root, RequestFlags.Preview, "5", "6", "3");
        Assert.True(preview.Ok, preview.Text);
        Assert.Empty(world.Jobs);
        Assert.Equal(before, world.Cells);
        Assert.NotEmpty(replies.Previews);
        var apply = await Fill(Root, RequestFlags.None, "5", "6", "3");
        Assert.True(apply.Ok, apply.Text);
        Assert.Equal(preview.Data!.GetInt("cells"), world.Written.Count);
        Assert.Equal(preview.Data.Get("box"), apply.Data!.Get("box"));
    }

    [Fact]
    public async Task Fill_is_capped_by_the_player_s_cells_and_the_read_limit()
    {
        PitWorld(Ada);
        for (int x = -5; x <= 5; x++) // a pit of 605 cells
        for (int z = -5; z <= 5; z++)
        for (int y = -5; y < 0; y++)
            world.Cells.Remove(new CellPos(x, y, z));
        settings.Builder.MaxSelectionCells = settings.Trusted.MaxSelectionCells = settings.Limited.MaxSelectionCells = 300;
        var r = await Fill(Ada, RequestFlags.None, "5", "6");
        Assert.False(r.Ok);
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Contains("up to 300 cells", r.Text);
        Assert.Empty(world.Jobs);

        PitWorld(Root);
        // A world without direct cells writes a fill as one Kiln.Build job, which takes up to 4,194,304 cells.
        var huge = await Fill(Root, RequestFlags.None, "5", "200", "200");
        Assert.False(huge.Ok);
        Assert.Equal(RefusalCode.TooLarge, huge.Code);
        Assert.Contains("smaller radius", huge.Text);
    }

    // A size limit covers what the fill looks through, not only what it fills.
    [Fact]
    public async Task With_a_size_limit_a_fill_reads_no_more_than_a_few_times_the_limit()
    {
        PitWorld(Ada);
        settings.Builder.MaxSelectionCells = settings.Trusted.MaxSelectionCells = settings.Limited.MaxSelectionCells = 1_000;
        var r = await Fill(Ada, RequestFlags.None, "5", "60", "40");
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Contains("smaller radius", r.Text);
        Assert.InRange(world.Reads.Sum(b => b.Count), 0, Most);
        // A normal fill still works, and without a limit nothing changes.
        Assert.True((await Fill(Ada, RequestFlags.Preview, "5", "6")).Ok);
        settings.Builder.MaxSelectionCells = settings.Trusted.MaxSelectionCells = settings.Limited.MaxSelectionCells = 0;
        Assert.True((await Fill(Ada, RequestFlags.Preview, "5", "60", "40")).Ok);
    }

    // A generous radius and depth over a small hole still work with a size limit: the fill looks down only as far as the hole goes.
    [Theory]
    [InlineData(3)] // the first look is enough
    [InlineData(4)] // the hole ends right where the first look does
    [InlineData(6)] // needs a second look
    public async Task With_a_size_limit_a_fill_looks_down_only_as_far_as_the_hole_goes(int deep)
    {
        WideGround(deep);
        var r = await Fill(Ada, RequestFlags.None, "7", "8", "60");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(2 * 2 * deep, world.Cells.Count(c => c.Value.Material == Sand));
        Assert.InRange(world.Reads.Sum(b => b.Count), 1, Most);
        Assert.Single(world.Jobs);
    }

    // The world's cells begin at 0: a depth past that only looks at what is there.
    [Fact]
    public async Task A_fill_near_the_bottom_of_the_world_never_looks_below_it()
    {
        for (int x = -8; x <= 8; x++)
        for (int z = -8; z <= 8; z++)
        for (int y = 0; y < 5; y++)
            if (!(x is >= 2 and <= 3 && z is >= 0 and <= 1 && y >= 2))
                world.Cells[new CellPos(x, y, z)] = Voxel.Of(Dirt, 255);
        locator.Positions[Root.Value] = new WorldPosition(0.25, 2.5, 0.25); // stands on level 5
        var r = await Fill(Root, RequestFlags.None, "7", "8", "60");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(2 * 2 * 3, world.Cells.Count(c => c.Value.Material == Sand));
        Assert.All(world.Reads, b => Assert.True(b.Y >= 0, b.ToString()));
    }

    [Fact]
    public async Task With_a_size_limit_a_hole_too_deep_to_look_through_is_refused()
    {
        WideGround(30);
        var r = await Fill(Ada, RequestFlags.None, "7", "8", "60");
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Contains("smaller radius", r.Text);
        Assert.InRange(world.Reads.Sum(b => b.Count), 1, Most);
        Assert.Empty(world.Jobs);
    }

    private const long Most = 1_000 * KilnShaper.Selections.SelectionLimits.SizeHeadroom;

    /// <summary>A size limit of 1,000 cells, and solid ground as wide and deep as a fill of radius 8 looks, with a 2×2 hole.</summary>
    private void WideGround(int deep)
    {
        settings.Builder.MaxSelectionCells = settings.Trusted.MaxSelectionCells = settings.Limited.MaxSelectionCells = 1_000;
        for (int x = -8; x <= 8; x++)
        for (int z = -8; z <= 8; z++)
        for (int y = -32; y < 0; y++)
            if (!(x is >= 2 and <= 3 && z is >= 0 and <= 1 && y >= -deep))
                world.Cells[new CellPos(x, y, z)] = Voxel.Of(Dirt, 255);
        locator.Positions[Ada.Value] = new WorldPosition(0.25, 0.0, 0.25);
    }

    [Fact]
    public async Task Fill_refuses_what_it_cannot_do_in_plain_words()
    {
        PitWorld(Root);
        Assert.Contains("radius", (await Fill(Root, RequestFlags.None, "5")).Text);
        Assert.Contains("isn't a material", (await Fill(Root, RequestFlags.None, "nothing-like-it", "4")).Text);
        Assert.Contains("not air", (await Fill(Root, RequestFlags.None, "air", "4")).Text);
        // fill water hands over to the water operation (s4-water); with no water on this host it says which Kiln it needs
        Assert.Equal(KilnShaper.Server.ShaperKilnVersion.WaterNeeds, (await Fill(Root, RequestFlags.None, "water", "4")).Text);
        locator.Positions.Remove(Root.Value);
        Assert.Contains("where you are", (await Fill(Root, RequestFlags.None, "5", "4")).Text);
        locator.Positions[Root.Value] = new WorldPosition(4.25, -1.0, 4.25); // inside the ground
        Assert.Contains("solid", (await Fill(Root, RequestFlags.None, "5", "4")).Text);
        locator.Positions[Root.Value] = new WorldPosition(-3.0, 0.0, -3.0); // no hole within one cell
        Assert.Contains("no hole", (await Fill(Root, RequestFlags.None, "5", "1")).Text);
        Assert.Empty(world.Jobs);
    }

    [Fact]
    public async Task Set_water_hands_over_to_the_water_operation_and_never_writes_cells()
    {
        Pipe();
        Assert.True((await Run(Root, "pos1", "0,0,0")).Ok);
        Assert.True((await Run(Root, "pos2", "1,1,1")).Ok);
        var r = await Run(Root, "set", "water");
        Assert.False(r.Ok);
        Assert.Equal(KilnShaper.Server.ShaperKilnVersion.WaterNeeds, r.Text); // no Kiln.Water on this host
        Assert.Equal(KernelArgs.NoWater, (await Run(Root, "set", "water:1,sand:1")).Text);
        Assert.Empty(world.Jobs);
    }

    private Task<OperationOutcome> Run(EntityId who, string op, params string[] words)
    {
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return Pipe().Submit(new ShaperCaller(who, "p", 0, true), new ShaperRequest(nextId++, p.Op, null, p.Args, p.Flags, 7));
    }
}
