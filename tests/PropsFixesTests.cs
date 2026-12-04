using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PropsFixesTests
{
    [Fact] public async Task Rate_refusal_does_not_consume_the_frozen_preview()
    {
        var f = new PropsFixture(); var settings = new ShaperServerSettings(); settings.Builder.OperationsPerMinute = 1;
        var registry = new OperationRegistry(); registry.Register(new PlacePropOperation(f.Props));
        var perms = new FakePermissions().Grant(new(7), ShaperNodes.Use, ShaperNodes.Props);
        var services = new ShaperServices(f.World, new FakeGuard(), new FakeLocator(), () => settings, registry);
        long now = 1000;
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies(), () => now);
        var caller = new ShaperCaller(new(7), "builder");
        var args = PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair");
        Assert.True((await pipe.Submit(caller, new(1, "prop-place", null, args, 0))).Ok);
        var preview = await pipe.Submit(caller, new(2, "prop-place", null, args, RequestFlags.Preview));
        Assert.True(preview.Ok, preview.Text);
        args.Set("preview.token", preview.Data!.GetString("preview.token"));
        Assert.Equal(RefusalCode.RateLimited, (await pipe.Submit(caller, new(3, "prop-place", null, args, 0))).Code);
        now += 60_000;
        var retry = await pipe.Submit(caller, new(4, "prop-place", null, args, 0));
        Assert.True(retry.Ok, retry.Text); Assert.Equal(2, f.Props.Placements.Count);
        Assert.False((await pipe.Submit(caller, new(5, "prop-place", null, args, 0))).Ok);
    }

    [Theory] [InlineData("prop-move")] [InlineData("prop-rotate")] [InlineData("prop-duplicate")] [InlineData("prop-delete")]
    public async Task Area_edits_skip_altars_and_uncatalogued_props_and_report_the_count(string id)
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.Live[new(11)] = PropsFixture.Chair(new(11), new(1, 2, 3)) with { Flags = PropFlags.Altar };
        f.Props.Live[new(12)] = PropsFixture.Chair(new(12), new(1, 2, 3)) with { Template = Guid.NewGuid() };
        PropEditOperation op = id switch { "prop-move" => new MovePropsOperation(f.Props), "prop-rotate" => new RotatePropsOperation(f.Props),
            "prop-duplicate" => new DuplicatePropsOperation(f.Props), _ => new DeletePropsOperation(f.Props) };
        var previewContext = f.Context(id, new ShaperArgs().Set("dx", 1), RequestFlags.Preview, new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        op.Footprint(previewContext, out var refusal); Assert.Null(refusal);
        // props-clear: the Props tab tools say what stayed in the shared object rule's words.
        string stayed = id == "prop-duplicate" ? "2 Flame Altars or protected objects were left out." : "2 Flame Altars or protected objects were left in place.";
        var preview = await op.RunAsync(previewContext); Assert.Contains(stayed, preview.Text); Assert.Equal(1, preview.Data!.GetInt("count"));
        previewContext.Args.Set("preview.token", preview.Data.GetString("preview.token"));
        var apply = new OperationContext(previewContext.Caller, previewContext.Request with { Flags = 0 }, previewContext.State,
            f.World, previewContext.Grant, previewContext.Selection, null, null, default) { Edit = previewContext.Edit };
        op.Footprint(apply, out refusal); Assert.Null(refusal);
        var result = await op.RunAsync(apply); Assert.True(result.Ok, result.Text); Assert.Contains(stayed, result.Text);
        Assert.DoesNotContain(new EntityId(11), f.Props.Removed); Assert.DoesNotContain(new EntityId(12), f.Props.Removed);
    }

    [Theory] [InlineData("prop-move")] [InlineData("prop-rotate")] [InlineData("prop-delete")]
    public async Task Pipeline_leaves_a_skipped_altar_alone_even_inside_the_edit_bounds(string id)
    {
        var f = new PropsFixture(); f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.Live[new(11)] = PropsFixture.Chair(new(11), new(1, 2, 3)) with { Flags = PropFlags.Altar };
        var registry = new OperationRegistry(); registry.Register(id switch { "prop-move" => new MovePropsOperation(f.Props),
            "prop-rotate" => new RotatePropsOperation(f.Props), _ => new DeletePropsOperation(f.Props) });
        var settings = new ShaperServerSettings(); var guard = new FakeGuard();
        guard.Protected.Add((new(2, 4, 6, 1, 1, 1), new(new(11), "Flame Altar", new(1, 2, 3))));
        var perms = new FakePermissions().Grant(new(7), ShaperNodes.Admin);
        var services = new ShaperServices(f.World, guard, new FakeLocator(), () => settings, registry);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        var r = await pipe.Submit(new(new(7), "builder"), new(1, id, new(SelectionShape.Cuboid, new(0, 0, 0, 8, 8, 8), 1, []),
            new ShaperArgs().Set("dx", 1), RequestFlags.Preview));
        Assert.True(r.Ok, r.Text); Assert.Contains("1 Flame Altar or protected object was left in place.", r.Text); Assert.Empty(f.Props.Removed);
        var args = new ShaperArgs().Set("dx", 1).Set("preview.token", r.Data!.GetString("preview.token"));
        guard.Protected.Add((new(2, 4, 6, 1, 1, 1), new(new(10), "Chest with items", new(1, 2, 3))));
        var apply = new ShaperRequest(2, id, new(SelectionShape.Cuboid, new(0, 0, 0, 8, 8, 8), 1, []), args, 0);
        Assert.Equal(RefusalCode.Protected, (await pipe.Submit(new(new(7), "builder"), apply)).Code);
        Assert.Empty(f.Props.Removed); guard.Protected.RemoveAt(1);
        var done = await pipe.Submit(new(new(7), "builder"), apply);
        Assert.True(done.Ok, done.Text); Assert.Equal(new EntityId(10), Assert.Single(f.Props.Removed));
        Assert.DoesNotContain(new EntityId(11), f.Props.Removed);
    }

    [Theory] [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)]
    public async Task Protected_targets_and_unknown_checks_still_need_the_admin_override(bool unknown, bool includeProtected)
    {
        var f = new PropsFixture(); f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        var registry = new OperationRegistry(); registry.Register(new DeletePropsOperation(f.Props));
        var settings = new ShaperServerSettings(); var guard = new FakeGuard();
        guard.Protected.Add((new(2, 4, 6, 1, 1, 1), new(unknown ? EntityId.None : new(10), "Chest with items", new(1, 2, 3))));
        var perms = new FakePermissions().Grant(new(7), ShaperNodes.Admin);
        var services = new ShaperServices(f.World, guard, new FakeLocator(), () => settings, registry);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        var r = await pipe.Submit(new(new(7), "builder"), new(1, "prop-delete", null, new ShaperArgs().Set("entity", 10),
            RequestFlags.Preview | (includeProtected ? RequestFlags.IncludeProtected : 0)));
        Assert.Equal(includeProtected, r.Ok);
        if (!includeProtected) Assert.Equal(RefusalCode.Protected, r.Code);
        Assert.Empty(f.Props.Removed);
    }

    [Fact] public void Every_tier_but_admin_defaults_to_2000_props_and_the_setting_round_trips()
    {
        var settings = new ShaperServerSettings();
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(settings));
        foreach (string tier in new[] { "Trusted", "Builder", "Limited" })
            Assert.Equal(2000, json.RootElement.GetProperty(tier).GetProperty("MaxPropsPerEdit").GetInt32());
        Assert.Equal(0, json.RootElement.GetProperty("Admin").GetProperty("MaxPropsPerEdit").GetInt32()); // props-clear: no limit
        var restored = JsonSerializer.Deserialize<ShaperServerSettings>("""{"Builder":{"MaxPropsPerEdit":3120}}""")!;
        using var saved = JsonDocument.Parse(JsonSerializer.Serialize(restored));
        Assert.Equal(3120, saved.RootElement.GetProperty("Builder").GetProperty("MaxPropsPerEdit").GetInt32());
    }

    [Theory] [InlineData("admin")] [InlineData("trusted")] [InlineData("builder")]
    public async Task Per_tier_prop_cap_refuses_then_allows_an_owner_raised_limit(string tier)
    {
        var f = new PropsFixture();
        for (uint i = 1; i <= 3120; i++) f.Props.Live[new(i)] = PropsFixture.Chair(new(i), new(1, 2, 3));
        var settings = JsonSerializer.Deserialize<ShaperServerSettings>("""{"Admin":{"MaxPropsPerEdit":2000},"Trusted":{"MaxPropsPerEdit":2000},"Builder":{"MaxPropsPerEdit":2000}}""")!;
        var services = new ShaperServices(f.World, new FakeGuard(), new FakeLocator(), () => settings, new());
        var c = new OperationContext(new(new(7), "builder"), new(1, "prop-delete", null, new(), RequestFlags.Preview), new(new(7)), f.World,
            ShaperGrant.None with { Group = tier, Props = true, MaxCells = 4_000_000 }, new CuboidSelection(new(0, 0, 0, 8, 8, 8)), null, null, default, services);
        var op = new DeletePropsOperation(f.Props); op.Footprint(c, out var refusal);
        Assert.NotNull(refusal); Assert.Equal(RefusalCode.TooLarge, refusal.Code);
        Assert.Equal("This would change 3,120 props; your limit is 2,000 per edit.", refusal.Text); Assert.Equal(0, f.World.Groups);
        settings = JsonSerializer.Deserialize<ShaperServerSettings>("""{"Admin":{"MaxPropsPerEdit":3120},"Trusted":{"MaxPropsPerEdit":3120},"Builder":{"MaxPropsPerEdit":3120}}""")!;
        op.Footprint(c, out refusal); Assert.Null(refusal); Assert.True((await op.RunAsync(c)).Ok);
    }

    [Fact] public async Task A_saved_prop_preview_rechecks_the_current_server_cap_and_zero_means_no_limit()
    {
        // props-clear: MaxPropsPerEdit 0 is no limit (the admin default), so the recheck is shown with a cap of 1.
        var f = new PropsFixture();
        f.Props.Live[new(1)] = PropsFixture.Chair(new(1), new(1, 2, 3));
        f.Props.Live[new(2)] = PropsFixture.Chair(new(2), new(1.5, 2, 3));
        var settings = new ShaperServerSettings();
        var services = new ShaperServices(f.World, new FakeGuard(), new FakeLocator(), () => settings, new());
        var state = new PlayerShaperState(new(7));
        var op = new DeletePropsOperation(f.Props);
        OperationContext Context(ShaperArgs args, RequestFlags flags) => new(new(new(7), "builder"), new(1, "prop-delete", null, args, flags), state, f.World,
            ShaperGrant.None with { Group = "admin", Admin = true, CanUse = true, Props = true, MaxCells = 4_000_000 }, new CuboidSelection(new(0, 0, 0, 8, 8, 8)),
            null, null, default, services) { Edit = new("player:7", new(7), false, false, false, "Delete props") };
        var preview = Context(new ShaperArgs(), RequestFlags.Preview);
        op.Footprint(preview, out var refusal); Assert.Null(refusal);
        var shown = await op.RunAsync(preview); Assert.True(shown.Ok, shown.Text);
        var args = new ShaperArgs().Set("preview.token", shown.Data!.GetString("preview.token"));
        settings.Admin.MaxPropsPerEdit = 1;
        op.Footprint(Context(args, 0), out refusal);
        Assert.NotNull(refusal); Assert.Equal(RefusalCode.TooLarge, refusal.Code); Assert.Empty(f.Props.Removed);
        settings.Admin.MaxPropsPerEdit = 0;
        var apply = Context(args, 0);
        op.Footprint(apply, out refusal); Assert.Null(refusal);
        var r = await op.RunAsync(apply); Assert.True(r.Ok, r.Text); Assert.Equal(2, f.Props.Removed.Count);
    }

    [Fact] public void Stopping_a_feature_clears_but_does_not_poison_its_shared_hammer_materials()
    {
        using var kiln = new KilnHarness(); var mod = kiln.Load<KilnShaperMod>(); kiln.Step(); Assert.True(mod.IsLoaded, mod.Error);
        var f = new PropsFixture(); var services = new ShaperServices(f.World, new FakeGuard(), new FakeLocator(), () => new(), new());
        var host = new MaterialHost(); using var leases = new PropHammerMaterials(host, () => DateTimeOffset.UnixEpoch);
        var table = (ConditionalWeakTable<ShaperServices, PropHammerMaterials>)typeof(PropsServerRuntime)
            .GetField("materials", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        table.Add(services, leases);
        var runtime = new PropsServerRuntime(mod.Context, services);
        Assert.True(leases.Set(new(7), 5).Ok); runtime.Dispose(); Assert.Empty(host.Active);
        Assert.Same(leases, PropsServerRuntime.MaterialsFor(services));
        using var restarted = new PropsServerRuntime(mod.Context, services);
        Assert.True(leases.Set(new(7), 6).Ok);
    }

    [Theory] [InlineData("prop-move")] [InlineData("prop-rotate")]
    public void Missing_chest_checks_refuse_chests_but_not_furniture(string id)
    {
        var f = new PropsFixture(); f.Props.LootChestsAvailable = false;
        var chair = PropsFixture.Chair(new(10), new(1, 2, 3)); f.Props.Live[new(10)] = chair with { TemplateName = "Prop_StorageChest" };
        PropEditOperation op = id == "prop-move" ? new MovePropsOperation(f.Props) : new RotatePropsOperation(f.Props);
        var c = f.Context(id, new ShaperArgs().Set("entity", 10).Set("dx", 1));
        op.Footprint(c, out var refusal); Assert.NotNull(refusal); Assert.Contains("can't check", refusal.Text);
        f.Props.Live[new(10)] = chair; op.Footprint(c, out refusal); Assert.Null(refusal);
    }

    [Theory] [InlineData("prop-move")] [InlineData("prop-rotate")]
    public async Task Missing_hold_checks_warn_but_do_not_disable_edits(string id)
    {
        var f = new PropsFixture(); f.Props.NetworkHoldsAvailable = false;
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        PropEditOperation op = id == "prop-move" ? new MovePropsOperation(f.Props) : new RotatePropsOperation(f.Props);
        var c = f.Context(id, new ShaperArgs().Set("entity", 10).Set("dx", 1)); op.Footprint(c, out var refusal); Assert.Null(refusal);
        var r = await op.RunAsync(c); Assert.True(r.Ok, r.Text); Assert.Contains("Couldn't check for holds", r.Text);
    }

    [Fact] public async Task Chest_check_availability_is_rechecked_after_preview()
    {
        var f = new PropsFixture(); f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3)) with { TemplateName = "Prop_Chest" };
        var op = new MovePropsOperation(f.Props); var c = f.Context("prop-move", new ShaperArgs().Set("entity", 10).Set("dx", 1), RequestFlags.Preview);
        op.Footprint(c, out var refusal); Assert.Null(refusal); var r = await op.RunAsync(c);
        c.Args.Set("preview.token", r.Data!.GetString("preview.token")); f.Props.LootChestsAvailable = false;
        var apply = new OperationContext(c.Caller, c.Request with { Flags = 0 }, c.State, f.World, c.Grant, null, null, null, default);
        op.Footprint(apply, out refusal); Assert.NotNull(refusal); Assert.Equal(0, f.World.Groups);
    }

    [Fact] public async Task Null_protected_targets_keep_the_whole_area_protection_check()
    {
        var f = new PropsFixture(); var settings = new ShaperServerSettings(); var registry = new OperationRegistry();
        var op = new WholeAreaEdit(); registry.Register(op); var guard = new FakeGuard();
        guard.Protected.Add((new(2, 4, 6, 1, 1, 1), new(new(11), "Flame Altar", new(1, 2, 3))));
        var perms = new FakePermissions().Grant(new(7), ShaperNodes.Admin);
        var services = new ShaperServices(f.World, guard, new FakeLocator(), () => settings, registry);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        var r = await pipe.Submit(new(new(7), "builder"), new(1, op.Id, null, new(), RequestFlags.Preview));
        Assert.Equal(RefusalCode.Protected, r.Code); Assert.Contains("Flame Altar", r.Text); Assert.False(op.Ran);
    }

    private sealed class WholeAreaEdit : ShaperOperation
    {
        public override string Id => "props-area-test";
        public override string DisplayName => "Area edit";
        public override ShaperTabs Tab => ShaperTabs.Props;
        public override OperationTraits Traits => OperationTraits.Edits | OperationTraits.Destructive;
        public override string Usage => Id;
        public override bool SupportsPreview => true;
        public bool Ran { get; private set; }
        public override OperationFootprint Footprint(OperationContext c, out OperationOutcome? refusal)
        { refusal = null; return new(new CellBox(0, 0, 0, 8, 8, 8), 512); }
        public override Task<OperationOutcome> RunAsync(OperationContext c) { Ran = true; return Done("Ready."); }
    }

    private sealed class MaterialHost : IPropHammerMaterialHost
    {
        public bool Available => true;
        public HashSet<EntityId> Active { get; } = [];
        public PropActionResult Set(EntityId player, int material) { Active.Add(player); return PropActionResult.Done(); }
        public void Clear(EntityId player) => Active.Remove(player);
    }
}
