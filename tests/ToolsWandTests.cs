using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s1-tools item 2: the Shaper Wand (item, held detection, input rules, the <c>wand</c> command).</summary>
public sealed class ToolsWandTests : IDisposable
{
    private static readonly EntityId Ada = new(3), Bo = new(4);

    public ToolsWandTests() => ShaperWandItem.InBagOverride = _ => false;

    public void Dispose()
    {
        ShaperWandItem.GiveOverride = null;
        ShaperWandItem.InBagOverride = null;
        ShaperWandItem.Forget();
    }

    // ---- the item ----

    [Fact]
    public void The_wand_is_a_harmless_wand_that_looks_like_the_game_s_ice_wand_with_its_own_icon()
    {
        var b = ShaperWandItem.Block();
        Assert.Equal("Shaper Wand", b.Name);
        Assert.Contains("corner", b.Description);
        var look = b.Visual!.Inline!;
        Assert.Equal(ShaperWandItem.LikeItem, look.Like?.Value);
        Assert.Equal(ShaperWandItem.IconPath, look.Icon);
        Assert.Equal(0, b.Primary.Cast.ManaCost);
        var bolt = Assert.IsType<ProjectileBlock>(b.Primary.Delivery);
        Assert.True(bolt.Range <= 3);
        var hit = Assert.Single(bolt.OnHit!).Inline!;
        Assert.Null(hit.Damage);
        Assert.Equal(Flinch.None, hit.Flinch);
        Assert.True(File.Exists(Path.Combine(ModRoot(), ShaperWandItem.IconPath)), "the icon ships in the mod folder");
    }

    [Fact]
    public void An_item_is_the_wand_only_when_its_id_matches_the_defined_one()
    {
        Assert.False(ShaperWandItem.Is(new ItemId(7)));
        ShaperWandItem.Use(new ItemId(7));
        Assert.True(ShaperWandItem.Is(new ItemId(7)));
        Assert.False(ShaperWandItem.Is(new ItemId(8)));
        Assert.False(ShaperWandItem.Is(default));
    }

    // ---- held detection (server poll) ----

    [Fact]
    public void The_tracker_sends_only_changes_and_retries_what_could_not_be_sent()
    {
        var t = new WandHeldTracker();
        var sent = new List<(EntityId, bool)>();
        bool reachable = false;
        bool Send(EntityId p, bool h)
        {
            if (!reachable) return false;
            sent.Add((p, h));
            return true;
        }

        t.Update([(Ada, false), (Bo, true)], Send);
        Assert.Empty(sent); // Bo's client isn't reachable yet: nothing is recorded
        reachable = true;
        t.Update([(Ada, false), (Bo, true)], Send);
        Assert.Equal([(Bo, true)], sent);
        sent.Clear();
        t.Update([(Ada, false), (Bo, true)], Send);
        Assert.Empty(sent); // no change, no message
        t.Update([(Ada, true), (Bo, false)], Send);
        Assert.Equal([(Ada, true), (Bo, false)], sent);
        sent.Clear();
        t.Update([(Ada, true)], Send); // Bo left
        Assert.Empty(sent);
        t.Update([(Ada, true), (Bo, true)], Send); // Bo came back: told again
        Assert.Equal([(Bo, true)], sent);
    }

    [Fact]
    public void The_notice_round_trips()
    {
        foreach (bool held in new[] { true, false })
        {
            var w = new NetWriter();
            new WandHeldNotice(held).Encode(w);
            var r = new NetReader(w.ToArray());
            Assert.Equal(held, WandHeldNotice.Decode(ref r).Held);
        }
    }

    [Fact]
    public void A_held_notice_counts_only_in_the_world_it_came_from()
    {
        var s = new WandHeldState();
        Assert.False(s.HeldIn(1));
        s.Set(true, 1);
        Assert.True(s.HeldIn(1));
        Assert.False(s.HeldIn(2)); // another world: forgotten until the server says again
        s.Set(false, 1);
        Assert.False(s.HeldIn(1));
    }

    // ---- input rules ----

    [Fact]
    public void The_wand_takes_only_the_mouse_buttons_and_leaves_the_hotbar_and_plain_wheel_to_the_game()
    {
        var o = WandInput.Options(holdActions: true, _ => { }, _ => { });
        Assert.True(o.Pointer);
        Assert.False(o.Wheel);
        Assert.False(o.Hotbar);
        Assert.Empty(o.Keys);
        Assert.Contains(GameAction.PrimaryAttack, o.HoldActions);
        Assert.Contains(GameAction.SecondaryAttack, o.HoldActions);
        Assert.Empty(WandInput.Options(holdActions: false, _ => { }, _ => { }).HoldActions);
    }

