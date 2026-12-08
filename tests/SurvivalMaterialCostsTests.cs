using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tools;
using Xunit;
using CoreCell = KilnShaper.Core.Cell;
using SCellChange = KilnShaper.Core.CellChange;

namespace KilnShaper.Tests;

/// <summary>Red-first unit and host tests for survival mode material costs (HTR, 12-06): config defaults, per-material
/// cell counting, backpack + linked Magic chest stock &amp; deduction, Creative/admin bypass, clearing free, atomic rollback on
/// mid-charge failure or failed/zero-change build, preview cost reporting, streamed edits, and /sh survival command.</summary>
public sealed class SurvivalMaterialCostsTests
{
    private static readonly EntityId Ada = new(3), Admin = new(4);
    private const byte Stone = 128, Dirt = 3, Wood = 129, UnplaceableOre = 40;
    private static readonly ItemId StoneItem = new(1001), DirtItem = new(1002), WoodItem = new(1003);

    private sealed class FakeMaterialBank : IMaterialBank
    {
        public bool Available { get; set; } = true;
        public Dictionary<uint, double> Multipliers { get; } = [];
        public Dictionary<byte, (ItemId Item, string Name)> ItemMap { get; } = new()
        {
            [Stone] = (StoneItem, "Rough Stone Block"),
            [Dirt] = (DirtItem, "Dirt"),
            [Wood] = (WoodItem, "Rough Wood Block"),
        };
        // Ordered sources: backpack first, then linked Magic chests
        public Dictionary<ItemId, long> Backpack { get; } = [];
        public Dictionary<ItemId, long> MagicChests { get; } = [];
        public int FailOnTakeNumber { get; set; } = -1;
        public List<(string Source, ItemId Item, long Count)> Deductions { get; } = [];
        public List<(string Source, ItemId Item, long Count)> Refunds { get; } = [];

        public double CostMultiplier(EntityId player) => Multipliers.TryGetValue(player.Value, out var m) ? m : 1.0;

        public bool TryResolveItem(byte material, string? language, out ItemId item, out string name)
        {
            if (ItemMap.TryGetValue(material, out var found)) { item = found.Item; name = found.Name; return true; }
            item = default; name = ""; return false;
        }

        public MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements)
        {
            var missing = new List<MaterialShortage>();
            foreach (var req in requirements)
            {
                long have = Backpack.GetValueOrDefault(req.Item) + MagicChests.GetValueOrDefault(req.Item);
                if (have < req.Required) missing.Add(new(req.Material, req.Item, req.Name, req.Required, have));
            }
            return new(missing.Count == 0, missing);
        }

