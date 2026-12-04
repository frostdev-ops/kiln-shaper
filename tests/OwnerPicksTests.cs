using Kiln;
using Kiln.TestKit;
using KilnShaper.CommandLine;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using Xunit;

namespace KilnShaper.Tests;

public sealed class OwnerPicksTests
{
    [Theory]
    [InlineData("blueprint")]
    [InlineData("bp")]
    [InlineData("schem")]
    public async Task Blueprint_commands_keep_the_existing_wire_operation_and_plain_help(string command)
    {
        var parsed = ShaperCommandLine.Parse(["list"], command, false, out _)!;
        Assert.Equal("schem", parsed.Op);
        var f = new ClipboardFixture();
        var help = await f.Run("help", "blueprints");
        Assert.True(help.Ok, help.Text);
        Assert.Contains("Blueprints", help.Text);
        Assert.DoesNotContain("schematic", help.Text, StringComparison.OrdinalIgnoreCase);
        var list = await f.Run("schem", "list");
        Assert.Contains("blueprint", list.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Blueprints", RequestPipeline.TabName(ShaperTabs.Schematics));
    }

    [Fact]
    public void Damaged_blueprint_headers_use_the_player_facing_name_too()
    {
        var bytes = ShareTests.FileBytes();
        int format = bytes.AsSpan().IndexOf("kiln.schematic"u8);
        Assert.True(format > 0);
        bytes[format] = (byte)'x';
        using var stream = new MemoryStream(bytes);
        var error = Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(stream));
        Assert.Contains("blueprint", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("schematic", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Saved_blueprints_keep_the_player_relative_offset_in_load_and_direct_paste()
    {
        var f = new ClipboardFixture();
        f.Locator.Positions[ClipboardFixture.Player.Value] = new(5, 0, 0); // cell 10
        await f.Select(12, 2, -3, 12, 2, -3);
        f.World.Cells[new(12, 2, -3)] = Voxel.Of(9);
        Assert.True((await f.Run("schem", "save", "offset_house")).Ok);
        f.Locator.Positions[ClipboardFixture.Player.Value] = new(10, 0, 0); // cell 20
        Assert.True((await f.Run("schem", "load", "offset_house")).Ok);
        Assert.True((await f.Run("paste")).Ok);
        Assert.Equal(Voxel.Of(9), f.World.Cells.GetValueOrDefault(new(22, 2, -3)));
        f.Locator.Positions[ClipboardFixture.Player.Value] = new(15, 0, 0);
        Assert.True((await f.Run("schem", "paste", "offset_house")).Ok);
        Assert.Equal(Voxel.Of(9), f.World.Cells.GetValueOrDefault(new(32, 2, -3)));
    }

    [Fact]
    public async Task Old_blueprints_with_no_copy_offset_still_paste_the_low_corner_at_the_player()
    {
        var f = new ClipboardFixture();
        f.Services.Schematics.Accept(ClipboardFixture.Player, "old_house", new Schematic(2, 1, 1, [Voxel.Of(9), Voxel.Of(5)], anchor: new CellPos(0, 0, 0)).ToBytes());
        f.Locator.Positions[ClipboardFixture.Player.Value] = new(10, 0, 0);
        Assert.True((await f.Run("schem", "load", "old_house")).Ok);
        Assert.True((await f.Run("paste")).Ok);
        Assert.Equal(Voxel.Of(9), f.World.Cells.GetValueOrDefault(new(20, 0, 0)));
        Assert.Equal(Voxel.Of(5), f.World.Cells.GetValueOrDefault(new(21, 0, 0)));
    }

    [Fact]
    public async Task Cut_reports_the_count_of_altars_and_unsafe_objects_left_in_place()
    {
        var f = new ClipboardFixture();
        var props = new PropsBackendFake();
        f.Services.Registry.Register(new CutOperation(props));
        await f.Select(0, 0, 0, 1, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(9);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25)) with { Flags = PropFlags.Altar };
        props.Live[new(32)] = PropsFixture.Chair(new(32), new(.25, .25, .25)) with { Template = Guid.NewGuid() };
        var cut = await f.Run("cut");
        Assert.True(cut.Ok, cut.Text);
        Assert.Contains("2", cut.Text);
        Assert.Contains("left in place", cut.Text);
        Assert.Equal(2, props.Live.Count);
    }

    [Fact]
    public void Completion_lists_file_names_without_opening_even_a_corrupt_header()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(OwnerPicksTests).Assembly.Location)!, "shaper-names-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "my_house.kschem"), [1, 2, 3]);
            var library = new ShareServerLibrary(root);
            var f = new ClipboardFixture(); f.Services.Library = library;
            Assert.Equal(new[] { "my_house" }, SchemNames.For(f.Services, EntityId.None));
            Assert.Equal(0, library.HeaderReads);
            Assert.Empty(library.List(0, 12).Items);
            Assert.Equal(1, library.HeaderReads);
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class MaterialsHost : IPropHammerMaterialHost
    {
        public bool Available => true;
        public HashSet<EntityId> Active { get; } = [];
        public PropActionResult Set(EntityId player, int material) { Active.Add(player); return PropActionResult.Done(); }
        public void Clear(EntityId player) => Active.Remove(player);
    }

    [Fact]
    public void Hammer_material_renewals_are_bounded_but_can_renew_once_a_second()
    {
        var host = new MaterialsHost();
        var now = DateTimeOffset.UnixEpoch;
        using var leases = new PropHammerMaterials(host, () => now);
        for (int i = 0; i < 4; i++) Assert.True(leases.Set(new(3), 9).Ok);
        Assert.False(leases.Set(new(3), 9).Ok);
        now += TimeSpan.FromSeconds(1);
        Assert.True(leases.Set(new(3), 9).Ok);
        leases.Clear(new(3));
        Assert.Empty(host.Active);
    }

    [Fact]
    public async Task Wand_command_does_not_give_another_when_the_bag_already_holds_one()
    {
        using var kiln = new KilnHarness();
        var ada = kiln.Players.Join("Ada", 7656119); kiln.Step();
        var wand = kiln.Items.AddItem("test-wand", 1);
        KilnShaper.Tools.ShaperWandItem.Use(wand);
        int given = 0;
        KilnShaper.Tools.ShaperWandItem.GiveOverride = _ => { given++; return Task.FromResult<string?>(null); };
        try
        {
            ada.Inventory.Put(wand, 1);
            var f = new ClipboardFixture();
            f.Permissions.Grant(ada.Entity, ShaperNodes.Use);
            var reply = await kiln.Run(() => f.Pipe.Submit(new(ada.Entity, "Ada"), new(1, "wand", null, new(), RequestFlags.None)));
            Assert.True(reply.Ok, reply.Text);
            Assert.Contains("already", reply.Text);
            Assert.Equal(0, given);
            Assert.Equal(1, ada.Inventory.Count(wand));
        }
        finally { KilnShaper.Tools.ShaperWandItem.Forget(); KilnShaper.Tools.ShaperWandItem.GiveOverride = null; }
    }

    private sealed class HeldSource : KilnShaper.Tools.IWandHeldSource
    {
        public bool Held => true;
        public void Dispose() { }
    }

    [Fact]
    public void Wand_hud_is_removed_when_ShowHud_is_switched_off_while_held()
    {
        using var kiln = new KilnHarness();
        bool show = true;
        var board = new KilnShaper.Client.ShaperHintBoard();
        using var controller = new KilnShaper.Tools.WandController(new HeldSource(), () => true, _ => { }, _ => { },
            () => KilnShaper.Tools.WandInput.Hints(new(1, null, null, null, 0), "T"), () => show, _ => { }, board);
        kiln.Run(controller.Tick);
        Assert.True(controller.HintsShown);
        Assert.Equal("Nothing selected", board.Top?.Status);
        show = false;
        kiln.Run(controller.Tick);
        Assert.False(controller.HintsShown);
        Assert.Null(board.Top);
        Assert.True(controller.Held);
    }

    [Fact]
    public void Wand_tracker_can_resend_after_a_reconnect_with_the_same_entity()
    {
        var tracker = new KilnShaper.Tools.WandHeldTracker();
        int sent = 0;
        bool Send(EntityId p, bool h) { sent++; return true; }
        tracker.Update([(new EntityId(3), true)], Send);
        var forget = tracker.GetType().GetMethod("Forget");
        Assert.NotNull(forget);
        forget.Invoke(tracker, [new EntityId(3)]);
        tracker.Update([(new EntityId(3), true)], Send);
        Assert.Equal(2, sent);
    }

    [Fact]
    public void Start_log_omits_an_empty_stub_count()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>(); kiln.Step();
        Assert.True(mod.IsLoaded, kiln.DumpLogs());
        Assert.DoesNotContain("0 still to come", kiln.DumpLogs());
    }
}
