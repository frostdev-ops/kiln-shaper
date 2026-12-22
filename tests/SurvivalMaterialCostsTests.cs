using Kiln;
using KilnHarness = Kiln.TestKit.KilnHarness;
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
        public Dictionary<(uint Player, byte Material), bool?> UnlockState { get; } = [];
        public int StockChecks { get; private set; }
        public int UnlockChecks { get; private set; }
        public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials)
        {
            UnlockChecks++;
            return materials.ToDictionary(m => m, m => UnlockState.GetValueOrDefault((player.Value, m), true));
        }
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
            StockChecks++;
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
            var payment = new MaterialPayment(
                requirements,
                () =>
                {
                    Rollback(taken);
                    return Task.FromResult(new MaterialRefundOutcome(true, taken.Sum(t => t.Count), 0));
                },
                excess => Task.FromResult(RefundExcess(taken, excess)));
            return Task.FromResult(MaterialChargeOutcome.Charged(payment));
        }

        private MaterialRefundOutcome RefundExcess(List<(string Source, ItemId Item, long Count)> taken, IReadOnlyDictionary<uint, long> excess)
        {
            var remaining = new Dictionary<uint, long>(excess);
            long refunded = 0;
            for (int i = taken.Count - 1; i >= 0; i--)
            {
                var (src, item, count) = taken[i];
                long need = remaining.GetValueOrDefault(item.Value);
                if (need <= 0) continue;
                long give = Math.Min(need, count);
                remaining[item.Value] = need - give;
                if (src == "bag") Backpack[item] = Backpack.GetValueOrDefault(item) + give;
                else MagicChests[item] = MagicChests.GetValueOrDefault(item) + give;
                Refunds.Add((src, item, give));
                refunded += give;
            }
            return new(true, refunded, 0);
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

    [Theory]
    [InlineData(Stone, false, "haven't unlocked")]
    [InlineData(Dirt, null, "couldn't check")]
    public async Task Survival_unlocks_gate_preview_and_apply_before_any_stock_access(byte material, bool? unlocked, string reason)
    {
        var rig = new Rig();
        await rig.Select(Ada, 0, 0, 0, 1, 0, 0);
        var (item, name) = rig.Bank.ItemMap[material];
        rig.Bank.MagicChests[item] = 10;
        rig.Bank.UnlockState[(Ada.Value, material)] = unlocked;
        var preview = await rig.Run(Ada, "set", RequestFlags.Preview, material.ToString());
        Assert.True(preview.Ok, preview.Text);
        Assert.False(preview.Data!.GetBool("cost.ok"));
        Assert.Contains(reason, preview.Data.GetString("cost.error"));
        Assert.Contains(name, preview.Text);
        var denied = await rig.Run(Ada, "set", RequestFlags.None, material.ToString());
        Assert.Equal(RefusalCode.InsufficientMaterials, denied.Code);
        Assert.Contains(reason, denied.Text);
        Assert.Equal(0, rig.Bank.StockChecks);
        Assert.Equal(2, rig.Bank.UnlockChecks);
        Assert.Empty(rig.Bank.Deductions);
        Assert.Empty(rig.World.Cells);
    }

    [Fact]
    public async Task Survival_unlocks_are_checked_per_caller_and_again_when_a_preview_is_applied()
    {
        var rig = new Rig();
        await rig.Select(Ada, 0, 0, 0, 1, 0, 0);
        await rig.Select(Admin, 4, 0, 0, 5, 0, 0);
        rig.Bank.MagicChests[StoneItem] = 2;
        var preview = await rig.Run(Ada, "set", RequestFlags.Preview, Stone.ToString());
        Assert.True(preview.Data!.GetBool("cost.ok"), preview.Text);
        rig.Bank.UnlockState[(Ada.Value, Stone)] = false;
        var denied = await rig.Run(Ada, "set", RequestFlags.None, Stone.ToString());
        Assert.Equal(RefusalCode.InsufficientMaterials, denied.Code);
        Assert.Empty(rig.Bank.Deductions);
        var placed = await rig.Run(Admin, "set", RequestFlags.None, Stone.ToString());
        Assert.True(placed.Ok, placed.Text);
        Assert.Equal(0, rig.Bank.MagicChests[StoneItem]);
        Assert.Equal(3, rig.Bank.UnlockChecks);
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
        Assert.Equal(0, rig.Bank.UnlockChecks);
        Assert.Equal(0, rig.Bank.StockChecks);
        Assert.Equal(default, rig.World.Cells.GetValueOrDefault(new CellPos(0, 0, 0)));
    }

    [Fact]
    public async Task Multi_material_edit_with_locked_material_refuses_before_stock_check_or_deduction()
    {
        var rig = new Rig(requireMaterials: true);
        rig.World.Cells[new CellPos(0, 0, 0)] = new Voxel((ushort)(Stone | 0xFF00));
        rig.World.Cells[new CellPos(1, 0, 0)] = new Voxel((ushort)(Wood | 0xFF00));
        await rig.Select(Ada, 0, 0, 0, 1, 0, 0);
        Assert.True((await rig.Run(Ada, "copy", RequestFlags.None)).Ok);

        rig.Bank.Backpack[StoneItem] = 10;
        rig.Bank.Backpack[WoodItem] = 10;
        rig.Bank.UnlockState[(Ada.Value, Stone)] = true;
        rig.Bank.UnlockState[(Ada.Value, Wood)] = false;

        var denied = await rig.Run(Ada, "paste", RequestFlags.None, "at=5,0,0");
        Assert.False(denied.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, denied.Code);
        Assert.Contains("Rough Wood Block", denied.Text);
        Assert.Contains("haven't unlocked", denied.Text);
        Assert.Equal(0, rig.Bank.StockChecks);
        Assert.Empty(rig.Bank.Deductions);
        Assert.Equal(10, rig.Bank.Backpack[StoneItem]);
        Assert.Equal(10, rig.Bank.Backpack[WoodItem]);
    }

    [Fact]
    public async Task Creative_mode_and_AdminsBuildFree_bypass_material_costs()
    {
        var rig = new Rig(requireMaterials: true);
        await rig.Select(Ada, 0, 0, 0, 1, 0, 0); // 2 cells
        await rig.Select(Admin, 4, 0, 0, 5, 0, 0); // 2 cells

        rig.Bank.UnlockState[(Ada.Value, Stone)] = false;
        rig.Bank.UnlockState[(Admin.Value, Stone)] = null;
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
        // Kiln's technical reason ("stale chest slot") is for the log.
        Assert.Equal("Couldn't take the required materials. Your items may have moved meanwhile. Nothing was changed. Try again.", res.Text);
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

    [Fact]
    public async Task Undo_and_redo_are_blocked_when_survival_costs_are_active_preventing_move_dupe()
    {
        var rig = new Rig(requireMaterials: true);
        rig.World.CellHistory = new FakeCellHistory(rig.World);
        for (int x = 0; x < 2; x++)
        for (int z = 0; z < 2; z++)
            rig.World.Cells[new CellPos(x, 0, z)] = new Voxel((ushort)(Stone | 0xFF00));

        // //move is free (netDelta = 0) and moves 4 Stone Blocks 4 cells east (+X).
        await rig.Select(Ada, 0, 0, 0, 1, 0, 1);
        var moved = await rig.Run(Ada, "move", RequestFlags.None, "4", "east");
        Assert.True(moved.Ok, moved.Text);

        // Player mines the 4 moved blocks at destination into their backpack.
        for (int x = 4; x <= 5; x++)
        for (int z = 0; z < 2; z++)
            rig.World.Cells.Remove(new CellPos(x, 0, z));
        rig.Bank.Backpack[StoneItem] = 4;

        // While survival costs apply, both preview and apply for //undo (and //redo) must be refused so //move + mine + //undo cannot dupe!
        var undoPreview = await rig.Run(Ada, "undo", RequestFlags.Preview);
        Assert.False(undoPreview.Ok);
        var undo = await rig.Run(Ada, "undo", RequestFlags.None);
        Assert.False(undo.Ok);
        var redo = await rig.Run(Ada, "redo", RequestFlags.None);
        Assert.False(redo.Ok);
        Assert.Empty(rig.World.Undos);
        Assert.False(rig.World.Cells.TryGetValue(new CellPos(0, 0, 0), out var restored) && restored.Material == Stone);

        // Creative mode or AdminsBuildFree bypass still allows undo and redo cleanly.
        rig.Settings.AdminsBuildFree = true;
        var adminRig = rig;
        await adminRig.Select(Admin, 10, 0, 10, 10, 0, 10);
        Assert.True((await adminRig.Run(Admin, "set", RequestFlags.None, Stone.ToString())).Ok);
        Assert.True((await adminRig.Run(Admin, "undo", RequestFlags.None)).Ok);
        Assert.True((await adminRig.Run(Admin, "redo", RequestFlags.None)).Ok);
    }

    [Fact]
    public async Task Streamed_multipart_edit_stops_before_exceeding_paid_budget_and_refunds_unused()
    {
        var rig = new Rig(requireMaterials: true);
        rig.Settings.EditPartCells = 32_768; // 40x20x45 = 36,000 cells -> 2 parts (part 1: z=0..40 = 32,800; part 2: z=41..44 = 3,200)
        // Pre-fill all of part 2 with Stone so Pass 1 only counts part 1 (32,800 Stone).
        for (int z = 41; z <= 44; z++)
        for (int y = 0; y < 20; y++)
        for (int x = 0; x < 40; x++)
            rig.World.Cells[new CellPos(x, y, z)] = new Voxel((ushort)(Stone | 0xFF00));

        await rig.Select(Ada, 0, 0, 0, 39, 19, 44);
        rig.Bank.Backpack[StoneItem] = 32_800;

        // Right as part 1 finishes writing (before part 2 is planned in Pass 2), someone clears part 2 back to Air!
        int chunkWrites = 0;
        rig.World.BeforeWrite = _ =>
        {
            if (++chunkWrites == 1)
            {
                for (int z = 41; z <= 44; z++)
                for (int y = 0; y < 20; y++)
                for (int x = 0; x < 40; x++)
                    rig.World.Cells.Remove(new CellPos(x, y, z));
            }
        };

        var res = await rig.Run(Ada, "set", RequestFlags.None, Stone.ToString());
        // Part 2 would now exceed the paid 32,800-item budget -> must stop BEFORE writing part 2 (zero unpaid Stone placed)!
        int stonePlaced = rig.World.Cells.Count(kv => kv.Value.Material == Stone);
        Assert.True(stonePlaced <= 32_800, $"Expected at most 32,800 paid cells written, got {stonePlaced}.");
        Assert.Equal(32_800 - stonePlaced, rig.Bank.Backpack[StoneItem]);
        Assert.Contains("Stopped partway", res.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Partial_chunk_write_and_skipped_cells_refund_unused_materials()
    {
        var rig = new Rig(requireMaterials: true);
        // Box spans two chunks along X: [0..31] (chunk 0) and [32..35] (chunk 1) -> 36 cells total
        await rig.Select(Ada, 0, 0, 0, 35, 0, 0);
        rig.Bank.Backpack[StoneItem] = 36;
        // Refuse chunk 1 -> chunk 0 writes 32 Stone, chunk 1 is refused -> 4 unused Stone must be refunded!
        rig.World.RefuseIn = new CellBox(32, 0, 0, 4, 1, 1);

        var res = await rig.Run(Ada, "set", RequestFlags.None, Stone.ToString());
        Assert.Equal(32, rig.World.Cells.Count(kv => kv.Value.Material == Stone));
        Assert.Equal(4, rig.Bank.Backpack[StoneItem]);
        Assert.Contains("returned", res.Text, StringComparison.OrdinalIgnoreCase);

        // Concurrent compare-and-write modification skipping 2 cells in //set also refunds those 2 unused Stone items!
        var rig2 = new Rig(requireMaterials: true);
        await rig2.Select(Ada, 0, 0, 0, 3, 0, 0);
        rig2.Bank.Backpack[StoneItem] = 4;
        rig2.World.BeforeWrite = _ =>
        {
            rig2.World.Cells[new CellPos(0, 0, 0)] = new Voxel((ushort)(Dirt | 0xFF00));
            rig2.World.Cells[new CellPos(1, 0, 0)] = new Voxel((ushort)(Dirt | 0xFF00));
        };
        var skipped = await rig2.Run(Ada, "set", RequestFlags.None, Stone.ToString());
        Assert.True(skipped.Ok, skipped.Text);
        Assert.Equal(2, skipped.CellsChanged);
        Assert.Equal(2, rig2.Bank.Backpack[StoneItem]);

        // Partial //paste failure (refused second chunk) refunds unused materials for the unwritten chunk!
        var rig3 = new Rig(requireMaterials: true);
        rig3.World.Cells[new CellPos(0, 0, 0)] = new Voxel((ushort)(Stone | 0xFF00));
        rig3.World.Cells[new CellPos(1, 0, 0)] = new Voxel((ushort)(Stone | 0xFF00));
        await rig3.Select(Ada, 0, 0, 0, 1, 0, 0);
        Assert.True((await rig3.Run(Ada, "copy", RequestFlags.None)).Ok);
        rig3.Bank.Backpack[StoneItem] = 2;
        rig3.World.RefuseIn = new CellBox(32, 0, 0, 1, 1, 1); // refuses the second block at x=32 while x=31 succeeds
        var pasted = await rig3.Run(Ada, "paste", RequestFlags.None, "at=31,0,0");
        Assert.True(pasted.Ok, pasted.Text);
        Assert.Equal(1, pasted.CellsChanged);
        Assert.Equal(1, rig3.Bank.Backpack[StoneItem]);
    }

    [Fact]
    public void A_material_goes_by_the_item_that_places_it_else_by_what_digging_it_gives()
    {
        var api = new FakeKilnMaterialApi { Dug = { [Stone] = WoodItem, [UnplaceableOre] = DirtItem } };
        var bank = new KilnMaterialBank(new FakeWorld(), null, api);
        Assert.Equal(StoneItem, bank.NamedAfter(Stone));
        Assert.Equal(DirtItem, bank.NamedAfter(UnplaceableOre));
        Assert.True(bank.NamedAfter(Wood).IsNone);
        Assert.False(bank.TryResolveItem(UnplaceableOre, "en", out _, out _)); // it still can't be placed
    }

    private sealed class FakeKilnMaterialApi : IKilnMaterialApi
    {
        public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials) =>
            materials.ToDictionary(m => m, _ => (bool?)true);
        public bool ItemsAvailable { get; set; } = true;
        public bool ItemStacksAvailable { get; set; } = true;
        public bool BasesReadable { get; set; } = true;
        public Func<EntityId, bool>? CreativeFn { get; set; }
        public Func<EntityId, double?>? BuildCostFn { get; set; }
        public Dictionary<uint, InventoryContents> Inventories { get; } = [];
        public Func<EntityId, InventorySlot, int, Guid, CostReceipt>? OnTakeReceipt { get; set; }
        public Func<CostReceipt, Guid, CostReceipt>? OnRefundReceipt { get; set; }
        public Func<EntityId, ItemId, int, SlotId, ItemsResult>? OnGiveItems { get; set; }
        public List<CostReceipt> RefundedReceipts { get; } = [];
        public List<(EntityId Owner, ItemId Item, int Count, SlotId Slot)> GivenBack { get; } = [];
        public Func<EntityId, BaseInfo?>? StandingFn { get; set; }
        public List<BaseInfo> Bases { get; } = [];
        public bool ThrowOnAllBases { get; set; }
        public Func<EntityId, BaseInfo, bool?>? CanBuildFn { get; set; }
        public Dictionary<BaseId, EntityId[]> Storage { get; } = [];

        public bool CreativeIsOn(EntityId player) => CreativeFn?.Invoke(player) ?? false;
        public double? TryBuildCost(EntityId player) => BuildCostFn?.Invoke(player);
        public bool TryResolvePlacingItem(byte material, string language, out ItemId item, out string? displayName)
        {
            if (material == Stone) { item = StoneItem; displayName = "Rough Stone Block"; return true; }
            item = default; displayName = null; return false;
        }
        public Dictionary<byte, ItemId> Dug { get; } = [];
        public ItemId DugItem(byte material) => Dug.GetValueOrDefault(material);
        public IEnumerable<ItemInfo> AllItems => [];
        public ItemInfo? GetItem(ItemId item) => null;
        public byte MaterialOfItem(uint itemId) => 0;
        public InventoryContents? ReadItems(EntityId owner) => Inventories.GetValueOrDefault(owner.Value);
        public Task<CostReceipt> TakeReceiptAsync(EntityId owner, InventorySlot slot, int count, Guid requestId) =>
            Task.FromResult(OnTakeReceipt!(owner, slot, count, requestId));
        public Task<CostReceipt> RefundReceiptAsync(CostReceipt receipt, Guid requestId)
        {
            RefundedReceipts.Add(receipt);
            return Task.FromResult(OnRefundReceipt!(receipt, requestId));
        }
        public Task<ItemsResult> TakeItemsAsync(EntityId owner, ItemId item, int count, SlotId slot) =>
            throw new NotSupportedException();
        public Dictionary<uint, ulong> SteamIds { get; } = [];
        public Dictionary<ulong, OwedMaterials> Ledger { get; } = [];
        public ulong SteamIdOf(EntityId player) => SteamIds.GetValueOrDefault(player.Value);
        public OwedMaterials? Owed(ulong steamId) => Ledger.GetValueOrDefault(steamId);
        public bool SaveOwed(ulong steamId, OwedMaterials? owed)
        {
            if (owed is null) Ledger.Remove(steamId); else Ledger[steamId] = owed;
            return true;
        }
        public Task<ItemsResult> GiveItemsAsync(EntityId owner, ItemId item, int count, SlotId? slot)
        {
            GivenBack.Add((owner, item, count, slot ?? default));
            return Task.FromResult(OnGiveItems?.Invoke(owner, item, count, slot ?? default)
                ?? new ItemsResult(ItemsStatus.Done, owner, item, count, count, [], "", 0, 1, false));
        }
        public BaseInfo? StandingBase(EntityId player) => StandingFn?.Invoke(player);
        public IReadOnlyList<BaseInfo> AllBases => ThrowOnAllBases ? throw new InvalidOperationException("base box error") : Bases;
        public bool? CanBuildInBase(EntityId player, BaseInfo @base) => CanBuildFn is null ? null : CanBuildFn(player, @base);
        public IReadOnlyList<EntityId> BaseStorage(BaseId id) => Storage.GetValueOrDefault(id) ?? [];
    }

    [Fact]
    public void KilnMaterialBank_Sources_preserves_standing_base_and_enforces_MayBuild_for_admins_and_fails_closed()
    {
        var world = new FakeWorld { Available = true };
        var api = new FakeKilnMaterialApi();
        var standingId = new BaseId(Guid.NewGuid());
        var otherId = new BaseId(Guid.NewGuid());
        var ownChest = new EntityId(101);
        var otherChest = new EntityId(102);

        var standingBase = new BaseInfo(standingId, 0, [new BaseAltar(new EntityId(500), standingId)], new(0, 0, 0), new(10, 10, 10), 1, 0, 1, 0);
        var otherBase = new BaseInfo(otherId, 1, [new BaseAltar(new EntityId(501), otherId)], new(20, 0, 20), new(30, 10, 30), 1, 0, 1, 0);
        api.Bases.Add(standingBase);
        api.Bases.Add(otherBase);
        api.Storage[standingId] = [ownChest];
        api.Storage[otherId] = [otherChest];
        api.StandingFn = p => p == Ada ? standingBase : null;
        api.CanBuildFn = (_, b) => b.Id == standingId;

        var bank = new KilnMaterialBank(world, null, api);

        // Box overlaps otherBase (owned by someone else) AND player stands in standingBase -> even with admin=true, never drains otherChest!
        var sourcesAdmin = bank.Sources(Ada, new CellBox(40, 0, 40, 10, 10, 10), admin: true);
        Assert.Equal([Ada, ownChest], sourcesAdmin);

        // If CanBuildInBase returns null (MayBuildAvailable == false / unknown rights), fail closed: only player bag!
        api.CanBuildFn = (_, _) => null;
        var sourcesUnknown = bank.Sources(Ada, new CellBox(0, 0, 0, 4, 4, 4), admin: false);
        Assert.Equal([Ada], sourcesUnknown);

        // Even if box overlap enumeration throws, standingBase is still preserved!
        api.CanBuildFn = (_, b) => b.Id == standingId;
        api.ThrowOnAllBases = true;
        Assert.Equal([Ada, ownChest], bank.Sources(Ada, new CellBox(0, 0, 0, 4, 4, 4), admin: false));
    }

    [Fact]
    public async Task KilnMaterialBank_ChargeExact_handles_multislot_rollback_uncertain_and_partial_excess_without_double_refund()
    {
        var world = new FakeWorld();
        var api = new FakeKilnMaterialApi();
        var bagSlot1 = new SlotId(1);
        var bagSlot2 = new SlotId(2);
        var chestOwner = new EntityId(105);
        var chestSlot = new SlotId(3);
        var ownId = new BaseId(Guid.NewGuid());
        api.Bases.Add(new BaseInfo(ownId, 0, [], new(0, 0, 0), new(10, 10, 10), 1, 0, 1, 0));
        api.Storage[ownId] = [chestOwner];
        api.CanBuildFn = (_, _) => true;

        var slot1 = new InventorySlot(bagSlot1, StoneItem, 5, EntityId.None, 0, null, InventoryCategory.Generic, 0, false, false, false, 0);
        var slot2 = new InventorySlot(bagSlot2, StoneItem, 10, EntityId.None, 0, null, InventoryCategory.Generic, 0, false, false, false, 0);
        var slot3 = new InventorySlot(chestSlot, StoneItem, 20, EntityId.None, 0, null, InventoryCategory.Generic, 0, false, false, false, 0);
        api.Inventories[Ada.Value] = new InventoryContents(Ada, true, 1, 2, 2, [], [slot1, slot2]);
        api.Inventories[chestOwner.Value] = new InventoryContents(chestOwner, true, 0, 1, 1, [], [slot3]);

        // 1) Uncertain take on slot 2 refunds committed slot 1 and never tries to refund the uncertain slot 2 receipt!
        int takeNum = 0;
        var logs = new List<string>();
        api.OnTakeReceipt = (_, s, count, reqId) =>
        {
            takeNum++;
            if (takeNum == 1) return new CostReceipt(s.Item, count, count, true) { RequestId = reqId };
            return new CostReceipt(s.Item, count, 0, false) { Uncertain = true, Reason = "timed out", RequestId = reqId };
        };
        api.OnRefundReceipt = (r, _) => new CostReceipt(r.Item, r.Taken, r.Taken, true);

        var bank = new KilnMaterialBank(world, logs.Add, api);
        var reqs = new[] { new MaterialRequirement(Stone, StoneItem, "Stone", 12) };
        var uncertainOutcome = await bank.ChargeAsync(Ada, new CellBox(0, 0, 0, 2, 2, 2), false, reqs, "en");
        Assert.False(uncertainOutcome.Ok);
        Assert.Single(api.RefundedReceipts);
        Assert.Equal(5, api.RefundedReceipts[0].Taken);
        Assert.Contains(logs, l => l.Contains("uncertain", StringComparison.OrdinalIgnoreCase));

        // 2) Full multi-slot charge (5 + 10 + 15 = 30), then partial refund of 20 -> refunds chest receipt (15) via ItemCosts.Refund
        //    and remaining 5 via Items.Give on slot 2, NEVER double-refunding on a subsequent RefundAsync()!
        api.RefundedReceipts.Clear();
        api.GivenBack.Clear();
        api.OnTakeReceipt = (_, s, count, reqId) => new CostReceipt(s.Item, count, count, true) { RequestId = reqId };
        var req30 = new[] { new MaterialRequirement(Stone, StoneItem, "Stone", 30) };
        var charged = await bank.ChargeAsync(Ada, new CellBox(0, 0, 0, 4, 4, 4), false, req30, "en");
        Assert.True(charged.Ok);
        charged.Payment.SetAccounting(new Dictionary<byte, long> { [Stone] = 30 }, 1.0, new Dictionary<byte, uint> { [Stone] = StoneItem.Value });

        var partial = await charged.Payment.RefundExcessAsync(new Dictionary<uint, long> { [StoneItem.Value] = 20 });
        Assert.True(partial.Complete);
        Assert.Equal(20, partial.Refunded);
        Assert.Single(api.RefundedReceipts);
        Assert.Equal(15, api.RefundedReceipts[0].Taken);
        var given = Assert.Single(api.GivenBack);
        Assert.Equal((Ada, StoneItem, 5, bagSlot2), given);

        // Second refund call must be an idempotent no-op!
        var second = await charged.Payment.RefundAsync();
        Assert.True(second.Complete);
        Assert.Equal(0, second.Refunded);
        Assert.Single(api.RefundedReceipts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Materials_of_a_build_whose_player_left_wait_for_them_and_never_go_to_the_next_player(bool wholeRefund)
    {
        var api = new FakeKilnMaterialApi { BasesReadable = false };
        api.Inventories[Ada.Value] = new InventoryContents(Ada, true, 1, 1, 1, [],
            [new InventorySlot(new SlotId(1), StoneItem, 30, EntityId.None, 0, null, InventoryCategory.Generic, 0, false, false, false, 0)]);
        api.OnTakeReceipt = (_, s, count, reqId) => new CostReceipt(s.Item, count, count, true) { RequestId = reqId };
        api.OnRefundReceipt = (_, _) => throw new InvalidOperationException("the owner is not in game");
        api.SteamIds[Ada.Value] = 7656;
        var bank = new KilnMaterialBank(new FakeWorld(), null, api);
        var charged = await bank.ChargeAsync(Ada, new CellBox(0, 0, 0, 4, 4, 4), false, [new MaterialRequirement(Stone, StoneItem, "Stone", 30)], "en");
        Assert.True(charged.Ok);

        // Ada leaves, and the next player gets their entity id before the edit has stopped.
        api.SteamIds[Ada.Value] = 9999;
        long unused = wholeRefund ? 30 : 20;
        var refund = wholeRefund ? await charged.Payment.RefundAsync()
            : await charged.Payment.RefundExcessAsync(new Dictionary<uint, long> { [StoneItem.Value] = unused });
        Assert.True(refund.Complete);
        Assert.Empty(api.GivenBack);
        Assert.Equal(unused, api.Ledger[7656].Items[StoneItem.Value]);
        Assert.Equal(1, bank.Debts);
        Assert.Empty(await bank.ReturnOwedAsync(Ada));

        // Ada is back with another entity id and a bag that has room for 15.
        var back = new EntityId(77);
        api.SteamIds[back.Value] = 7656;
        api.OnGiveItems = (owner, item, count, _) => new ItemsResult(ItemsStatus.Partial, owner, item, count, 15, [], "", 0, 1, false);
        Assert.Equal(15, Assert.Single(await bank.ReturnOwedAsync(back)).Count);
        Assert.Equal(unused - 15, api.Ledger[7656].Items[StoneItem.Value]);
        api.OnGiveItems = null;
        Assert.Equal(unused - 15, Assert.Single(await bank.ReturnOwedAsync(back)).Count);
        Assert.Empty(api.Ledger);
        Assert.Empty(await bank.ReturnOwedAsync(back));
    }

    [Fact]
    public async Task Two_looks_at_the_same_time_give_every_owed_item_once()
    {
        // They leave while the first item is given and come back: their next request looks again.
        var api = new FakeKilnMaterialApi();
        api.SteamIds[Ada.Value] = 7656;
        api.Ledger[7656] = new() { Items = new() { [StoneItem.Value] = 30, [StoneItem.Value + 1] = 40 } };
        var bank = new KilnMaterialBank(new FakeWorld(), null, api);
        Task<IReadOnlyList<ReturnedMaterial>>? second = null;
        api.OnGiveItems = (owner, item, count, _) =>
        {
            if (second is null) { second = Task.FromResult<IReadOnlyList<ReturnedMaterial>>([]); second = bank.ReturnOwedAsync(Ada); }
            return new ItemsResult(ItemsStatus.Done, owner, item, count, count, [], "", 0, 1, false);
        };
        var first = await bank.ReturnOwedAsync(Ada);
        Assert.Equal(70, first.Concat(await second!).Sum(g => g.Count));
        Assert.Empty(api.Ledger);
    }

    [Fact]
    public async Task A_very_big_debt_comes_back_in_parts_kiln_can_give()
    {
        var api = new FakeKilnMaterialApi();
        api.SteamIds[Ada.Value] = 7656;
        api.Ledger[7656] = new() { Items = new() { [StoneItem.Value] = 250_000 } };
        api.OnGiveItems = (owner, item, count, _) => count > ItemCosts.MaxCount
            ? new ItemsResult(ItemsStatus.Invalid, owner, item, 0, 0, [], "", 0, 0, false)
            : new ItemsResult(ItemsStatus.Done, owner, item, count, count, [], "", 0, 1, false);
        var bank = new KilnMaterialBank(new FakeWorld(), null, api);
        Assert.Equal(100_000, Assert.Single(await bank.ReturnOwedAsync(Ada)).Count);
        Assert.Equal(150_000, api.Ledger[7656].Items[StoneItem.Value]);
        await bank.ReturnOwedAsync(Ada);
        Assert.Equal(50_000, Assert.Single(await bank.ReturnOwedAsync(Ada)).Count);
        Assert.Empty(api.Ledger);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Owed_materials_stay_owed_when_giving_them_is_cut_short(bool left)
    {
        var api = new FakeKilnMaterialApi();
        api.SteamIds[Ada.Value] = 7656;
        api.Ledger[7656] = new() { Items = new() { [StoneItem.Value] = 30, [StoneItem.Value + 1] = 40 } };
        api.OnGiveItems = (owner, item, count, _) =>
        {
            if (!left) throw new TimeoutException("no answer");
            api.SteamIds[Ada.Value] = 9999; // they leave, and the next player gets their entity id
            return new ItemsResult(ItemsStatus.Done, owner, item, count, count, [], "", 0, 1, false);
        };
        var bank = new KilnMaterialBank(new FakeWorld(), null, api);
        var given = await bank.ReturnOwedAsync(Ada);
        Assert.Equal(left ? 1 : 0, given.Count);
        Assert.Equal(left ? 1 : 2, api.GivenBack.Count);
        Assert.Equal(70, given.Sum(g => g.Count) + api.Ledger[7656].Items.Values.Sum());
    }

    [Fact]
    public async Task KilnMaterialBank_in_KilnHarness_charges_and_refunds_real_backpack_slots_via_Kiln_Items()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>(); kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        var item = kiln.Items.AddItem("stone-block", maxStack: 5);
        var player = kiln.Players.Join("Ada", 7656119002);
        kiln.Step();
        var rig = new Rig(requireMaterials: true);
        var bank = new KilnMaterialBank(rig.World);

        kiln.Run(() => player.Inventory.Put(item, 7)); // splits into 2 backpack slots (5 + 2)
        var req = new[] { new MaterialRequirement(Stone, item, "Stone", 6) };
        Assert.True(kiln.Run(() => bank.CheckStock(player.Entity, default, false, req)).Ok);

        Task<T> OnModTick<T>(Func<Task<T>> work)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            kiln.Run(() => mod.Context.Scheduler.Post(async () =>
            {
                try { tcs.SetResult(await work()); }
                catch (Exception e) { tcs.SetException(e); }
            }));
            while (!tcs.Task.IsCompleted) kiln.Step();
            return tcs.Task;
        }

        var charged = await OnModTick(() => bank.ChargeAsync(player.Entity, default, false, req, "en"));
        Assert.True(charged.Ok, charged.FailureReason);
        Assert.Equal(1, player.Inventory.Count(item));

        var refunded = await OnModTick(() => charged.Payment.RefundAsync());
        Assert.True(refunded.Complete);
        Assert.Equal(6, refunded.Refunded);
        Assert.Equal(7, player.Inventory.Count(item));

        // Partial excess refund also restores exact remainder to real Kiln.Items slots.
        var charged2 = await OnModTick(() => bank.ChargeAsync(player.Entity, default, false, req, "en"));
        Assert.True(charged2.Ok);
        charged2.Payment.SetAccounting(new Dictionary<byte, long> { [Stone] = 6 }, 1.0, new Dictionary<byte, uint> { [Stone] = item.Value });
        var partialReal = await OnModTick(() => charged2.Payment.RefundExcessAsync(new Dictionary<uint, long> { [item.Value] = 4 }));
        Assert.True(partialReal.Complete);
        Assert.Equal(4, partialReal.Refunded);
        Assert.Equal(5, player.Inventory.Count(item));
    }
}
