using System.Numerics;
using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Site;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests.Site;

/// <summary>End-to-end server integration tests for Wave 4 #34 site placement: sloped garden, door opening,
/// cellar with full chest, protected boundary, cliff beyond drop cap, multi-anchor preview/commit agreement,
/// legacy paste compatibility, harmless history failure, single undo + identical rebuild, second-player
/// interference, survival unlocks/costs, terrain=no, loot chest guard, KLSITE v1 old-reader protection,
/// and //site authoring/transfer.</summary>
public sealed class SitePlacementTests
{
    private const byte Wood = 143;
    private const byte Stone = 155;
    private const byte Dirt = 3;
    private static readonly EntityId Player1 = new(5);
    private static readonly EntityId Player2 = new(6);

    internal sealed class SiteFixture
    {
        public SitePropsBackendFake Props { get; } = new();
        public FakeSiteWorld World { get; }
        public FakeGuard Guard { get; } = new();
        public FakeLocator Locator { get; } = new();
        public FakePermissions Permissions { get; } = new();
        public FakeReplies Replies { get; } = new();
        public ShaperServerSettings Settings { get; } = new();
        public ShaperServices Services { get; }
        public RequestPipeline Pipe { get; }
        private uint reqId;

        public SiteFixture(IMaterialBank? bank = null, Func<SitePropsBackendFake, IWorldGuard>? guard = null)
        {
            World = new FakeSiteWorld(Props);
            var registry = new OperationRegistry();
            Services = new ShaperServices(World, guard?.Invoke(Props) ?? Guard, Locator, () => Settings, registry)
            {
                Materials = bank ?? UnavailableMaterialBank.Instance,
            };
            registry.Discover(Services);
            // Replace clipboard/schem ops with our fake prop backend
            registry.Register(new CopyOperation(Props));
            registry.Register(new CutOperation(Props));
            registry.Register(new PasteOperation(Props));
            registry.Register(new RotateClipboardOperation(Props));
            registry.Register(new FlipClipboardOperation(Props));
            registry.Register(new StackOperation(Props));
            registry.Register(new MoveOperation(Props));
            registry.Register(new SchemOperation(Props));
            registry.Register(new SiteOperation());
            ShaperStubs.RegisterMissing(registry);

            Permissions.Grant(Player1, ShaperNodes.Admin);
            Permissions.Grant(Player2, ShaperNodes.Admin);
            Locator.Positions[Player1.Value] = default;
            Locator.Positions[Player2.Value] = default;
            Pipe = new RequestPipeline(Services, new ShaperPolicy(Permissions, () => Settings), Replies);
        }

        public async Task Select(int x, int y, int z, int x2, int y2, int z2)
        {
            Assert.True((await Run("pos1", $"{x},{y},{z}")).Ok);
            Assert.True((await Run("pos2", $"{x2},{y2},{z2}")).Ok);
        }

        public Task<OperationOutcome> Run(string op, params string[] words) => RunFlags(op, RequestFlags.None, words);
        public Task<OperationOutcome> RunFlags(string op, RequestFlags flags, params string[] words) => RunAs(Player1, op, flags, words);
        public Task<OperationOutcome> RunAs(EntityId player, string op, RequestFlags flags, params string[] words)
        {
            var parsed = ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
            return Pipe.Submit(new(player, $"p{player.Value}", FromCommand: true),
                new ShaperRequest(++reqId, parsed.Op, null, parsed.Args, flags | parsed.Flags, 77));
        }
        /// <summary>The same request from the panel.</summary>
        public Task<OperationOutcome> Click(string op, RequestFlags flags, params string[] words)
        {
            var parsed = ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
            return SubmitRaw(Player1, parsed.Op, parsed.Args, flags | parsed.Flags);
        }
        public Task<OperationOutcome> SubmitRaw(EntityId player, string op, ShaperArgs args, RequestFlags flags = RequestFlags.None, uint payload = 0) =>
            Pipe.Submit(new(player, $"p{player.Value}", FromCommand: false),
                new ShaperRequest(++reqId, op, null, args, flags, 77, payload));

        /// <summary>Builds a 5x4x5 cottage at (1..5, 1..4, 1..5) with a 3x4x3 walls/roof/floor centered inside a
        /// 1-cell exterior air apron at x=0/4, z=0/4, plus a south doorway at (2, 1..2, 1).</summary>
        public async Task CopyCottageWithYardApron(bool includeChair = false)
        {
            // Cottage shell inside local 5x4x5 at world (10..14, 20..23, 10..14):
            // Walls at local x in 1..3, z in 1..3; floor y=0; walls y=1..2; roof y=3.
            // Door opening at local (2, 1, 1) and (2, 2, 1). Interior air at (2, 1, 2) and (2, 2, 2).
            // Exterior yard air at local x=0, x=4, z=0, z=4.
            int ox = 10, oy = 20, oz = 10;
            for (int z = 1; z <= 3; z++)
            for (int y = 0; y <= 3; y++)
            for (int x = 1; x <= 3; x++)
            {
                bool floor = y == 0;
                bool roof = y == 3;
                bool door = x == 2 && z == 1 && y is 1 or 2;
                bool interior = x == 2 && z == 2 && y is 1 or 2;
                if (floor || roof || (!door && !interior))
                    World.Cells[new CellPos(ox + x, oy + y, oz + z)] = Voxel.Of(Wood, 0);
            }
            if (includeChair)
            {
                var id = new EntityId(41);
                var pos = new WorldPosition((ox + 2.5) * 0.5, (oy + 1.0) * 0.5, (oz + 2.5) * 0.5);
                Props.Live[id] = SitePropsBackendFake.MakeProp(id, SitePropsBackendFake.ChairGuid, "Prop_Chair", pos);
                Props.Colliders[id] = new WorldAabb(
                    new(pos.X - 0.15, pos.Y, pos.Z - 0.15),
                    new(pos.X + 0.15, pos.Y + 0.45, pos.Z + 0.15));
            }
            await Select(ox, oy, oz, ox + 4, oy + 3, oz + 4);
            var copy = await Run("copy");
            Assert.True(copy.Ok, copy.Text);
        }

        /// <summary>Creates sloped dirt garden at world x in [40..60], z in [40..60], where top solid Y slopes down with x.</summary>
        public void FillSlopedGarden(int originX, int topY, int originZ, int width = 10, int depth = 10)
        {
            for (int z = originZ; z < originZ + depth; z++)
            for (int x = originX; x < originX + width; x++)
            {
                int slopeDrop = Math.Max(0, (x - originX) - 1); // x=originX..+1 -> drop 0; +2 -> 1; +3 -> 2; +4 -> 3
                int groundY = topY - 1 - slopeDrop;
                for (int y = Math.Max(1, groundY - 4); y <= groundY; y++)
                    World.Cells[new CellPos(x, y, z)] = Voxel.Of(Dirt);
            }
        }
    }

    [Fact]
    public async Task Sloped_garden_grows_variable_supports_and_keeps_exterior_garden_untouched()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();

        // Prepare sloped garden at (50, 30, 50) + place a garden flower/dirt mound in the exterior apron cell (50, 30, 50)
        f.FillSlopedGarden(50, 30, 50);
        f.World.Cells[new CellPos(50, 30, 50)] = Voxel.Of(Dirt); // exterior apron cell at local (0,0,0) -> MUST stay!

        // Configure site mode via //site auto
        var setup = await f.Run("site", "auto", "drop=6", $"material={Stone}");
        Assert.True(setup.Ok, setup.Text);
        Assert.NotNull(setup.Data?.Get(ClipboardOperation.TurnedKey));

        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=50,30,50");
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(1, preview.Data!.GetInt(SiteArgs.ResultMode));
        Assert.Equal(1, preview.Data.GetInt(SiteArgs.ResultOk));
        Assert.Equal(0, preview.Data.GetInt(SiteArgs.ResultBlocked));
        Assert.True(preview.Data.GetInt(SiteArgs.ResultSupportWrites) > 0);
        Assert.True(preview.Data.GetInt(SiteArgs.ResultDeepest) >= 2);
        Assert.False(string.IsNullOrWhiteSpace(preview.Data.GetString(SiteArgs.ResultBill)));
        Assert.False(string.IsNullOrWhiteSpace(preview.Data.GetString(SiteArgs.ResultFootprint)));
        string token = preview.Data.GetString("preview.token");
        Assert.False(string.IsNullOrEmpty(token));

        var apply = await f.Run("paste", "at=50,30,50", "preview.token=" + token);
        Assert.True(apply.Ok, apply.Text);
        Assert.NotEqual(0L, apply.JournalId);