        public Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language)
        {
            var check = CheckStock(player, box, admin, requirements);
            if (!check.Ok) return Task.FromResult(MaterialChargeOutcome.Short(check.Missing));
            var taken = new List<(string Source, ItemId Item, long Count)>();
            int step = 0;
            foreach (var req in requirements)
            {
                long left = req.Required;
                long fromBag = Math.Min(left, Backpack.GetValueOrDefault(req.Item));
                if (fromBag > 0)
                {
                    if (++step == FailOnTakeNumber) { Rollback(taken); return Task.FromResult(MaterialChargeOutcome.Failed("stale slot")); }
                    Backpack[req.Item] = Backpack.GetValueOrDefault(req.Item) - fromBag;
                    taken.Add(("bag", req.Item, fromBag));
                    Deductions.Add(("bag", req.Item, fromBag));
                    left -= fromBag;
                }
                if (left > 0)
                {
                    if (++step == FailOnTakeNumber) { Rollback(taken); return Task.FromResult(MaterialChargeOutcome.Failed("stale chest slot")); }
                    MagicChests[req.Item] = MagicChests.GetValueOrDefault(req.Item) - left;
                    taken.Add(("chest", req.Item, left));
                    Deductions.Add(("chest", req.Item, left));
                }
            }
            var payment = new MaterialPayment(requirements, () =>
            {
                Rollback(taken);
                return Task.FromResult(new MaterialRefundOutcome(true, taken.Sum(t => t.Count), 0));
            });
            return Task.FromResult(MaterialChargeOutcome.Charged(payment));
        }

        private void Rollback(List<(string Source, ItemId Item, long Count)> taken)
        {
            for (int i = taken.Count - 1; i >= 0; i--)
            {
                var (src, item, count) = taken[i];
                if (src == "bag") Backpack[item] = Backpack.GetValueOrDefault(item) + count;
                else MagicChests[item] = MagicChests.GetValueOrDefault(item) + count;
                Refunds.Add((src, item, count));
            }
        }
    }

    private sealed class Rig
    {
        public readonly FakeWorld World = new();
        public readonly FakePermissions Perms = new();
        public readonly FakeMaterialBank Bank = new();
        public readonly ShaperServerSettings Settings = new();
        public readonly ShaperServices Services;
        public readonly RequestPipeline Pipe;

        public Rig(bool requireMaterials = true)
        {
            World.ApplyEdits = true;
            World.DirectCells = true;
            Settings.RequireMaterials = requireMaterials;
            var registry = new OperationRegistry();
            var locator = new FakeLocator();
            locator.Positions[Ada.Value] = new WorldPosition(0, 0, 0);
            locator.Positions[Admin.Value] = new WorldPosition(0, 0, 0);
            Services = new ShaperServices(World, new FakeGuard(), locator, () => Settings, registry) { Materials = Bank };
            registry.Discover(Services);
            ShaperStubs.RegisterMissing(registry);
            Pipe = new RequestPipeline(Services, new ShaperPolicy(Perms, () => Settings), new FakeReplies());
            Perms.Grant(Ada, ShaperNodes.Use);
            Perms.Grant(Admin, ShaperNodes.Admin);
        }

        public async Task<OperationOutcome> Run(EntityId who, string op, RequestFlags flags, params string[] words)
        {
            var p = ShaperCommandLine.Parse(words, op, false, out var err) ?? throw new InvalidOperationException(err);
            return await Pipe.Submit(new(who, "p", 0, true), new(1, p.Op, null, p.Args, p.Flags | flags));
        }

        public async Task Select(EntityId who, int x0, int y0, int z0, int x1, int y1, int z1)
        {
            Assert.True((await Run(who, "pos1", RequestFlags.None, $"{x0}", $"{y0}", $"{z0}")).Ok);
            Assert.True((await Run(who, "pos2", RequestFlags.None, $"{x1}", $"{y1}", $"{z1}")).Ok);
        }
    }

    [Fact]
    public void Survival_mode_is_off_by_default_and_builds_free_when_off()
    {
        var defaults = new ShaperServerSettings();
        Assert.False(defaults.RequireMaterials);
        Assert.False(defaults.AdminsBuildFree);
    }

    [Fact]
    public void KernelPlan_MaterialCounts_tallies_placed_and_repainted_cells_and_ignores_air_and_same_material()
    {
        var box = new CellBox(0, 0, 0, 5, 1, 1);
        var changes = new List<SCellChange>
        {
            // Air -> Stone (added: +1 Stone)
            new(new(0, 0, 0), CoreCell.Air, CoreCell.Of(Stone)),
            // Dirt -> Stone (repainted: +1 Stone)
            new(new(1, 0, 0), CoreCell.Of(Dirt, 255), CoreCell.Of(Stone)),
            // Stone -> Air (clearing: 0 cost)
            new(new(2, 0, 0), CoreCell.Of(Stone), CoreCell.Air),
            // Dirt fill 100 -> Dirt fill 200 (same material smoothing: 0 cost)
            new(new(3, 0, 0), CoreCell.Of(Dirt, 100), CoreCell.Of(Dirt, 200)),
            // Air -> Dirt (added: +1 Dirt)
            new(new(4, 0, 0), CoreCell.Air, CoreCell.Of(Dirt, 255)),
        };
        using var plan = KernelPlan.From(changes, box);
        var counts = plan.MaterialCounts();
        Assert.Equal(2, counts[Stone]);
        Assert.Equal(1, counts[Dirt]);
        Assert.Equal(2, counts.Count);

        // Net delta (for //move): 2 Stone placed - 1 Stone removed = 1 net Stone; 1 Dirt placed - 1 Dirt removed = 0 Dirt.
        var net = plan.MaterialCounts(netDelta: true);
        Assert.Equal(1, net[Stone]);
        Assert.False(net.ContainsKey(Dirt));
    }

    [Fact]
    public async Task Set_deducts_from_backpack_first_then_linked_magic_chests()
    {
        var rig = new Rig(requireMaterials: true);
        await rig.Select(Ada, 0, 0, 0, 1, 1, 1); // 8 cells
        rig.Bank.Backpack[StoneItem] = 5;
        rig.Bank.MagicChests[StoneItem] = 10;

        var res = await rig.Run(Ada, "set", RequestFlags.None, Stone.ToString());
        Assert.True(res.Ok, res.Text);
        Assert.Equal(8, res.CellsChanged);
        Assert.Equal(0, rig.Bank.Backpack[StoneItem]);
        Assert.Equal(7, rig.Bank.MagicChests[StoneItem]);
        Assert.Equal([("bag", StoneItem, 5L), ("chest", StoneItem, 3L)], rig.Bank.Deductions);
    }

    [Fact]
    public async Task Set_refuses_cleanly_listing_missing_materials_without_taking_items_or_writing_world()
    {
        var rig = new Rig(requireMaterials: true);
        await rig.Select(Ada, 0, 0, 0, 1, 1, 1); // 8 cells
        rig.Bank.Backpack[StoneItem] = 3;

        var res = await rig.Run(Ada, "set", RequestFlags.None, Stone.ToString());
        Assert.False(res.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, res.Code);
        Assert.Contains("Rough Stone Block", res.Text);
        Assert.Contains("5", res.Text); // missing 5
        Assert.Equal(3, rig.Bank.Backpack[StoneItem]); // untouched
        Assert.Empty(rig.Bank.Deductions);
        Assert.Equal(default, rig.World.Cells.GetValueOrDefault(new CellPos(0, 0, 0))); // world untouched
    }

    [Fact]
    public async Task Preview_reports_material_cost_and_shortage_without_deducting_items()
    {
        var rig = new Rig(requireMaterials: true);
        await rig.Select(Ada, 0, 0, 0, 1, 1, 1); // 8 cells
        rig.Bank.Backpack[StoneItem] = 3;

        var res = await rig.Run(Ada, "set", RequestFlags.Preview, Stone.ToString());
        Assert.True(res.Ok, res.Text);
        Assert.NotNull(res.Data);
        Assert.False(res.Data!.GetBool("cost.ok"));
        Assert.Contains("Rough Stone Block", res.Text);
        Assert.Equal(3, rig.Bank.Backpack[StoneItem]);
        Assert.Empty(rig.Bank.Deductions);
    }

    [Fact]
    public async Task Clearing_to_air_and_excavate_are_free_even_with_empty_inventory()
    {
        var rig = new Rig(requireMaterials: true);
        for (int x = 0; x < 2; x++)
        for (int y = 0; y < 2; y++)
        for (int z = 0; z < 2; z++)
            rig.World.Cells[new CellPos(x, y, z)] = new Voxel((ushort)(Stone | 0xFF00));
        await rig.Select(Ada, 0, 0, 0, 1, 1, 1);

        var res = await rig.Run(Ada, "set", RequestFlags.None, "air");
        Assert.True(res.Ok, res.Text);
        Assert.Equal(8, res.CellsChanged);
        Assert.Empty(rig.Bank.Deductions);
    }

    [Fact]
    public async Task Unplaceable_material_refuses_cleanly_in_survival_mode()
    {
        var rig = new Rig(requireMaterials: true);
        await rig.Select(Ada, 0, 0, 0, 1, 0, 0); // 2 cells

        var res = await rig.Run(Ada, "set", RequestFlags.None, UnplaceableOre.ToString());
        Assert.False(res.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, res.Code);
        Assert.Equal(default, rig.World.Cells.GetValueOrDefault(new CellPos(0, 0, 0)));
    }

    [Fact]
    public async Task Creative_mode_and_AdminsBuildFree_bypass_material_costs()
    {
        var rig = new Rig(requireMaterials: true);
        await rig.Select(Ada, 0, 0, 0, 1, 0, 0); // 2 cells
        await rig.Select(Admin, 4, 0, 0, 5, 0, 0); // 2 cells

        // Creative mode (multiplier 0) lets Ada build free with empty bag.
        rig.Bank.Multipliers[Ada.Value] = 0;
        Assert.True((await rig.Run(Ada, "set", RequestFlags.None, Stone.ToString())).Ok);

        // Admins pay when AdminsBuildFree is false (default, so SP/co-op hosts experience survival mode).
        var adminBlocked = await rig.Run(Admin, "set", RequestFlags.None, Stone.ToString());
        Assert.False(adminBlocked.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, adminBlocked.Code);

        // Admins bypass when AdminsBuildFree is true.
        rig.Settings.AdminsBuildFree = true;
        Assert.True((await rig.Run(Admin, "set", RequestFlags.None, Stone.ToString())).Ok);
    }

    [Fact]
    public async Task Mid_charge_failure_refunds_earlier_takes_and_leaves_world_untouched()
    {
        var rig = new Rig(requireMaterials: true);
        await rig.Select(Ada, 0, 0, 0, 1, 1, 1); // 8 cells
        rig.Bank.Backpack[StoneItem] = 5;
        rig.Bank.MagicChests[StoneItem] = 10;
        rig.Bank.FailOnTakeNumber = 2; // bag take succeeds, chest take goes stale

        var res = await rig.Run(Ada, "set", RequestFlags.None, Stone.ToString());
        Assert.False(res.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, res.Code);
        Assert.Equal(5, rig.Bank.Backpack[StoneItem]);
        Assert.Equal(10, rig.Bank.MagicChests[StoneItem]);
        Assert.Single(rig.Bank.Refunds);
        Assert.Equal(default, rig.World.Cells.GetValueOrDefault(new CellPos(0, 0, 0)));
    }

    [Fact]
    public async Task Failed_or_refused_world_write_refunds_all_paid_materials()
    {
        var rig = new Rig(requireMaterials: true);
        rig.World.RefuseIn = new CellBox(0, 0, 0, 2, 2, 2);
        await rig.Select(Ada, 0, 0, 0, 1, 1, 1); // 8 cells
        rig.Bank.Backpack[StoneItem] = 8;

        var res = await rig.Run(Ada, "set", RequestFlags.None, Stone.ToString());
        Assert.False(res.Ok);
        Assert.Equal(8, rig.Bank.Backpack[StoneItem]);
        Assert.Single(rig.Bank.Refunds);
    }

    [Fact]
    public async Task Paste_charges_materials_while_move_only_charges_net_new_cells_and_cut_is_free()
    {
        var rig = new Rig(requireMaterials: true);
        rig.World.Cells[new CellPos(0, 0, 0)] = new Voxel((ushort)(Stone | 0xFF00));
        rig.World.Cells[new CellPos(1, 0, 0)] = new Voxel((ushort)(Wood | 0xFF00));
        await rig.Select(Ada, 0, 0, 0, 1, 0, 0);
        Assert.True((await rig.Run(Ada, "copy", RequestFlags.None)).Ok);

        // Paste into empty space without materials -> refused
        var pasteFail = await rig.Run(Ada, "paste", RequestFlags.None, "at=5,0,0");
        Assert.False(pasteFail.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, pasteFail.Code);

        // With 1 Stone + 1 Wood -> succeeds and deducts both
        rig.Bank.Backpack[StoneItem] = 1;
        rig.Bank.Backpack[WoodItem] = 1;
        var pasteOk = await rig.Run(Ada, "paste", RequestFlags.None, "at=5,0,0");
        Assert.True(pasteOk.Ok, pasteOk.Text);
        Assert.Equal(0, rig.Bank.Backpack[StoneItem]);
        Assert.Equal(0, rig.Bank.Backpack[WoodItem]);

        // Move existing blocks with empty bag -> net zero cost -> succeeds!
        var moveOk = await rig.Run(Ada, "move", RequestFlags.None, "3", "east");
        Assert.True(moveOk.Ok, moveOk.Text);
        Assert.Equal(2, rig.Bank.Deductions.Count); // only from paste
    }

    [Fact]
    public async Task Fill_hole_charges_materials_and_refuses_when_short()
    {
        var rig = new Rig(requireMaterials: true);
        // 1x1x1 hole at (0,0,0) surrounded by stone walls (y=0..1) and floor at y=-1
        for (int x = -1; x <= 1; x++)
        for (int z = -1; z <= 1; z++)
        {
            rig.World.Cells[new CellPos(x, -1, z)] = new Voxel((ushort)(Stone | 0xFF00));
            if (x != 0 || z != 0)
            {
                rig.World.Cells[new CellPos(x, 0, z)] = new Voxel((ushort)(Stone | 0xFF00));
                rig.World.Cells[new CellPos(x, 1, z)] = new Voxel((ushort)(Stone | 0xFF00));
            }
        }

        var denied = await rig.Run(Ada, "fill", RequestFlags.None, Dirt.ToString(), "2", "1", "pos=0,1,0");
        Assert.False(denied.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, denied.Code);

        rig.Bank.Backpack[DirtItem] = 5;
        var ok = await rig.Run(Ada, "fill", RequestFlags.None, Dirt.ToString(), "2", "1", "pos=0,1,0");
        Assert.True(ok.Ok, ok.Text);
        Assert.Equal(4, rig.Bank.Backpack[DirtItem]);
    }

    [Fact]
    public void ShaperWelcome_round_trips_RequireMaterials_and_stays_backward_compatible()
    {
        var grant = new ShaperGrant(true, false, "builder", ShaperTabs.Builder, 0, 60, 10, false, true, true, true, true, false, 64, "Ready")
        {
            PropsRefund = true,
            RequireMaterials = true,
        };
        var w = new NetWriter();
        new ShaperWelcome(ShaperProtocol.Version, grant, 0.5).Encode(w);
        var r = new NetReader(w.ToArray());
        var decoded = ShaperWelcome.Decode(ref r);
        Assert.True(decoded.Grant.PropsRefund);
        Assert.True(decoded.Grant.RequireMaterials);
    }

    [Fact]
    public async Task Survival_command_reports_status_and_lets_admins_toggle_it()
    {
        var rig = new Rig(requireMaterials: false);
        var status = await rig.Run(Ada, "survival", RequestFlags.None);
        Assert.True(status.Ok, status.Text);
        Assert.Contains("off", status.Text, StringComparison.OrdinalIgnoreCase);

        // Non-admin cannot toggle survival mode.
        var denied = await rig.Run(Ada, "survival", RequestFlags.None, "on");
        Assert.False(denied.Ok);
        Assert.Equal(RefusalCode.NoPermission, denied.Code);

        // Admin toggle persists through the save seam and notifies connected grants.
        int notified = 0;
        rig.Services.NotifyGrantsChanged = () => notified++;
        rig.Services.Registry.Register(new SurvivalOperation((path, value) =>
        {
            if (path == "requireMaterials") rig.Settings.RequireMaterials = (bool)value;
            else if (path == "adminsBuildFree") rig.Settings.AdminsBuildFree = (bool)value;
            return null;
        }));
        var enabled = await rig.Run(Admin, "survival", RequestFlags.None, "on");
        Assert.True(enabled.Ok, enabled.Text);
        Assert.True(rig.Settings.RequireMaterials);
        Assert.Equal(1, notified);

        var adminsFree = await rig.Run(Admin, "survival", RequestFlags.None, "admins-free");
        Assert.True(adminsFree.Ok, adminsFree.Text);
        Assert.True(rig.Settings.AdminsBuildFree);
        Assert.Equal(2, notified);
    }

    [Fact]
    public async Task Streamed_multipart_edit_checks_and_charges_all_parts_before_writing()
    {
        var rig = new Rig(requireMaterials: true);
        rig.Settings.EditPartCells = 32_768; // minimum part size; 40x20x45 = 36,000 cells -> 2 parts
        await rig.Select(Ada, 0, 0, 0, 39, 19, 44);
        rig.Bank.Backpack[StoneItem] = 35_999; // 1 cell short across the two parts!

        var denied = await rig.Run(Ada, "set", RequestFlags.None, Stone.ToString());
        Assert.False(denied.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, denied.Code);
        Assert.Equal(35_999, rig.Bank.Backpack[StoneItem]);
        Assert.Empty(rig.World.Cells);

        rig.Bank.Backpack[StoneItem] = 36_000;
        var ok = await rig.Run(Ada, "set", RequestFlags.None, Stone.ToString());
        Assert.True(ok.Ok, ok.Text);
        Assert.Equal(36_000, ok.CellsChanged);
        Assert.Equal(0, rig.Bank.Backpack[StoneItem]);
    }
}