    [Theory]
    [InlineData(0x100u, KeyMods.Shift, false, 1)]
    [InlineData(0x101u, KeyMods.Shift, false, -1)]
    [InlineData(0x100u, KeyMods.None, false, 0)]               // plain wheel: the hotbar's
    [InlineData(0x100u, KeyMods.Shift | KeyMods.Ctrl, false, 0)]
    [InlineData(0x100u, KeyMods.Shift, true, 0)]               // a Kiln window has the input
    [InlineData(0x102u, KeyMods.Shift, false, 0)]              // sideways
    [InlineData(0x41u, KeyMods.Shift, false, 0)]
    public void Shift_and_the_wheel_grow_or_shrink(uint key, KeyMods mods, bool captured, int expected) =>
        Assert.Equal(expected, WandInput.WheelSteps(key, mods, captured));

    [Fact]
    public void Left_click_is_corner_one_and_right_click_corner_two()
    {
        Assert.Equal("pos1", WandInput.CornerFor(0x01));
        Assert.Equal("pos2", WandInput.CornerFor(0x02));
        Assert.Null(WandInput.CornerFor(0x04));
    }

    [Fact]
    public void The_wand_line_says_the_size_and_what_the_buttons_do()
    {
        var none = new ShaperSelectionState(1, null, null, null, 0);
        Assert.Equal("Shaper Wand · nothing selected · Left click: corner 1 · Right click: corner 2", WandInput.HudLine(none));
        var one = new ShaperSelectionState(2, null, new CellPos(1, 2, 3), null, 0);
        Assert.Equal("Shaper Wand · one corner set · Right click: corner 2", WandInput.HudLine(one));
        var box = new ShaperSelectionState(3, new SelectionWire(SelectionShape.Cuboid, new CellBox(0, 0, 0, 12, 4, 9), 1, []),
            new CellPos(0, 0, 0), new CellPos(11, 3, 8), 432);
        Assert.Equal("Shaper Wand · 12 × 4 × 9 cells · Left/right click: move a corner · Shift+wheel: grow or shrink", WandInput.HudLine(box));
    }

    // ---- the wand command ----

    private sealed class Rig
    {
        public readonly FakePermissions Perms = new();
        public readonly RequestPipeline Pipe;

        public Rig()
        {
            var settings = new ShaperServerSettings();
            var registry = new OperationRegistry();
            var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry);
            registry.Discover(services);
            ShaperStubs.RegisterMissing(registry);
            Pipe = new RequestPipeline(services, new ShaperPolicy(Perms, () => settings), new FakeReplies());
            Perms.Grant(Ada, ShaperNodes.Use);
        }

        public OperationOutcome Sh(EntityId who, params string[] words)
        {
            var p = ShaperCommandLine.Parse(words, null, false, out var error) ?? throw new InvalidOperationException(error);
            var task = Pipe.Submit(new ShaperCaller(who, "p", 0, true), new ShaperRequest(1, p.Op, null, p.Args, p.Flags));
            Assert.True(task.IsCompleted);
            return task.Result;
        }
    }

    [Fact]
    public void Wand_gives_the_item_when_it_is_defined()
    {
        var rig = new Rig();
        var given = new List<EntityId>();
        ShaperWandItem.Use(new ItemId(42));
        ShaperWandItem.GiveOverride = p =>
        {
            given.Add(p);
            return Task.FromResult<string?>(null);
        };
        var r = rig.Sh(Ada, "wand");
        Assert.True(r.Ok, r.Text);
        Assert.Equal([Ada], given);
        Assert.Contains("Shaper Wand", r.Text);
        Assert.Null(r.Data?.Get(WandOperation.ModeKey)); // the item, not the mode
    }

    [Fact]
    public void A_full_bag_says_so_in_plain_words()
    {
        var rig = new Rig();
        ShaperWandItem.Use(new ItemId(42));
        ShaperWandItem.GiveOverride = _ => Task.FromResult<string?>("Your bag is full.");
        var r = rig.Sh(Ada, "wand");
        Assert.False(r.Ok);
        Assert.Contains("bag is full", r.Text);
    }

    [Fact]
    public void Without_the_item_wand_turns_shaper_mode_on_and_mode_and_off_still_work()
    {
        var rig = new Rig();
        Assert.Equal("on", rig.Sh(Ada, "wand").Data!.Get(WandOperation.ModeKey));
        ShaperWandItem.Use(new ItemId(42));
        ShaperWandItem.GiveOverride = _ => throw new InvalidOperationException("not called");
        Assert.Equal("on", rig.Sh(Ada, "wand", "mode").Data!.Get(WandOperation.ModeKey));
        Assert.Equal("off", rig.Sh(Ada, "wand", "off").Data!.Get(WandOperation.ModeKey));
    }

    [Fact]
    public void Wand_needs_shaper_use()
    {
        var rig = new Rig();
        ShaperWandItem.Use(new ItemId(42));
        bool called = false;
        ShaperWandItem.GiveOverride = _ =>
        {
            called = true;
            return Task.FromResult<string?>(null);
        };
        Assert.False(rig.Sh(Bo, "wand").Ok);
        Assert.False(called);
    }

    private static string ModRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "KilnShaper.csproj"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("KilnShaper.csproj");
    }
}