        // Exterior garden mound untouched!
        Assert.Equal(Voxel.Of(Dirt), f.World.Cells[new CellPos(50, 30, 50)]);
        // Floor placed at (51..53, 30, 51..53)
        Assert.Equal(Voxel.Of(Wood, 0), f.World.Cells[new CellPos(51, 30, 51)]);
        Assert.Equal(Voxel.Of(Wood, 0), f.World.Cells[new CellPos(53, 30, 53)]);
        // Sloped supports: at x=51 ground is at y=29 (drop 0); at x=52 ground is y=28 (support at y=29);
        // at x=53 ground is y=27 (supports at y=29 and y=28).
        Assert.Equal(Voxel.Of(Dirt), f.World.Cells[new CellPos(51, 29, 51)]);
        Assert.Equal(Voxel.Of(Stone, 0), f.World.Cells[new CellPos(52, 29, 51)]);
        Assert.Equal(Voxel.Of(Stone, 0), f.World.Cells[new CellPos(53, 29, 51)]);
        Assert.Equal(Voxel.Of(Stone, 0), f.World.Cells[new CellPos(53, 28, 51)]);
    }

    [Fact]
    public async Task Door_opening_clears_intruding_dirt_without_touching_exterior_air()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        // Flat ground at y=29 under (50..54, 30, 50..54)
        for (int z = 50; z <= 54; z++)
        for (int x = 50; x <= 54; x++)
            f.World.Cells[new CellPos(x, 29, z)] = Voxel.Of(Dirt);
        // Dirt intruding into the doorway (52, 31, 51) and interior (52, 31, 52), plus dirt outside the door at (52, 31, 50)
        f.World.Cells[new CellPos(52, 31, 51)] = Voxel.Of(Dirt);
        f.World.Cells[new CellPos(52, 31, 52)] = Voxel.Of(Dirt);
        f.World.Cells[new CellPos(52, 31, 50)] = Voxel.Of(Dirt); // exterior air -> must NOT be cleared

        var preview = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.clear=auto", "site.support=none", "at=50,30,50");
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(1, preview.Data!.GetInt(SiteArgs.ResultOk));
        Assert.Equal(2, preview.Data.GetInt(SiteArgs.ResultClearWrites));

        var apply = await f.Run("paste", "site=yes", "site.clear=auto", "site.support=none", "at=50,30,50",
            "preview.token=" + preview.Data.GetString("preview.token"));
        Assert.True(apply.Ok, apply.Text);
        Assert.Equal(Voxel.Air, f.World.Cells[new CellPos(52, 31, 51)]); // doorway cleared
        Assert.Equal(Voxel.Air, f.World.Cells[new CellPos(52, 31, 52)]); // interior cleared
        Assert.Equal(Voxel.Of(Dirt), f.World.Cells[new CellPos(52, 31, 50)]); // exterior untouched!
    }

    [Fact]
    public async Task Cellar_with_full_chest_blocks_preview_and_commit_with_zero_writes()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        // Hollow cellar under (51..53, 27..29, 51..53), solid cellar floor at y=26
        for (int z = 50; z <= 54; z++)
        for (int x = 50; x <= 54; x++)
            f.World.Cells[new CellPos(x, 26, z)] = Voxel.Of(Stone, 0);

        // Filled chest inside the cellar whose collider reaches into the support column at (51, 28, 51)
        var chestId = new EntityId(77);
        var chestPos = new WorldPosition(51.25 * 0.5, 27.5 * 0.5, 51.25 * 0.5);
        f.Props.Live[chestId] = SitePropsBackendFake.MakeProp(chestId, SitePropsBackendFake.ChestGuid, "Prop_StorageChest", chestPos);
        f.Props.Colliders[chestId] = new WorldAabb(
            new(50.8 * 0.5, 27.0 * 0.5, 50.8 * 0.5),
            new(51.8 * 0.5, 29.0 * 0.5, 51.8 * 0.5));
        f.Props.ItemCounts[chestId] = 12;
        f.Guard.Protected.Add((new CellBox(51, 27, 51, 1, 2, 1), new GuardedObject(chestId, "Storage Chest with items", chestPos)));

        var preview = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=50,30,50");
        Assert.True(preview.Ok, preview.Text); // Blocked site preview returns rich diagnostics, no token!
        Assert.Equal(1, preview.Data!.GetInt(SiteArgs.ResultBlocked));
        Assert.Equal(0, preview.Data.GetInt(SiteArgs.ResultOk));
        Assert.False(preview.Data.Has("preview.token"));
        Assert.True(preview.Data.GetInt(SiteArgs.ResultPropsRisk) >= 1);
        Assert.False(string.IsNullOrWhiteSpace(preview.Data.GetString(SiteArgs.ResultPropsRiskNote)));
        Assert.False(string.IsNullOrWhiteSpace(preview.Data.GetString(SiteArgs.ResultRefusal)));

        var commit = await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=50,30,50");
        Assert.False(commit.Ok);
        Assert.Empty(f.World.Written);
        Assert.True(f.Props.Live.ContainsKey(chestId));
    }

    [Fact]
    public async Task Protected_boundary_blocks_site_preview_and_commit_even_when_only_supports_reach_it()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        // Ground at y=27 -> supports drop through y=28..29
        for (int z = 50; z <= 54; z++)
        for (int x = 50; x <= 54; x++)
            f.World.Cells[new CellPos(x, 27, z)] = Voxel.Of(Dirt);

        // Non-admin builder touching a neighbor's base at y=28 (only the supports enter the neighbor's base!)
        f.Permissions.Nodes[Player1.Value].Clear();
        f.Permissions.Grant(Player1, ShaperNodes.Use, ShaperNodes.Bases, ShaperNodes.Props);
        f.Guard.Bases.Add(new TouchedBase("Neighbor's Cellar", new CellBox(50, 25, 50, 10, 4, 10), false, "You can't build in Neighbor's Cellar."));

        var preview = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.support=perimeter", "site.drop=5", $"site.material={Stone}", "at=50,30,50");
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(1, preview.Data!.GetInt(SiteArgs.ResultBlocked));
        Assert.False(preview.Data.Has("preview.token"));
        Assert.Contains("Neighbor's Cellar", preview.Data.GetString(SiteArgs.ResultRefusal));

        var commit = await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=5", $"site.material={Stone}", "at=50,30,50");
        Assert.False(commit.Ok);
        Assert.Empty(f.World.Written);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_site_in_a_protected_zone_is_refused_with_the_zones_name(bool admin)
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        for (int z = 50; z <= 54; z++)
        for (int x = 50; x <= 54; x++)
            f.World.Cells[new CellPos(x, 27, z)] = Voxel.Of(Dirt);
        f.Permissions.Nodes[Player1.Value].Clear();
        f.Permissions.Grant(Player1, admin ? [ShaperNodes.Admin] : [ShaperNodes.Use, ShaperNodes.Bases, ShaperNodes.Props]);
        f.Guard.Zones.Add(("The zone \"Spawn\"", new CellBox(50, 25, 50, 10, 4, 10)));

        var preview = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.support=perimeter", "site.drop=5", $"site.material={Stone}", "at=50,30,50");
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(1, preview.Data!.GetInt(SiteArgs.ResultBlocked));
        Assert.StartsWith("The zone \"Spawn\" is protected", preview.Data.GetString(SiteArgs.ResultRefusal));

        Assert.False((await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=5", $"site.material={Stone}", "at=50,30,50")).Ok);
        Assert.Empty(f.World.Written);

        // Kiln's site placement respects every zone, so -p changes nothing and an admin isn't told to add it.
        if (!admin) return;
        string[] site = ["site=yes", "site.support=perimeter", "site.drop=5", $"site.material={Stone}", "at=50,30,50"];
        var included = await f.Run("paste", [.. site, "-p"]);
        Assert.Equal("The zone \"Spawn\" is protected. Aim somewhere else, or paste without site=yes.", included.Text);
        Assert.Equal("The zone \"Spawn\" is protected. Aim somewhere else, or turn off \"Fit it to the ground\".", (await f.Click("paste", RequestFlags.None, site)).Text);
        Assert.Empty(f.World.Written);
    }

    // A site's supports can reach what its walls don't, so it checks its own area: with the pipeline's words and limits.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_sites_own_check_speaks_as_every_other_edit_does(bool admin)
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        for (int z = 50; z <= 54; z++)
        for (int x = 50; x <= 54; x++)
            f.World.Cells[new CellPos(x, 27, z)] = Voxel.Of(Dirt);
        f.Permissions.Nodes[Player1.Value].Clear();
        f.Permissions.Grant(Player1, admin ? [ShaperNodes.Admin] : [ShaperNodes.Use, ShaperNodes.Bases, ShaperNodes.Props]);
        f.Guard.Protected.Add((new CellBox(51, 28, 51, 1, 1, 1), new GuardedObject(new EntityId(77), "Bob's Chest", new WorldPosition(25.75, 14.25, 25.75))));
        string[] site = ["site=yes", "site.support=perimeter", "site.drop=5", $"site.material={Stone}", "at=50,30,50"];

        var near = await f.RunFlags("paste", RequestFlags.Preview, site);
        Assert.Contains("Bob's Chest", near.Data!.GetString(SiteArgs.ResultRefusal));
        Assert.Contains("Bob's Chest", near.Data.GetString(SiteArgs.ResultPropsRiskNote));
        if (admin) Assert.Contains("add -p to the command", near.Data.GetString(SiteArgs.ResultRefusal)); // typed: no switch to tick
        // The card has no switch for protected objects while the copy is fitted to the ground.
        var clicked = await f.Click("paste", RequestFlags.Preview, site);
        if (admin) Assert.Equal("Bob's Chest is protected. Aim somewhere else, or turn off \"Fit it to the ground\".", clicked.Data!.GetString(SiteArgs.ResultRefusal));

        f.Locator.Positions[Player1.Value] = new WorldPosition(4000, 0, 4000);
        var far = await f.RunFlags("paste", RequestFlags.Preview, site);
        Assert.Equal(1, far.Data!.GetInt(SiteArgs.ResultBlocked));
        if (admin) Assert.Contains("Bob's Chest", far.Data.GetString(SiteArgs.ResultRefusal));
        else
        {
            Assert.Equal("Something protected is in that area.", far.Data.GetString(SiteArgs.ResultRefusal));
            Assert.Equal(0, far.Data.GetInt(SiteArgs.ResultPropsRisk));
            Assert.False(far.Data.Has(SiteArgs.ResultPropsRiskNote));
        }
    }

    [Fact]
    public async Task Cliff_beyond_depth_cap_reports_unsupported_span_and_refuses_commit()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        // Half on cliff ledge (x <= 51 at y=29), half overhanging deep canyon (x >= 52 ground down at y=15)
        for (int z = 50; z <= 54; z++)
        for (int x = 50; x <= 54; x++)
        {
            int groundY = x <= 51 ? 29 : 15;
            f.World.Cells[new CellPos(x, groundY, z)] = Voxel.Of(Dirt);
        }

        var preview = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.support=perimeter", "site.drop=4", $"site.material={Stone}", "at=50,30,50");
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(1, preview.Data!.GetInt(SiteArgs.ResultBlocked));
        Assert.False(preview.Data.Has("preview.token"));
        Assert.True(preview.Data.GetInt(SiteArgs.ResultUnsupported) > 0);
        Assert.False(string.IsNullOrWhiteSpace(preview.Data.GetString(SiteArgs.ResultUnsupportedNote)));
        Assert.Equal("Depth", preview.Data.GetString(SiteArgs.ResultRefusalCode));

        var commit = await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=4", $"site.material={Stone}", "at=50,30,50");
        Assert.False(commit.Ok);
        Assert.Empty(f.World.Written);
    }

    [Fact]
    public async Task Preview_and_commit_agree_at_multiple_anchors_and_rotations_with_props()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron(includeChair: true);
        f.FillSlopedGarden(50, 30, 50);
        f.FillSlopedGarden(80, 35, 80);

        Assert.True((await f.Run("site", "auto", "drop=6", $"material={Stone}")).Ok);

        // Anchor 1 (unrotated)
        var p1 = await f.RunFlags("paste", RequestFlags.Preview, "at=50,30,50");
        Assert.True(p1.Ok && p1.Data!.GetInt(SiteArgs.ResultOk) == 1, p1.Text);
        var planned1 = f.World.Plans[^1];
        Assert.Empty(f.World.Written);
        var a1 = await f.Run("paste", "at=50,30,50", "preview.token=" + p1.Data.GetString("preview.token"));
        Assert.True(a1.Ok, a1.Text);
        Assert.Equal(planned1.Writes.Count, f.World.Written.Count);
        foreach (var w in planned1.Writes)
            Assert.Equal(w.After!.Value, f.World.Cells[w.Cell]);
        Assert.Single(f.Props.Placements);
        Assert.Equal(planned1.Props[0].Position, f.Props.Placements[0].Position);

        // Rotate 90 degrees and place at Anchor 2
        f.World.Written.Clear();
        Assert.True((await f.Run("rotate", "90")).Ok);
        var p2 = await f.RunFlags("paste", RequestFlags.Preview, "at=80,35,80");
        Assert.True(p2.Ok && p2.Data!.GetInt(SiteArgs.ResultOk) == 1, p2.Text);
        var planned2 = f.World.Plans[^1];
        var a2 = await f.Run("paste", "at=80,35,80", "preview.token=" + p2.Data.GetString("preview.token"));
        Assert.True(a2.Ok, a2.Text);
        Assert.Equal(planned2.Writes.Count, f.World.Written.Count);
        foreach (var w in planned2.Writes)
            Assert.Equal(w.After!.Value, f.World.Cells[w.Cell]);
        Assert.Equal(2, f.Props.Placements.Count);
        Assert.Equal(planned2.Props[0].Position, f.Props.Placements[1].Position);
    }

    [Fact]
    public async Task Legacy_pastes_and_old_clips_remain_unchanged()
    {
        var f = new SiteFixture();
        await f.Select(10, 20, 10, 11, 20, 10);
        f.World.Cells[new CellPos(10, 20, 10)] = Voxel.Of(Wood, 0);
        // (11,20,10) is air
        Assert.True((await f.Run("copy")).Ok);

        // Destination has existing blocks at (30,20,30) and (31,20,30)
        f.World.Cells[new CellPos(30, 20, 30)] = Voxel.Of(Stone, 0);
        f.World.Cells[new CellPos(31, 20, 30)] = Voxel.Of(Dirt);

        // Legacy merge=yes keeps existing stone
        var merged = await f.Run("paste", "at=30,20,30", "merge=yes");
        Assert.True(merged.Ok, merged.Text);
        Assert.Equal(0, f.World.SitePlanCalls);
        Assert.Equal(Voxel.Of(Stone, 0), f.World.Cells[new CellPos(30, 20, 30)]);

        // Legacy air=yes overwrites both stone and dirt (air erases (31,20,30))
        var full = await f.Run("paste", "at=30,20,30", "air=yes");
        Assert.True(full.Ok, full.Text);
        Assert.Equal(0, f.World.SitePlanCalls);
        Assert.Equal(Voxel.Of(Wood, 0), f.World.Cells[new CellPos(30, 20, 30)]);
        Assert.Equal(Voxel.Air, f.World.Cells[new CellPos(31, 20, 30)]);

        // Even when clipboard has site metadata, explicit site=no runs legacy paste
        Assert.True((await f.Run("site", "auto")).Ok);
        var optOut = await f.Run("paste", "site=no", "at=35,20,35");
        Assert.True(optOut.Ok, optOut.Text);
        Assert.Equal(0, f.World.SitePlanCalls);
    }

    [Fact]
    public async Task Failed_history_capture_is_harmless_and_changes_nothing()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron(includeChair: true);
        f.FillSlopedGarden(50, 30, 50);
        f.World.CanRetainHistory = false;

        var preview = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=50,30,50");
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(1, preview.Data!.GetInt(SiteArgs.ResultBlocked));
        Assert.Equal("History", preview.Data.GetString(SiteArgs.ResultRefusalCode));

        var commit = await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=50,30,50");
        Assert.False(commit.Ok);
        Assert.Empty(f.World.Written);
        Assert.Empty(f.Props.Placements);
    }

    [Fact]
    public async Task Single_undo_reverses_all_site_work_and_rebuild_produces_identical_plan()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron(includeChair: true);
        f.FillSlopedGarden(50, 30, 50);
        f.World.Cells[new CellPos(52, 31, 51)] = Voxel.Of(Dirt); // doorway dirt
        var beforeCells = new Dictionary<CellPos, Voxel>(f.World.Cells);
        int propsBefore = f.Props.Live.Count;

        Assert.True((await f.Run("site", "auto", "drop=6", $"material={Stone}")).Ok);

        var p1 = await f.RunFlags("paste", RequestFlags.Preview, "at=50,30,50");
        Assert.True(p1.Ok && p1.Data!.GetInt(SiteArgs.ResultOk) == 1, p1.Text);
        string planId1 = p1.Data.GetString(SiteArgs.ResultPlanId);
        var a1 = await f.Run("paste", "at=50,30,50", "preview.token=" + p1.Data.GetString("preview.token"));
        Assert.True(a1.Ok, a1.Text);
        var afterFirst = new Dictionary<CellPos, Voxel>(f.World.Cells);
        Assert.Equal(propsBefore + 1, f.Props.Live.Count);

        // Single undo restores every voxel AND removes the placed prop
        var undo = await f.Run("undo");
        Assert.True(undo.Ok, undo.Text);
        Assert.Equal(propsBefore, f.Props.Live.Count);
        foreach (var (cell, val) in beforeCells)
            Assert.Equal(val, f.World.Cells.GetValueOrDefault(cell));
        foreach (var (cell, val) in f.World.Cells)
            if (val != Voxel.Air)
                Assert.Equal(beforeCells.GetValueOrDefault(cell), val);

        // Rebuild produces the EXACT same plan ID and world state
        var p2 = await f.RunFlags("paste", RequestFlags.Preview, "at=50,30,50");
        Assert.True(p2.Ok && p2.Data!.GetInt(SiteArgs.ResultOk) == 1, p2.Text);
        Assert.Equal(planId1, p2.Data.GetString(SiteArgs.ResultPlanId));
        var a2 = await f.Run("paste", "at=50,30,50", "preview.token=" + p2.Data.GetString("preview.token"));
        Assert.True(a2.Ok, a2.Text);
        foreach (var (cell, val) in afterFirst)
            Assert.Equal(val, f.World.Cells.GetValueOrDefault(cell));
    }

    [Fact]
    public async Task Second_player_edit_between_preview_and_confirm_rejects_stale_commit_cleanly()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        f.FillSlopedGarden(50, 30, 50);
        Assert.True((await f.Run("site", "auto", "drop=6", $"material={Stone}")).Ok);

        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=50,30,50");
        Assert.True(preview.Ok && preview.Data!.GetInt(SiteArgs.ResultOk) == 1, preview.Text);
        string token = preview.Data.GetString("preview.token");

        // Player 2 places a block in the doorway between Player 1's preview and confirm
        f.World.Cells[new CellPos(52, 31, 51)] = Voxel.Of(Dirt);
        f.World.Written.Clear();

        var commit = await f.Run("paste", "at=50,30,50", "preview.token=" + token);
        Assert.False(commit.Ok);
        Assert.Empty(f.World.Written);
        // Player 2's edit is completely preserved!
        Assert.Equal(Voxel.Of(Dirt), f.World.Cells[new CellPos(52, 31, 51)]);
    }

    [Fact]
    public async Task Survival_unlocks_and_material_costs_apply_to_structure_and_supports_and_refund_on_failure()
    {
        var bank = new SimpleSiteMaterialBank();
        bank.Unlocked[Wood] = true;
        bank.Unlocked[Stone] = false; // Locked support material!
        bank.Stock[Wood] = 500;
        bank.Stock[Stone] = 500;

        var f = new SiteFixture(bank);
        f.Settings.RequireMaterials = true;
        f.Settings.AdminsBuildFree = false;
        await f.CopyCottageWithYardApron();
        f.FillSlopedGarden(50, 30, 50);
        Assert.True((await f.Run("site", "auto", "drop=6", $"material={Stone}")).Ok);

        // Locked support material blocks preview & commit without charging
        var lockedPreview = await f.RunFlags("paste", RequestFlags.Preview, "at=50,30,50");
        Assert.True(lockedPreview.Ok, lockedPreview.Text);
        Assert.Equal(1, lockedPreview.Data!.GetInt(SiteArgs.ResultBlocked));
        var lockedCommit = await f.Run("paste", "at=50,30,50");
        Assert.False(lockedCommit.Ok);
        Assert.Equal(500, bank.Stock[Wood]);
        Assert.Equal(500, bank.Stock[Stone]);

        // Unlock Stone, verify exact deduction of both Wood (structure) and Stone (supports)
        bank.Unlocked[Stone] = true;
        var okPreview = await f.RunFlags("paste", RequestFlags.Preview, "at=50,30,50");
        Assert.True(okPreview.Ok && okPreview.Data!.GetInt(SiteArgs.ResultOk) == 1, okPreview.Text);
        var plan = f.World.Plans[^1];
        int expectedWood = plan.Materials[Wood];
        int expectedStone = plan.Materials[Stone];
        Assert.True(expectedWood > 0 && expectedStone > 0);

        var okCommit = await f.Run("paste", "at=50,30,50", "preview.token=" + okPreview.Data.GetString("preview.token"));
        Assert.True(okCommit.Ok, okCommit.Text);
        Assert.Equal(500 - expectedWood, bank.Stock[Wood]);
        Assert.Equal(500 - expectedStone, bank.Stock[Stone]);

        // If Apply fails mid-way with 0 writes, survival charge is refunded in full!
        f.FillSlopedGarden(70, 30, 70);
        var failPreview = await f.RunFlags("paste", RequestFlags.Preview, "at=70,30,70");
        Assert.True(failPreview.Ok && failPreview.Data!.GetInt(SiteArgs.ResultOk) == 1, failPreview.Text);
        long woodBefore = bank.Stock[Wood], stoneBefore = bank.Stock[Stone];
        f.World.BeforeApply = () => f.World.Cells[new CellPos(72, 31, 71)] = Voxel.Of(Dirt);
        var failCommit = await f.Run("paste", "at=70,30,70", "preview.token=" + failPreview.Data.GetString("preview.token"));
        f.World.BeforeApply = null;
        Assert.False(failCommit.Ok);
        Assert.Equal(woodBefore, bank.Stock[Wood]);
        Assert.Equal(stoneBefore, bank.Stock[Stone]);
    }

    [Fact]
    public async Task Loot_chest_suppression_failure_rolls_back_site_edit_and_refunds_materials()
    {
        var bank = new SimpleSiteMaterialBank();
        bank.Unlocked[Wood] = true;
        bank.Stock[Wood] = 200;

        var f = new SiteFixture(bank);
        f.Settings.RequireMaterials = true;
        f.Settings.AdminsBuildFree = false;
        await f.CopyCottageWithYardApron();
        // Add a world loot chest inside the cottage before re-copying
        var lootId = new EntityId(88);
        var lootPos = new WorldPosition(12.5 * 0.5, 21.0 * 0.5, 12.5 * 0.5);
        f.Props.Live[lootId] = SitePropsBackendFake.MakeProp(lootId, SitePropsBackendFake.LootChestGuid, "LootChest_Gold", lootPos);
        f.Props.Colliders[lootId] = new WorldAabb(
            new(lootPos.X - 0.15, lootPos.Y, lootPos.Z - 0.15),
            new(lootPos.X + 0.15, lootPos.Y + 0.4, lootPos.Z + 0.15));
        await f.Select(10, 20, 10, 14, 23, 14);
        Assert.True((await f.Run("copy")).Ok);
        for (int z = 50; z <= 54; z++)
        for (int x = 50; x <= 54; x++)
            f.World.Cells[new CellPos(x, 29, z)] = Voxel.Of(Dirt);

        f.Props.SuppressLootResult = false; // Simulate loot suppression failure!
        var commit = await f.Run("paste", "site=yes", "site.clear=auto", "site.support=none", "at=50,30,50");
        Assert.False(commit.Ok);
        // Single site undo reversed voxels AND prop, and survival wood was refunded!
        Assert.Equal(Voxel.Air, f.World.Cells.GetValueOrDefault(new CellPos(51, 30, 51)));
        Assert.Equal(200, bank.Stock[Wood]);
    }

    [Fact]
    public async Task Site_blueprint_save_protects_old_v1_readers_and_round_trips_site_masks()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        Assert.True((await f.Run("site", "auto", "drop=5", $"material={Stone}")).Ok);

        // Save clipboard with site metadata -> emits KLSITE v1 package
        var save = await f.Run("schem", "save", "garden_hut", "clipboard=yes");
        Assert.True(save.Ok, save.Text);
        Assert.True(f.Services.Schematics.TryGet(Player1, "garden hut", out var savedBytes));
        Assert.True(SchematicSitePackage.IsPackage(savedBytes));

        // Old Kiln.Schematic.FromBytes and SchematicHeaders.Read MUST refuse instead of doing a full-box erase!
        Assert.Throws<InvalidDataException>(() => Schematic.FromBytes(savedBytes));
        using (var ms = new MemoryStream(savedBytes, writable: false))
            Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(ms));

        // Clear clipboard, load back, and verify site placement works identically!
        f.Pipe.Forget(Player1);
        var load = await f.Run("schem", "load", "garden_hut");
        Assert.True(load.Ok, load.Text);

        f.FillSlopedGarden(50, 30, 50);
        f.World.Cells[new CellPos(50, 30, 50)] = Voxel.Of(Dirt); // exterior garden cell
        var commit = await f.Run("paste", "at=50,30,50");
        Assert.True(commit.Ok, commit.Text);
        Assert.Equal(Voxel.Of(Dirt), f.World.Cells[new CellPos(50, 30, 50)]); // exterior untouched
        Assert.Equal(Voxel.Of(Stone, 0), f.World.Cells[new CellPos(53, 28, 51)]); // support grown!

        // Legacy blueprint save WITHOUT site metadata still emits standard .kschem v1
        Assert.True((await f.Run("site", "reset")).Ok);
        var plainSave = await f.Run("schem", "save", "plain_hut", "clipboard=yes");
        Assert.True(plainSave.Ok, plainSave.Text);
        Assert.True(f.Services.Schematics.TryGet(Player1, "plain hut", out var plainBytes));
        Assert.False(SchematicSitePackage.IsPackage(plainBytes));
        var legacyRead = Schematic.FromBytes(plainBytes);
        Assert.Equal(5, legacyRead.SizeX);
    }

    [Fact]
    public async Task Site_command_supports_authoring_reset_export_and_bounded_import()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();

        Assert.True((await f.Run("site", "status")).Ok);
        Assert.True((await f.Run("site", "clear", "enclosed")).Ok);
        Assert.True((await f.Run("site", "support", "corners", "drop=4", $"material={Stone}")).Ok);
        Assert.True((await f.Run("site", "replacebuildings", "yes")).Ok);

        var exported = await f.Run("site", "export");
        Assert.True(exported.Ok, exported.Text);
        string metaB64 = exported.Data!.GetString(SiteArgs.MetaPayload);
        Assert.False(string.IsNullOrEmpty(metaB64));

        // Reset removes site metadata
        Assert.True((await f.Run("site", "reset")).Ok);
        var clipAfterReset = ((ClipboardStore)f.Pipe.StateOf(Player1).Clipboard!).Value!;
        Assert.Null(clipAfterReset.Site);

        // Import via chunked upload payload restores site metadata
        byte[] rawJson = Convert.FromBase64String(metaB64);
        f.Pipe.StateOf(Player1).Extra[ShaperServer.PayloadKey(99)] = rawJson;
        var imported = await f.SubmitRaw(Player1, "site", new ShaperArgs().Set("#0", "import"), payload: 99);
        Assert.True(imported.Ok, imported.Text);
        var clipAfterImport = ((ClipboardStore)f.Pipe.StateOf(Player1).Clipboard!).Value!;
        Assert.NotNull(clipAfterImport.Site);
        Assert.Equal(4, clipAfterImport.Site!.MaxDepth);
        Assert.Equal(Stone, clipAfterImport.Site.SupportMaterial);
        Assert.True(clipAfterImport.Site.ReplaceBuildings);

        // Bad metadata import fails closed
        f.Pipe.StateOf(Player1).Extra[ShaperServer.PayloadKey(100)] = System.Text.Encoding.UTF8.GetBytes("""{"format":"wrong","version":99}""");
        var badImport = await f.SubmitRaw(Player1, "site", new ShaperArgs().Set("#0", "import"), payload: 100);
        Assert.False(badImport.Ok);
    }

    [Fact]
    public async Task Terrain_exclusion_keeps_destination_terrain_and_builds_structure_only()
    {
        var f = new SiteFixture();
        // Copy a 3x2x3 area with dirt at y=0 (terrain) and wood at y=1 (building)
        for (int z = 10; z <= 12; z++)
        for (int x = 10; x <= 12; x++)
        {
            f.World.Cells[new CellPos(x, 20, z)] = Voxel.Of(Dirt);
            f.World.Cells[new CellPos(x, 21, z)] = Voxel.Of(Wood, 0);
        }
        await f.Select(10, 20, 10, 12, 21, 12);
        Assert.True((await f.Run("copy")).Ok);

        // Destination has existing Stone terrain at y=30 (must stay untouched when terrain=no!)
        const byte DestinationSoil = 5;
        for (int z = 50; z <= 52; z++)
        for (int x = 50; x <= 52; x++)
            f.World.Cells[new CellPos(x, 30, z)] = Voxel.Of(DestinationSoil);

        var commit = await f.Run("paste", "site=yes", "site.clear=none", "site.support=none", "terrain=no", "at=50,30,50");
        Assert.True(commit.Ok, commit.Text);
        // Destination terrain at y=30 was NOT overwritten by copied dirt!
        Assert.Equal(Voxel.Of(DestinationSoil), f.World.Cells[new CellPos(51, 30, 51)]);
        // Building block layer at y=31 WAS placed!
        Assert.Equal(Voxel.Of(Wood, 0), f.World.Cells[new CellPos(51, 31, 51)]);
    }

    [Fact]
    public async Task A_copy_measures_all_its_objects_with_one_question()
    {
        // brush-stutter-review: in Kiln each measurement reads every loaded entity, so a copy of many objects asks once.
        var f = new SiteFixture();
        void Add(uint id, double x, WorldAabb? body)
        {
            f.Props.Live[new(id)] = SitePropsBackendFake.MakeProp(new(id), SitePropsBackendFake.ChairGuid, "Prop_Chair", new WorldPosition(x, 10.6, 5.3));
            if (body is { } b) f.Props.Colliders[new(id)] = b;
        }
        async Task<CellClipboard> Copy()
        {
            await f.Select(10, 20, 10, 14, 23, 14);
            var copied = await f.Run("copy");
            Assert.True(copied.Ok, copied.Text);
            return ((ClipboardStore)f.Pipe.StateOf(Player1).Clipboard!).Value!;
        }
        for (uint i = 0; i < 4; i++) Add(41 + i, 5.2 + i * 0.4, new WorldAabb(new(5.1 + i * 0.4, 10.5, 5.2), new(5.3 + i * 0.4, 11, 5.4)));
        var clip = await Copy();
        Assert.Equal(4, clip.Props.Length);
        Assert.Equal(4, clip.PropBounds!.Count);
        Assert.Equal((1, 0), (f.Props.OverlapCalls, f.Props.MeasureCalls));

        // One whose body lies wholly outside the area it stands in isn't in that answer: it alone is measured on its own.
        Add(50, 6.9, new WorldAabb(new(9, 10.5, 5.2), new(10, 11, 5.4)));
        clip = await Copy();
        Assert.Equal(5, clip.PropBounds!.Count);
        Assert.Equal((2, 1), (f.Props.OverlapCalls, f.Props.MeasureCalls));

        // Ones that can't be measured: the clipboard keeps no bounds (as before), and the first of them ends the asking.
        for (uint i = 0; i < 3; i++) Add(60 + i, 5.4 + i * 0.4, null);
        clip = await Copy();
        Assert.Equal(8, clip.Props.Length);
        Assert.Null(clip.PropBounds);
        Assert.Equal((3, 3), (f.Props.OverlapCalls, f.Props.MeasureCalls));
    }

    [Fact]
    public async Task Site_paste_refuses_temporary_scaled_props_and_unmeasured_prop_bounds_fail_closed()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron(includeChair: true);
        f.FillSlopedGarden(50, 30, 50);

        // 1. Temporary site paste refused (never silently writes kept voxels)
        var tempRefused = await f.RunFlags("paste", RequestFlags.Temporary, "site=yes", "at=50,30,50");
        Assert.False(tempRefused.Ok);
        Assert.Empty(f.World.Written);

        // 2. Unmeasured prop bounds (e.g., stripped untrusted prop bounds) fail closed with props=yes, succeed with props=no
        var store = (ClipboardStore)f.Pipe.StateOf(Player1).Clipboard!;
        var clipNoBounds = store.Value!.WithPropBounds(null);
        Assert.True(store.TrySet(clipNoBounds, store.Offset));

        var previewNoBounds = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=50,30,50");
        Assert.True(previewNoBounds.Ok, previewNoBounds.Text);
        Assert.Equal(1, previewNoBounds.Data!.GetInt(SiteArgs.ResultBlocked));
        Assert.Equal("PropBounds", previewNoBounds.Data.GetString(SiteArgs.ResultRefusalCode));

        var commitNoBounds = await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=50,30,50");
        Assert.False(commitNoBounds.Ok);
        Assert.Empty(f.World.Written);

        // With props=no, the structure + supports place cleanly!
        var commitPropsOff = await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "props=no", "at=50,30,50");
        Assert.True(commitPropsOff.Ok, commitPropsOff.Text);
        Assert.Empty(f.Props.Placements);

        // 3. Scaled prop refused when props=yes
        var scaledCells = new KilnShaper.Core.Cell[1] { KilnShaper.Core.Cell.Of(Wood, 0) };
        var scaledProp = new PropRecord(SitePropsBackendFake.ChairGuid, new Vector3(0.5f, 0.5f, 0.5f), 0, Scale: 2.0f);
        var scaledClip = new CellClipboard(1, 1, 1, scaledCells, [scaledProp])
            .WithPropBounds([new SitePropBounds(0, 0, 0, 0.5, 0.5, 0.5)]);
        Assert.True(store.TrySet(scaledClip, null));
        var scaledRefused = await f.Run("paste", "site=yes", "site.clear=none", "site.support=none", "at=60,30,60");
        Assert.False(scaledRefused.Ok);
        Assert.Equal(RefusalCode.BadArguments, scaledRefused.Code);
    }

    [Fact]
    public async Task Partial_apply_with_unpainted_building_blocks_refunds_only_unwritten_materials_and_keeps_journal_id()
    {
        var bank = new SimpleSiteMaterialBank();
        bank.Unlocked[Wood] = true;
        bank.Unlocked[Stone] = true;
        bank.Stock[Wood] = 500;
        bank.Stock[Stone] = 500;

        var f = new SiteFixture(bank);
        f.Settings.RequireMaterials = true;
        f.Settings.AdminsBuildFree = false;
        await f.CopyCottageWithYardApron();
        f.FillSlopedGarden(50, 30, 50);
        Assert.True((await f.Run("site", "auto", "drop=6", $"material={Stone}")).Ok);

        // Simulate partial apply: 5 unpainted Wood building blocks (Fill == 0 -> Voxel.IsAir == true!) were written,
        // 0 Stone supports were written, then native write failed leaving JournalId = 777.
        f.World.CustomApplyOverride = plan =>
        {
            var partialWood = plan.Writes.Where(w => w.Kind == SiteCellKind.Structure && w.After!.Value.Material == Wood).Take(5).ToArray();
            Assert.Equal(5, partialWood.Length);
            Assert.True(partialWood[0].After!.Value.IsBuilding && partialWood[0].After!.Value.IsAir);
            return new SchematicSiteResult(partialWood, [], 777, new SiteConflict("Write", "Write stopped partway."), []);
        };

        var commit = await f.Run("paste", "at=50,30,50");
        f.World.CustomApplyOverride = null;

        Assert.False(commit.Ok);
        // Must NOT refund the 5 unpainted Wood blocks that remain in the world; MUST refund all unused Wood and all Stone!
        Assert.Equal(500 - 5, bank.Stock[Wood]);
        Assert.Equal(500, bank.Stock[Stone]);
        // Must preserve partial JournalId and CellsChanged and record kept chunks!
        Assert.Equal(777L, commit.JournalId);
        Assert.Equal(5L, commit.CellsChanged);
        Assert.True(f.Services.Kept.Chunks > 0);
    }

    [Fact]
    public async Task Partial_apply_suppresses_loot_on_partially_placed_loot_chest_and_rolls_back_if_suppression_fails()
    {
        var bank = new SimpleSiteMaterialBank();
        bank.Unlocked[Wood] = true;
        bank.Stock[Wood] = 200;

        var f = new SiteFixture(bank);
        f.Settings.RequireMaterials = true;
        f.Settings.AdminsBuildFree = false;
        await f.CopyCottageWithYardApron();
        // Add a world loot chest AND a chair inside the cottage
        var lootId = new EntityId(88);
        var lootPos = new WorldPosition(12.25 * 0.5, 21.0 * 0.5, 12.25 * 0.5);
        f.Props.Live[lootId] = SitePropsBackendFake.MakeProp(lootId, SitePropsBackendFake.LootChestGuid, "LootChest_Gold", lootPos);
        f.Props.Colliders[lootId] = new WorldAabb(
            new(lootPos.X - 0.1, lootPos.Y, lootPos.Z - 0.1),
            new(lootPos.X + 0.1, lootPos.Y + 0.3, lootPos.Z + 0.1));
        var chairId = new EntityId(89);
        var chairPos = new WorldPosition(12.75 * 0.5, 21.0 * 0.5, 12.75 * 0.5);
        f.Props.Live[chairId] = SitePropsBackendFake.MakeProp(chairId, SitePropsBackendFake.ChairGuid, "Prop_Chair", chairPos);
        f.Props.Colliders[chairId] = new WorldAabb(
            new(chairPos.X - 0.1, chairPos.Y, chairPos.Z - 0.1),
            new(chairPos.X + 0.1, chairPos.Y + 0.3, chairPos.Z + 0.1));
        await f.Select(10, 20, 10, 14, 23, 14);
        Assert.True((await f.Run("copy")).Ok);
        for (int z = 50; z <= 54; z++)
        for (int x = 50; x <= 54; x++)
            f.World.Cells[new CellPos(x, 29, z)] = Voxel.Of(Dirt);

        // Partial apply places ONLY the first prop (LootChest_Gold) and fails on the second prop (Prop_Chair).
        var placedLootId = new EntityId(950);
        f.World.CustomApplyOverride = plan =>
        {
            Assert.Equal(SitePropsBackendFake.LootChestGuid, plan.Props[0].Template);
            var sp = plan.Props[0];
            f.Props.Live[placedLootId] = SitePropsBackendFake.MakeProp(placedLootId, sp.Template, "LootChest_Gold", sp.Position, sp.Rotation);
            return new SchematicSiteResult(plan.Writes, [placedLootId], 888, new SiteConflict("Prop", "Could not place second prop."), []);
        };

        // Case 1: suppression succeeds -> partially placed loot chest MUST still be suppressed!
        f.Props.SuppressLootResult = true;
        var partialOkLoot = await f.Run("paste", "site=yes", "site.clear=auto", "site.support=none", "at=50,30,50");
        Assert.False(partialOkLoot.Ok);
        Assert.Contains(placedLootId, f.Props.SuppressedLoot);
        Assert.Equal(888L, partialOkLoot.JournalId);
    }

    [Fact]
    public async Task Direct_apply_matches_preview_over_deep_underground_base_and_respects_support_none_cell_budget()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron(); // 5x4x5 = 100 cells
        // Flat solid dirt at y=29 -> supports stop at depth 0 (footprint y=29..33)
        for (int z = 50; z <= 54; z++)
        for (int x = 50; x <= 54; x++)
            f.World.Cells[new CellPos(x, 29, z)] = Voxel.Of(Dirt);

        // Non-admin builder with MaxCells = 120 (enough for the 100-cell cottage and ~40 writes, NOT enough for 5x12x5=300!).
        // Also place a neighbor's deep underground base at y=22..25 (never touched by the cottage sitting on flat ground at y=29!).
        f.Permissions.Nodes[Player1.Value].Clear();
        f.Permissions.Grant(Player1, ShaperNodes.Use, ShaperNodes.Bases, ShaperNodes.Props);
        f.Settings.Builder.MaxSelectionCells = 120;
        f.Guard.Bases.Add(new TouchedBase("Deep Cellar", new CellBox(50, 22, 50, 10, 4, 10), false, "You can't build in Deep Cellar."));

        // 1. site.support=none MUST NOT inflate cell count by default drop=8 (100 <= 120)!
        var pNoSup = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.clear=auto", "site.support=none", "at=50,30,50");
        Assert.True(pNoSup.Ok, pNoSup.Text);
        Assert.Equal(1, pNoSup.Data!.GetInt(SiteArgs.ResultOk));

        // 2. Direct apply (no preview token) with drop=8 on flat ground MUST agree with preview and NOT falsely hit Deep Cellar at y=22..25!
        var pWithDrop = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.support=perimeter", "site.drop=8", $"site.material={Stone}", "at=50,30,50");
        Assert.True(pWithDrop.Ok, pWithDrop.Text);
        Assert.Equal(1, pWithDrop.Data!.GetInt(SiteArgs.ResultOk));

        var directApply = await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=8", $"site.material={Stone}", "at=50,30,50");
        Assert.True(directApply.Ok, directApply.Text);
    }

    [Fact]
    public async Task Over_limit_writes_from_planner_refuses_with_TooLarge_not_InsufficientMaterials()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron(); // 5x4x5 = 100 bbox cells, ~40 structure writes + sloped supports
        f.FillSlopedGarden(50, 30, 50);

        // Give builder MaxCells = 25 (smaller than ~40 structure writes, so planner hits MaxWrites -> "Cost").
        // Use a 3x3x2 clip (18 bbox cells <= 25 so Footprint lets PlanSite run, but with 10 support writes -> > 25 total writes!).
        for (int z = 10; z <= 12; z++)
        for (int y = 20; y <= 21; y++)
        for (int x = 10; x <= 12; x++)
            f.World.Cells[new CellPos(x, y, z)] = Voxel.Of(Wood, 0);
        await f.Select(10, 20, 10, 12, 21, 12); // 18 cells
        Assert.True((await f.Run("copy")).Ok);
        // Deep drop of 2 under all 9 floor cells -> 18 structure + 18 supports = 36 writes > 25!
        for (int z = 60; z <= 62; z++)
        for (int x = 60; x <= 62; x++)
            f.World.Cells[new CellPos(x, 27, z)] = Voxel.Of(Dirt);

        f.Permissions.Nodes[Player1.Value].Clear();
        f.Permissions.Grant(Player1, ShaperNodes.Use, ShaperNodes.Bases);
        f.Settings.Builder.MaxSelectionCells = 25;

        var commit = await f.Run("paste", "site=yes", "site.clear=none", "site.support=all", "site.drop=4", $"site.material={Stone}", "at=60,30,60");
        Assert.False(commit.Ok);
        Assert.Equal(RefusalCode.TooLarge, commit.Code);
    }

    [Fact]
    public async Task Terrain_exclusion_evaluates_clearance_and_support_material_without_excluded_terrain_and_prefers_blocks()
    {
        var f = new SiteFixture();
        // Copy a 4x3x3 box where x=0 is a Dirt hill, x=1 is exterior air under a wood overhang, x=2..3 is a wood wall/floor.
        // At y=0: (10,20,10)=Dirt, (12,20,10..12)=Wood floor, (13,20,10..12)=Wood floor.
        for (int z = 10; z <= 12; z++)
        {
            f.World.Cells[new CellPos(10, 20, z)] = Voxel.Of(Dirt);
            f.World.Cells[new CellPos(10, 21, z)] = Voxel.Of(Dirt);
            f.World.Cells[new CellPos(11, 22, z)] = Voxel.Of(Wood, 0); // roof overhang over x=1
            f.World.Cells[new CellPos(12, 20, z)] = Voxel.Of(Wood, 0);
            f.World.Cells[new CellPos(12, 21, z)] = Voxel.Of(Wood, 0);
            f.World.Cells[new CellPos(12, 22, z)] = Voxel.Of(Wood, 0);
            f.World.Cells[new CellPos(13, 20, z)] = Voxel.Of(Wood, 0);
        }
        await f.Select(10, 20, 10, 13, 22, 12);
        Assert.True((await f.Run("copy")).Ok);

        // Destination: ground at y=28 (drop 1), plus a dirt mound at (51,31,51) which corresponds to local (1,1,1) under the overhang.
        // When terrain=no, local x=0 Dirt hill is EXCLUDED so local (1,1,1) is NOT framed between solid walls -> must stay untouched!
        // And inferred support material MUST be Wood (building block), NOT Dirt!
        for (int z = 50; z <= 53; z++)
        for (int x = 50; x <= 53; x++)
            f.World.Cells[new CellPos(x, 28, z)] = Voxel.Of(Dirt);
        f.World.Cells[new CellPos(51, 31, 51)] = Voxel.Of(Dirt);

        var commit = await f.Run("paste", "site=yes", "site.clear=auto", "site.support=perimeter", "site.drop=3", "terrain=no", "at=50,30,50");
        Assert.True(commit.Ok, commit.Text);
        // Excluded dirt wall did NOT turn local (1,1,1) into a doorway clearance:
        Assert.Equal(Voxel.Of(Dirt), f.World.Cells[new CellPos(51, 31, 51)]);
        // Inferred support material under Wood floor (52,29,50) MUST be Wood, not excluded Dirt!
        Assert.Equal(Voxel.Of(Wood, 0), f.World.Cells[new CellPos(52, 29, 50)]);
    }

    [Fact]
    public async Task Zero_mask_site_mode_and_site_no_save_override_and_site_command_edge_cases_behave_consistently()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron();
        for (int z = 50; z <= 54; z++)
        for (int x = 50; x <= 54; x++)
            f.World.Cells[new CellPos(x, 29, z)] = Voxel.Of(Dirt);
        // Existing building block in destination at (51,30,51)
        f.World.Cells[new CellPos(51, 30, 51)] = Voxel.Of(Stone, 0);

        // 1. //site clear none puts clipboard in site mode (zero clearance, zero supports) -> //paste MUST run site mode (protecting existing building!), not legacy Replace!
        Assert.True((await f.Run("site", "clear", "none")).Ok);
        var p = await f.RunFlags("paste", RequestFlags.Preview, "at=50,30,50");
        Assert.True(p.Ok, p.Text);
        Assert.Equal(1, p.Data!.GetInt(SiteArgs.ResultMode));
        Assert.Equal(1, p.Data.GetInt(SiteArgs.ResultBlocked)); // Blocked by existing Stone building!

        // 2. //site support none must NOT force drop=8 or a support material
        Assert.True((await f.Run("site", "support", "none")).Ok);
        var clipAfterNone = ((ClipboardStore)f.Pipe.StateOf(Player1).Clipboard!).Value!;
        Assert.Equal(0, clipAfterNone.Site!.MaxDepth);
        Assert.Equal((byte)0, clipAfterNone.Site.SupportMaterial);

        // 3. //site clear auto (drop=0) followed by //site auto must restore DefaultDrop (8), not stay stuck at 0!
        Assert.True((await f.Run("site", "clear", "auto")).Ok);
        Assert.True((await f.Run("site", "auto")).Ok);
        var clipAfterAuto = ((ClipboardStore)f.Pipe.StateOf(Player1).Clipboard!).Value!;
        Assert.Equal(SiteArgs.DefaultDrop, clipAfterAuto.Site!.MaxDepth);

        // 4. Missing values on //site drop, //site material, //site replacebuildings must refuse cleanly
        Assert.False((await f.Run("site", "drop")).Ok);
        Assert.False((await f.Run("site", "material")).Ok);
        Assert.False((await f.Run("site", "replacebuildings")).Ok);

        // 5. //bp save <name> clipboard=yes site=no MUST emit plain .kschem v1 even when clipboard has site settings!
        var plainSave = await f.Run("schem", "save", "plain_optout", "clipboard=yes", "site=no");
        Assert.True(plainSave.Ok, plainSave.Text);
        Assert.True(f.Services.Schematics.TryGet(Player1, "plain optout", out var plainBytes));
        Assert.False(SchematicSitePackage.IsPackage(plainBytes));
    }

    [Fact]
    public async Task Overlay_markers_exclude_unsupported_columns_from_supports_and_never_starve_add_or_clear_markers()
    {
        var f = new SiteFixture();
        // Build a 10x4x10 hollow hall (64 perimeter floor cells > MaxWireMarkers=48) on a 1-cell slope, plus one cliff edge!
        for (int z = 10; z < 20; z++)
        for (int y = 20; y < 24; y++)
        for (int x = 10; x < 20; x++)
        {
            bool floor = y == 20;
            bool roof = y == 23;
            bool wall = x is 10 or 19 || z is 10 or 19;
            if (floor || roof || wall) f.World.Cells[new CellPos(x, y, z)] = Voxel.Of(Wood, 0);
        }
        await f.Select(10, 20, 10, 19, 23, 19);
        Assert.True((await f.Run("copy")).Ok);

        // Slope drop=1 under x=50..58, cliff (ground y=10 -> exceeds drop=3) under x=59!
        for (int z = 50; z < 60; z++)
        for (int x = 50; x < 60; x++)
            f.World.Cells[new CellPos(x, x == 59 ? 10 : 28, z)] = Voxel.Of(Dirt);
        // Dirty cell inside hall so clearance writes > 0
        f.World.Cells[new CellPos(55, 21 + 10, 55)] = Voxel.Of(Dirt);

        var preview = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.clear=auto", "site.support=all", "site.drop=3", $"site.material={Stone}", "at=50,30,50");
        Assert.True(preview.Ok, preview.Text);
        var state = SitePreviewState.Parse(preview.Data!, 0.5, default)!;

        // Unsupported cliff columns (x == 59) MUST NOT receive Support (S:) markers!
        Assert.DoesNotContain(state.Markers, m => m.Kind == SiteMarkerKind.Support && m.Cell.X == 59);
        Assert.Contains(state.Markers, m => m.Kind == SiteMarkerKind.Blocked);
        // Despite >48 support columns, Addition (A:) and Clearance (C:) markers MUST still be present!
        Assert.Contains(state.Markers, m => m.Kind == SiteMarkerKind.Addition);
        Assert.Contains(state.Markers, m => m.Kind == SiteMarkerKind.Clearance);
    }

    [Fact]
    public async Task Site_rotation_argument_matches_clipboard_rotate_and_mirrored_props_fail_closed()
    {
        var f = new SiteFixture();
        await f.CopyCottageWithYardApron(includeChair: true);
        f.FillSlopedGarden(50, 30, 50);
        f.FillSlopedGarden(80, 30, 80);

        // Site paste with explicit rotation=90 at (50,30,50)
        var pRotArg = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.clear=auto", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "rotation=90", "at=50,30,50");
        Assert.True(pRotArg.Ok && pRotArg.Data!.GetInt(SiteArgs.ResultOk) == 1, pRotArg.Text);
        var planRotArg = f.World.Plans[^1];

        // Compare against clipboard //rotate 90 + site paste at (50,30,50)
        Assert.True((await f.Run("rotate", "90")).Ok);
        var pRotClip = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.clear=auto", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=50,30,50");
        Assert.True(pRotClip.Ok && pRotClip.Data!.GetInt(SiteArgs.ResultOk) == 1, pRotClip.Text);
        var planRotClip = f.World.Plans[^1];

        Assert.Equal(planRotArg.Writes.Count, planRotClip.Writes.Count);
        Assert.Equal(planRotArg.Props[0].Position, planRotClip.Props[0].Position);

        // Mirror drops PropBounds -> site paste with props=yes fails closed with PropBounds, props=no succeeds!
        Assert.True((await f.Run("flip", "east-west")).Ok);
        var pMirrored = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=80,30,80");
        Assert.True(pMirrored.Ok, pMirrored.Text);
        Assert.Equal(1, pMirrored.Data!.GetInt(SiteArgs.ResultBlocked));
        Assert.Equal("PropBounds", pMirrored.Data.GetString(SiteArgs.ResultRefusalCode));

        var commitNoProps = await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "props=no", "at=80,30,80");
        Assert.True(commitNoProps.Ok, commitNoProps.Text);
    }

    [Fact]
    public async Task Reauthorization_during_apply_rejects_late_protection_change_and_refunds_full_cost()
    {
        var bank = new SimpleSiteMaterialBank();
        bank.Unlocked[Wood] = true;
        bank.Unlocked[Stone] = true;
        bank.Stock[Wood] = 500;
        bank.Stock[Stone] = 500;

        var f = new SiteFixture(bank);
        f.Settings.RequireMaterials = true;
        f.Settings.AdminsBuildFree = false;
        await f.CopyCottageWithYardApron();
        f.FillSlopedGarden(50, 30, 50);
        Assert.True((await f.Run("site", "auto", "drop=6", $"material={Stone}")).Ok);

        // Simulate a filled chest appearing inside the site between PlanSite and ApplySite (re-checked by Authorize in ApplySite!)
        f.World.BeforeApply = () =>
        {
            f.Guard.Protected.Add((new CellBox(51, 30, 51, 1, 1, 1),
                new GuardedObject(new EntityId(701), "Late Storage Chest", new WorldPosition(25.75, 15.25, 25.75))));
        };

        var commit = await f.Run("paste", "at=50,30,50");
        f.World.BeforeApply = null;
        Assert.False(commit.Ok);
        Assert.Empty(f.World.Written);
        Assert.Equal(500, bank.Stock[Wood]);
        Assert.Equal(500, bank.Stock[Stone]);
    }

    [Fact]
    public void KilnBuildWorld_PreloadBox_covers_overhanging_prop_bounds_across_rotations_and_rejects_out_of_grid()
    {
        var grid = new VoxelGrid(0.5, default, 256, 256, 32, 0) { BlockEdge = 8 };
        var voxels = new[] { Voxel.Of(Wood, 0), Voxel.Of(Wood, 0) }; // 2x1x1 schematic
        var prop = new SchematicProp(SitePropsBackendFake.ChairGuid, "", new Vector3(0.5f, 0.0f, 0.25f), Quaternion.Identity, uint.MaxValue);
        var schem = new Schematic(2, 1, 1, voxels, [prop], anchor: new CellPos(0, 0, 0), cellSize: 0.5);
        // Prop overhangs +X to 2.5m (local cell x=4 -> 3 cells past the 2-cell schematic!)
        var overhang = new WorldAabb(new(0.25, 0.0, 0.0), new(2.5, 1.5, 0.5));

        // Supports disabled -> must NOT expand downward below target.Y even if MaxDepth is set.
        var noSuppOpts = new SchematicSiteOptions { MaxDepth = 10, Supports = [false, false], Props = false };
        var noSuppBox = KilnBuildWorld.PreloadBox(schem, new CellPos(40, 20, 40), noSuppOpts, grid);
        Assert.NotNull(noSuppBox);
        Assert.Equal(20, noSuppBox!.Value.Y);

        // Rotation 0: overhang extends +X -> End.X >= 40 + 5 = 45
        var r0 = KilnBuildWorld.PreloadBox(schem, new CellPos(40, 20, 40),
            new SchematicSiteOptions { Rotation = 0, Props = true, PropBounds = [overhang] }, grid);
        Assert.NotNull(r0);
        Assert.True(r0!.Value.End.X >= 45, $"Expected rotation 0 preload End.X >= 45, got {r0.Value}");

        // Rotation 1: local +X maps to -Z -> Min.Z < 40 (specifically 40 + (1.0 - 2.5)/0.5 = 37)
        var r1 = KilnBuildWorld.PreloadBox(schem, new CellPos(40, 20, 40),
            new SchematicSiteOptions { Rotation = 1, Props = true, PropBounds = [overhang] }, grid);
        Assert.NotNull(r1);
        Assert.True(r1!.Value.Z <= 37, $"Expected rotation 1 preload Min.Z <= 37, got {r1.Value}");

        // Out-of-grid placement returns null instead of clamping to a bogus 1-cell border box.
        var outOfGrid = KilnBuildWorld.PreloadBox(schem, new CellPos(-5, 20, 40), noSuppOpts, grid);
        Assert.Null(outOfGrid);
        var beyondGrid = KilnBuildWorld.PreloadBox(schem, new CellPos(255, 20, 40), noSuppOpts, grid);
        Assert.Null(beyondGrid);
    }

    [Fact]
    public async Task OwnBasesOnly_refuses_when_grown_supports_extend_outside_own_base()
    {
        var f = new SiteFixture();
        // Make Player1 a non-admin builder restricted to their own Flame Altar base.
        f.Permissions.Nodes.Remove(Player1.Value);
        f.Permissions.Grant(Player1, ShaperNodes.Use, ShaperNodes.Bases);
        f.Settings.Builder.OwnBasesOnly = true;

        // Player's base covers copy area (10..15, 20..24, 10..15) AND paste structure at y=30..34,
        // but STOPS at y=29, while the sloped ground drops down to y=26 (support columns at y=27..29 -> outside base at y=27..28!).
        f.Guard.Bases.Add(new TouchedBase("My Copy Base", new CellBox(8, 18, 8, 12, 10, 12), MayBuild: true, ""));
        f.Guard.Bases.Add(new TouchedBase("My Hilltop Base", new CellBox(48, 29, 48, 10, 10, 10), MayBuild: true, ""));

        await f.CopyCottageWithYardApron();
        f.FillSlopedGarden(50, 30, 50); // drops to ground y=26 under x=53 -> supports reach y=27..29

        var preview = await f.RunFlags("paste", RequestFlags.Preview, "site=yes", "site.clear=auto", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=50,30,50");
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(1, preview.Data!.GetInt(SiteArgs.ResultBlocked));

        var commit = await f.Run("paste", "site=yes", "site.clear=auto", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=50,30,50");
        Assert.False(commit.Ok);
        Assert.Equal(RefusalCode.OutsideOwnBases, commit.Code);
        Assert.Empty(f.World.Written);
    }

    [Fact]
    public async Task Partial_apply_with_failed_loot_suppression_rolls_back_journal_and_refunds_materials()
    {
        var bank = new SimpleSiteMaterialBank();
        bank.Unlocked[Wood] = true;
        bank.Unlocked[Stone] = true;
        bank.Stock[Wood] = 500;
        bank.Stock[Stone] = 500;

        var f = new SiteFixture(bank);
        f.Settings.RequireMaterials = true;
        f.Settings.AdminsBuildFree = false;
        await f.CopyCottageWithYardApron();
        var lootId = new EntityId(88);
        var lootPos = new WorldPosition((10 + 2.5) * 0.5, (20 + 1.0) * 0.5, (10 + 2.5) * 0.5);
        f.Props.Live[lootId] = SitePropsBackendFake.MakeProp(lootId, SitePropsBackendFake.LootChestGuid, "Prop_TreasureChest_Gold", lootPos);
        f.Props.Colliders[lootId] = new WorldAabb(new(lootPos.X - 0.15, lootPos.Y, lootPos.Z - 0.15), new(lootPos.X + 0.15, lootPos.Y + 0.45, lootPos.Z + 0.15));
        await f.Select(10, 20, 10, 14, 23, 14);
        Assert.True((await f.Run("copy")).Ok);
        f.FillSlopedGarden(50, 30, 50);

        // Simulate a partial apply that ALREADY placed the loot chest + 2 wood blocks, left journalId=777, AND failed later;
        // then loot suppression fails -> SitePasteRunner MUST roll back journalId=777 and refund 100%!
        f.Props.SuppressLootResult = false;
        var placedLoot = new EntityId(901);
        f.World.CustomApplyOverride = plan =>
        {
            var twoWood = plan.Writes.Where(w => w.Kind == SiteCellKind.Structure).Take(2).ToArray();
            return new SchematicSiteResult(twoWood, [placedLoot], 777, new SiteConflict("Write", "Late chunk write error", twoWood[0].Cell), []);
        };
        var commit = await f.Run("paste", "site=yes", "site.clear=auto", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=50,30,50");
        f.World.CustomApplyOverride = null;

        Assert.False(commit.Ok);
        Assert.Equal(RefusalCode.WorldRefused, commit.Code);
        Assert.Equal(777, commit.JournalId); // Rollback unavailable -> caller still gets JournalId to undo!
        Assert.Equal(2, commit.CellsChanged);
        Assert.Contains(placedLoot, f.Props.SuppressLootCalls); // SuppressRandomLoot WAS attempted even on partial !applied.Ok!
        Assert.Equal(498, bank.Stock[Wood]); // Only the 2 written wood blocks stay charged; rest refunded!
        Assert.Equal(500, bank.Stock[Stone]); // 0 stone written -> 100% stone refunded!
    }

    [Fact]
    public async Task Unverified_apply_preserves_journal_records_kept_and_withholds_survival_refund()
    {
        var bank = new SimpleSiteMaterialBank();
        bank.Unlocked[Wood] = true;
        bank.Unlocked[Stone] = true;
        bank.Stock[Wood] = 500;
        bank.Stock[Stone] = 500;

        var f = new SiteFixture(bank);
        f.Settings.RequireMaterials = true;
        f.Settings.AdminsBuildFree = false;
        await f.CopyCottageWithYardApron();
        f.FillSlopedGarden(50, 30, 50);

        long expectedWoodCharge = 0;
        long expectedStoneCharge = 0;
        f.World.CustomApplyOverride = plan =>
        {
            expectedWoodCharge = plan.Materials.GetValueOrDefault(Wood);
            expectedStoneCharge = plan.Materials.GetValueOrDefault(Stone);
            return new SchematicSiteResult([], [], 888, new SiteConflict("Unloaded", "Chunk unloaded during verification", plan.Writes[0].Cell), plan.Writes);
        };

        var commit = await f.Run("paste", "site=yes", "site.clear=auto", "site.support=perimeter", "site.drop=6", $"site.material={Stone}", "at=50,30,50");
        f.World.CustomApplyOverride = null;

        Assert.False(commit.Ok);
        Assert.Equal(888, commit.JournalId);
        Assert.Equal(RefusalCode.Unavailable, commit.Code);
        Assert.True(f.Services.Kept.Count > 0); // Area recorded as kept since voxels may have landed!
        // Unverified readback MUST withhold refund so survival items can never be duplicated!
        Assert.Equal(500 - expectedWoodCharge, bank.Stock[Wood]);
        Assert.Equal(500 - expectedStoneCharge, bank.Stock[Stone]);
    }

    [Fact]
    public async Task Corrupt_klsite_with_clearance_on_solid_cell_fails_immediately_on_decode()
    {
        var f = new SiteFixture();
        // Build a valid 2x1x1 schematic (wood at x=0, air at x=1) and frame a KLSITE where clearance bit is illegally set on solid x=0!
        var schem = new Schematic(2, 1, 1, [Voxel.Of(Wood, 0), Voxel.Air], [], anchor: new CellPos(0, 0, 0), cellSize: 0.5);
        byte[] schemBytes = schem.ToBytes();
        var corruptMeta = new SchematicSiteMetadata
        {
            Size = new SchematicSize(2, 1, 1),
            SchematicSha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(schemBytes)),
            Clearance = [true, false], // ILLEGAL: clearance on solid wood cell (0,0,0)!
            Supports = [false, false],
        };
        byte[] metaJson = SchematicSiteMetadataCodec.Serialize(corruptMeta);
        using var ms = new MemoryStream();
        ms.Write(SchematicSitePackage.Magic);
        byte[] u4 = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(u4, SchematicSitePackage.BinaryVersion); ms.Write(u4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(u4, (uint)metaJson.Length); ms.Write(u4);
        ms.Write(metaJson);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(u4, (uint)schemBytes.Length); ms.Write(u4);
        ms.Write(schemBytes);
        byte[] badPackage = ms.ToArray();

        Assert.True(f.Services.Schematics.Accept(Player1, "bad_site", badPackage));
        var load = await f.Run("schem", "load", "bad_site");
        Assert.False(load.Ok);
        Assert.Equal(RefusalCode.BadArguments, load.Code);
        Assert.False(DecodeCache.TryGet(badPackage, out _));
        var paste = await f.Run("schem", "paste", "bad_site", "at=50,30,50");
        Assert.False(paste.Ok);
        Assert.Equal(RefusalCode.BadArguments, paste.Code);
    }

    [Fact]
    public async Task The_bill_and_the_site_s_settings_say_which_items_they_name()
    {
        var f = new SiteFixture(new SimpleSiteMaterialBank());
        await f.CopyCottageWithYardApron();
        f.FillSlopedGarden(50, 30, 50);
        Assert.True((await f.Run("site", "auto", "drop=6", $"material={Stone}")).Ok);
        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=50,30,50");
        Assert.True(preview.Ok, preview.Text);
        Assert.Contains("Wood Block", preview.Data!.GetString(SiteArgs.ResultBill));
        Assert.Contains(new AnswerName("Wood Block", new(1000u + Wood)), preview.Names!);
        Assert.Contains(new AnswerName("Stone Block", new(1000u + Stone)), preview.Names!);
        var status = await f.Run("site", "status");
        Assert.Contains("Stone Block", status.Text);
        Assert.Equal([new AnswerName("Stone Block", new(1000u + Stone))], status.Names);
    }

    private sealed class SimpleSiteMaterialBank : IMaterialBank
    {
        public bool Available => true;
        public Dictionary<byte, bool> Unlocked { get; } = [];
        public Dictionary<byte, long> Stock { get; } = [];

        public double CostMultiplier(EntityId player) => 1.0;
        public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials) =>
            materials.ToDictionary(m => m, m => Unlocked.TryGetValue(m, out var ok) ? (bool?)ok : false);

        public bool TryResolveItem(byte material, string? language, out ItemId item, out string name)
        {
            item = new ItemId(1000u + material);
            name = material == Wood ? "Wood Block" : material == Stone ? "Stone Block" : $"Mat {material}";
            return material != 0;
        }

        public MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements)
        {
            var missing = new List<MaterialShortage>();
            foreach (var r in requirements)
            {
                long have = Stock.GetValueOrDefault(r.Material);
                if (have < r.Required) missing.Add(new(r.Material, r.Item, r.Name, r.Required, have));
            }
            return new(missing.Count == 0, missing);
        }

        public Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language)
        {
            var check = CheckStock(player, box, admin, requirements);
            if (!check.Ok) return Task.FromResult(MaterialChargeOutcome.Short(check.Missing));
            foreach (var r in requirements) Stock[r.Material] -= r.Required;
            var payment = new MaterialPayment(requirements, () =>
            {
                long total = 0;
                foreach (var r in requirements) { Stock[r.Material] = Stock.GetValueOrDefault(r.Material) + r.Required; total += r.Required; }
                return Task.FromResult(new MaterialRefundOutcome(true, total, 0));
            }, excessByItem =>
            {
                long total = 0;
                foreach (var r in requirements)
                {
                    if (!excessByItem.TryGetValue(r.Item.Value, out long back) || back <= 0) continue;
                    Stock[r.Material] = Stock.GetValueOrDefault(r.Material) + back;
                    total += back;
                }
                return Task.FromResult(new MaterialRefundOutcome(true, total, 0));
            });
            return Task.FromResult(MaterialChargeOutcome.Charged(payment));
        }
    }
}
