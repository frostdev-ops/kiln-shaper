using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;
using CoreCurve = KilnShaper.Core.Selections.Curve;
using CoreCurveSection = KilnShaper.Core.Selections.CurveSection;

namespace KilnShaper.Tests;

/// <summary>Red-first host and panel tests for the follow-ground Path maker (ewabsgm, 12-07).</summary>
public sealed class PathOperationTests
{
    private static readonly EntityId Ada = new(11);
    private const byte Grass = 1, Dirt = 3, Road = 7;
    private static readonly ItemId RoadItem = new(2007);

    private sealed class TestBank : IMaterialBank
    {
        public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials) =>
            materials.ToDictionary(m => m, _ => (bool?)true);
        public bool Available => true;
        public Dictionary<ItemId, long> Bag { get; } = [];
        public Dictionary<ItemId, long> Chests { get; } = [];
        public List<(string Source, long Count)> Takes { get; } = [];

        public double CostMultiplier(EntityId player) => 1.0;

        public bool TryResolveItem(byte material, string? language, out ItemId item, out string name)
        {
            if (material == Road) { item = RoadItem; name = "Stone Road"; return true; }
            item = default; name = ""; return false;
        }

        public MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements)
        {
            var missing = new List<MaterialShortage>();
            foreach (var r in requirements)
            {
                long have = Bag.GetValueOrDefault(r.Item) + Chests.GetValueOrDefault(r.Item);
                if (have < r.Required) missing.Add(new(r.Material, r.Item, r.Name, r.Required, have));
            }
            return new(missing.Count == 0, missing);
        }

        public Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language)
        {
            var check = CheckStock(player, box, admin, requirements);
            if (!check.Ok) return Task.FromResult(MaterialChargeOutcome.Short(check.Missing));
            var taken = new List<(string Source, ItemId Item, long Count)>();
            foreach (var r in requirements)
            {
                long left = r.Required;
                long fromBag = Math.Min(left, Bag.GetValueOrDefault(r.Item));
                if (fromBag > 0)
                {
                    Bag[r.Item] -= fromBag;
                    taken.Add(("bag", r.Item, fromBag));
                    Takes.Add(("bag", fromBag));
                    left -= fromBag;
                }
                if (left > 0)
                {
                    Chests[r.Item] -= left;
                    taken.Add(("chest", r.Item, left));
                    Takes.Add(("chest", left));
                }
            }
            return Task.FromResult(MaterialChargeOutcome.Charged(new MaterialPayment(requirements, () =>
            {
                foreach (var (src, item, count) in taken)
                {
                    if (src == "bag") Bag[item] = Bag.GetValueOrDefault(item) + count;
                    else Chests[item] = Chests.GetValueOrDefault(item) + count;
                }
                return Task.FromResult(new MaterialRefundOutcome(true, taken.Sum(t => t.Count), 0));
            })));
        }
    }

    private sealed class Rig
    {
        public readonly FakeWorld World = new();
        public readonly FakePermissions Perms = new();
        public readonly FakeGuard Guard = new();
        public readonly TestBank Bank = new();
        public readonly ShaperServerSettings Settings = new();
        public readonly ShaperServices Services;
        public readonly RequestPipeline Pipe;

        public Rig(bool survival = false)
        {
            Adapters.CoreSelection.Register();
            World.ApplyEdits = true;
            World.DirectCells = true;
            World.CellHistory = new FakeCellHistory(World);
            Settings.RequireMaterials = survival;
            var registry = new OperationRegistry();
            var locator = new FakeLocator();
            locator.Positions[Ada.Value] = new WorldPosition(0, 5, 0);
            Services = new ShaperServices(World, Guard, locator, () => Settings, registry) { Materials = Bank };
            registry.Discover(Services);
            ShaperStubs.RegisterMissing(registry);
            Pipe = new RequestPipeline(Services, new ShaperPolicy(Perms, () => Settings), new FakeReplies());
            Perms.Grant(Ada, ShaperNodes.Use);
        }

        public async Task<OperationOutcome> Run(string op, RequestFlags flags, params string[] words)
        {
            var p = ShaperCommandLine.Parse(words, op, false, out var err) ?? throw new InvalidOperationException(err);
            return await Pipe.Submit(new(Ada, "ada", 0, true), new(1, p.Op, null, p.Args, p.Flags | flags));
        }

        public void FillHill(int x0, int x1, int z0, int z1, Func<int, int, int> topAt)
        {
            for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                int top = topAt(x, z);
                for (int y = 0; y <= top; y++)
                    World.Cells[new CellPos(x, y, z)] = new Voxel((ushort)(Grass | 0xFF00));
            }
        }

        public async Task MakeCurve(int width, params (int X, int Y, int Z)[] points)
        {
            Assert.True((await Run("sel", RequestFlags.None, "curve", "flat")).Ok);
            Assert.True((await Run("curve", RequestFlags.None, $"width={width}")).Ok);
            foreach (var (x, y, z) in points)
                Assert.True((await Run("curve", RequestFlags.None, "add", $"{x}", $"{y}", $"{z}")).Ok);
        }
    }

    [Fact]
    public async Task Path_command_follows_hill_surface_previews_applies_and_undoes()
    {
        var rig = new Rig(survival: false);
        int Top(int x, int z) => x is >= 3 and <= 7 ? 5 + (5 - Math.Abs(x - 5)) : 5; // rises to y=10 at x=5
        rig.FillHill(-3, 13, -4, 4, Top);
        await rig.MakeCurve(width: 3, (0, 5, 0), (10, 5, 0));

        var preview = await rig.Run("path", RequestFlags.Preview, Road.ToString());
        Assert.True(preview.Ok, preview.Text);
        Assert.True(preview.Data!.GetLong("cells") > 0);
        // World untouched after preview
        Assert.Equal(Grass, rig.World.Cells[new CellPos(5, 10, 0)].Material);

        var applied = await rig.Run("path", RequestFlags.None, Road.ToString());
        Assert.True(applied.Ok, applied.Text);
        Assert.Equal(Road, rig.World.Cells[new CellPos(5, 10, 0)].Material); // hill crest painted!
        Assert.Equal(Road, rig.World.Cells[new CellPos(0, 5, 0)].Material);
        Assert.Equal(Road, rig.World.Cells[new CellPos(10, 5, 0)].Material);
        Assert.Equal(Grass, rig.World.Cells[new CellPos(5, 5, 0)].Material); // interior at marker Y untouched!

        // Undo restores the hillside
        var undo = await rig.Run("undo", RequestFlags.None);
        Assert.True(undo.Ok, undo.Text);
        Assert.Equal(Grass, rig.World.Cells[new CellPos(5, 10, 0)].Material);
    }

    [Fact]
    public async Task A_long_diagonal_path_reads_no_more_than_a_group_with_a_size_limit_may()
    {
        // 201 x 201 x 51 cells and a border to look at for a path one cell wide.
        var rig = new Rig();
        await rig.MakeCurve(width: 1, (0, 5, 0), (200, 5, 200));
        rig.Settings.EditPartCells = 32_768;
        rig.Settings.Builder.MaxSelectionCells = 1000;
        var refused = await rig.Run("path", RequestFlags.Preview, Road.ToString());
        Assert.Equal((RefusalCode.TooLarge, "That path spans too much ground to look at in one piece. Make it shorter, or split it in parts."), (refused.Code, refused.Text));
        Assert.Empty(rig.World.DirectReads);
        Assert.Empty(rig.World.ReadIntos);

        // A higher limit, or a bigger part, lets it through; so does no limit.
        rig.Settings.Builder.MaxSelectionCells = 1_000_000;
        Assert.NotEqual(RefusalCode.TooLarge, (await rig.Run("path", RequestFlags.Preview, Road.ToString())).Code);
        rig.Settings.Builder.MaxSelectionCells = 1000;
        rig.Settings.EditPartCells = 1 << 22;
        Assert.NotEqual(RefusalCode.TooLarge, (await rig.Run("path", RequestFlags.Preview, Road.ToString())).Code);
        rig.Settings.EditPartCells = 32_768;
        rig.Settings.Builder.MaxSelectionCells = 0;
        Assert.NotEqual(RefusalCode.TooLarge, (await rig.Run("path", RequestFlags.Preview, Road.ToString())).Code);
    }

    [Fact]
    public async Task Path_command_refuses_when_selection_is_not_a_curve()
    {
        var rig = new Rig();
        Assert.True((await rig.Run("pos1", RequestFlags.None, "0", "0", "0")).Ok);
        Assert.True((await rig.Run("pos2", RequestFlags.None, "4", "4", "4")).Ok);

        var res = await rig.Run("path", RequestFlags.None, Road.ToString());
        Assert.False(res.Ok);
        Assert.Equal(RefusalCode.NoSelection, res.Code);
    }

    [Fact]
    public async Task Path_command_charges_survival_materials_from_bag_and_magic_chests_and_keeps_clearing_free()
    {
        var rig = new Rig(survival: true);
        rig.FillHill(-3, 9, -3, 3, (x, _) => 4 + (x >= 3 ? 2 : 0)); // step up from y=4 to y=6
        // Add an overhanging obstacle 2 cells above the ground at (1, 6, 0) (air at y=5) to clear with clear=2
        rig.World.Cells[new CellPos(1, 6, 0)] = new Voxel((ushort)(Dirt | 0xFF00));
        await rig.MakeCurve(width: 1, (0, 4, 0), (5, 6, 0));

        // Preview reports exact cost and shortage when empty
        var preview = await rig.Run("path", RequestFlags.Preview, Road.ToString(), "clear=2");
        Assert.True(preview.Ok, preview.Text);
        Assert.False(preview.Data!.GetBool("cost.ok"));
        Assert.Contains("Stone Road", preview.Text);

        // Apply refused when short
        var denied = await rig.Run("path", RequestFlags.None, Road.ToString(), "clear=2");
        Assert.False(denied.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, denied.Code);

        // Give split stock: 3 in bag + 20 in Magic chest -> deducts bag first, then chest (clearing obstacle costs 0!)
        rig.Bank.Bag[RoadItem] = 3;
        rig.Bank.Chests[RoadItem] = 20;
        var ok = await rig.Run("path", RequestFlags.None, Road.ToString(), "clear=2");
        Assert.True(ok.Ok, ok.Text);
        Assert.Equal(0, rig.Bank.Bag[RoadItem]);
        Assert.True(rig.Bank.Chests[RoadItem] < 20);
        // Overhanging obstacle above surface was cleared
        Assert.Equal(0, rig.World.Cells.GetValueOrDefault(new CellPos(1, 6, 0)).Raw);
    }

    [Fact]
    public async Task Path_command_supports_width_depth_clear_and_refuses_air()
    {
        var rig = new Rig();
        rig.FillHill(-4, 10, -4, 4, (_, _) => 4);
        await rig.MakeCurve(width: 1, (0, 4, 0), (4, 4, 0));

        var airRefused = await rig.Run("path", RequestFlags.None, "air");
        Assert.False(airRefused.Ok);
        Assert.Equal(RefusalCode.BadArguments, airRefused.Code);

        var ok = await rig.Run("path", RequestFlags.None, Road.ToString(), "width=5", "depth=2");
        Assert.True(ok.Ok, ok.Text);
        Assert.Equal(Road, rig.World.Cells[new CellPos(2, 4, 2)].Material);
        Assert.Equal(Road, rig.World.Cells[new CellPos(2, 3, 0)].Material);
    }

    [Fact]
    public void Panel_exposes_Make_path_in_Fill_sector_and_requires_curve_selection_to_preview()
    {
        var fill = ShaperJobs.ById("fill")!;
        var path = Assert.Single(fill.Variants, v => v.Id == "fill.path");
        Assert.Equal("path", path.Op);
        Assert.Equal(JobKind.Area, path.Kind);
        Assert.True(path.NeedsMaterial);
        Assert.True(PanelArt.HasGlyph(path.Icon));
        Assert.Equal("tapestry", fill.Variants[^1].Op);

        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.SetMaterial(Road);

        // Cuboid selection -> EnterLine says Curve markers are needed first.
        session.Selection = new(1, new(SelectionShape.Cuboid, new CellBox(0, 0, 0, 4, 4, 4), 1, []), new(0, 0, 0), new(3, 3, 3), 64);
        Assert.True(panel.Choose("fill", "fill.path"));
        var needCurve = panel.EnterLine();
        Assert.False(needCurve.Ready);

        // Curve selection -> EnterLine becomes ready and draft emits op="path" with depth within protocol arg limit!
        var curveWire = new CurveWire((byte)CoreCurveSection.Flat, false, CoreCurve.DefaultRadius, 6, 1,
            [(new CellPos(0, 4, 0), 100), (new CellPos(10, 4, 0), 100)]);
        session.Selection = new(2, new(SelectionShape.Curve, new CellBox(0, 4, -3, 11, 1, 7), 1, [], curveWire), null, null, 66);
        var ready = panel.EnterLine();
        Assert.True(ready.Ready, ready.Reason);

        var draft = panel.DraftFor(path);
        Assert.Equal("path", draft.Operation);
        Assert.Equal(Road.ToString(), draft.Parameters![ShaperToolIds.Material]);
        Assert.True(draft.Parameters.Count + 6 <= ShaperProtocol.MaxArgs);
    }

    [Fact]
    public async Task Path_command_protects_altars_within_vertical_SearchBounds_below_markers_and_refunds_partial_failure()
    {
        var rig = new Rig(survival: true);
        rig.FillHill(-2, 10, -2, 2, (_, _) => 4);
        // Elevated curve markers sit at y=16, while the ground and a protected Flame Altar sit below at y=4.
        await rig.MakeCurve(width: 3, (0, 16, 0), (8, 16, 0));
        rig.Guard.Protected.Add((new CellBox(4, 4, 0, 1, 1, 1), new GuardedObject(new EntityId(77), "Flame Altar", new WorldPosition(2, 2, 0))));

        var blocked = await rig.Run("path", RequestFlags.None, Road.ToString(), "search=20");
        Assert.False(blocked.Ok);
        Assert.Equal(RefusalCode.Protected, blocked.Code);

        // Even with clearing, protection refuses if an altar lies inside clearAbove search bounds too!
        rig.Guard.Protected.Clear();
        rig.Guard.Protected.Add((new CellBox(4, 8, 0, 1, 1, 1), new GuardedObject(new EntityId(78), "Flame Altar", new WorldPosition(2, 4, 0))));
        var clearBlocked = await rig.Run("path", RequestFlags.None, Road.ToString(), "search=20", "clear=5");
        Assert.False(clearBlocked.Ok);
        Assert.Equal(RefusalCode.Protected, clearBlocked.Code);
    }
}
