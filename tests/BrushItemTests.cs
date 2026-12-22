using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s3-brush: the Shaper Brush item and <c>//brush</c> (owner 12-04: "doing //brush should give you a new brush tool
/// and each time you run the command it should apply the new settings to the brush tool").</summary>
[Collection(HeldBrushCollection.Name)]
public sealed class BrushItemTests : IDisposable
{
    private static readonly EntityId Ada = new(3), Bo = new(4), Root = new(5);
    private readonly FakePermissions perms = new();
    private readonly ShaperServerSettings settings = new();
    private readonly FakeWorld world = new();
    private readonly RequestPipeline pipe;
    private readonly List<EntityId> given = [];
    private bool inBag;
    private GiveOutcome giveAnswer = GiveOutcome.Given;
    private readonly Func<string, byte?>? oldNames = KernelArgs.MaterialNames;
    private readonly Func<byte, string>? oldNameOf = KernelArgs.MaterialNameOf;

    public BrushItemTests()
    {
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        perms.Grant(Ada, ShaperNodes.Use);
        perms.Grant(Root, ShaperNodes.Admin);
        ShaperBrushItem.Item.Use(new ItemId(77));
        ShaperBrushItem.Item.InBagOverride = _ => inBag;
        ShaperBrushItem.Item.GiveOverride = p =>
        {
            if (giveAnswer == GiveOutcome.Given) { given.Add(p); inBag = true; }
            return Task.FromResult(new GiveResult(giveAnswer, giveAnswer == GiveOutcome.BagFull ? "full" : ""));
        };
        KernelArgs.MaterialNames = n => n switch { "stone" => 9, "sand" => 12, _ => null };
        KernelArgs.MaterialNameOf = m => m switch { 9 => "stone", 12 => "sand", _ => m.ToString() };
    }

    public void Dispose()
    {
        ShaperBrushItem.Item.InBagOverride = null;
        ShaperBrushItem.Item.GiveOverride = null;
        ShaperBrushItem.Item.Forget();
        KernelArgs.MaterialNames = oldNames;
        KernelArgs.MaterialNameOf = oldNameOf;
    }

    private OperationOutcome Brush(EntityId who, params string[] words)
    {
        var p = ShaperCommandLine.Parse(words, "brush", false, out var error) ?? throw new InvalidOperationException(error);
        var task = pipe.Submit(new ShaperCaller(who, "p", 0, FromCommand: true), new ShaperRequest(1, p.Op, null, p.Args, p.Flags));
        Assert.True(task.IsCompleted);
        return task.Result;
    }

    private static ShaperArgs Forwarded(OperationOutcome r)
    {
        Assert.True(ClientCommand.IsForward(r.Data, out string op, out var args));
        Assert.Equal("brush", op);
        return args;
    }

    // ---- the item ----

    [Fact]
    public void The_brush_is_its_own_harmless_item_with_its_own_look_name_and_icon()
    {
        var b = ShaperBrushItem.Block();
        Assert.Equal("Shaper Brush", b.Name);
        Assert.DoesNotContain('\n', b.Description ?? "");
        Assert.Contains("left click", b.Description, StringComparison.OrdinalIgnoreCase);
        var look = b.Visual!.Inline!;
        Assert.NotEqual(ShaperWandItem.LikeItem, look.Like?.Value);
        Assert.Equal(ShaperBrushItem.IconPath, look.Icon);
        Assert.Equal(0, b.Primary.Cast.ManaCost);
        var bolt = Assert.IsType<ProjectileBlock>(b.Primary.Delivery);
        Assert.True(bolt.Range <= 3);
        Assert.Null(Assert.Single(bolt.OnHit!).Inline!.Damage);
        Assert.NotEqual(ShaperWandItem.BlockName, ShaperBrushItem.BlockName);
    }

    [Fact]
    public void Held_items_are_told_apart()
    {
        ShaperWandItem.Use(new ItemId(42));
        try
        {
            Assert.Equal(ShaperHeld.Wand, WandHeldServer.HeldOf(new ItemId(42)));
            Assert.Equal(ShaperHeld.Brush, WandHeldServer.HeldOf(new ItemId(77)));
            Assert.Equal(ShaperHeld.None, WandHeldServer.HeldOf(new ItemId(5)));
            Assert.Equal(ShaperHeld.None, WandHeldServer.HeldOf(default));
        }
        finally { ShaperWandItem.Forget(); }
    }

    [Fact]
    public void The_tracker_tells_a_client_when_the_brush_comes_and_goes()
    {
        var t = new WandHeldTracker();
        var sent = new List<(EntityId, ShaperHeld)>();
        bool Send(EntityId p, ShaperHeld h) { sent.Add((p, h)); return true; }
        t.Update([(Ada, ShaperHeld.Brush)], Send);
        t.Update([(Ada, ShaperHeld.Brush)], Send);
        t.Update([(Ada, ShaperHeld.Wand)], Send);
        t.Update([(Ada, ShaperHeld.None)], Send);
        Assert.Equal([(Ada, ShaperHeld.Brush), (Ada, ShaperHeld.Wand), (Ada, ShaperHeld.None)], sent);
    }

    [Fact]
    public void The_held_notice_carries_the_brush_and_an_older_notice_still_reads()
    {
        foreach (var held in new[] { ShaperHeld.None, ShaperHeld.Wand, ShaperHeld.Brush })
        {
            var w = new NetWriter();
            WandHeldNotice.For(held).Encode(w);
            var r = new NetReader(w.ToArray());
            Assert.Equal(held, WandHeldNotice.Decode(ref r).Item);
        }
        var old = new NetWriter();
        old.Bool(true); // a 0.2.1 server: the wand flag only
        var reader = new NetReader(old.ToArray());
        Assert.Equal(ShaperHeld.Wand, WandHeldNotice.Decode(ref reader).Item);
        var s = new WandHeldState();
        s.Set(ShaperHeld.Brush, 1);
        Assert.True(s.BrushIn(1));
        Assert.False(s.HeldIn(1));
        Assert.False(s.BrushIn(2));
    }

    [Fact]
    public void The_brush_icon_ships_as_a_256_px_RGBA_png()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "KilnShaper.csproj"))) d = d.Parent;
        Assert.NotNull(d);
        string path = Path.Combine(d.FullName, ShaperBrushItem.IconPath);
        Assert.True(File.Exists(path), "the icon ships in the mod folder");
        byte[] head = File.ReadAllBytes(path)[..26];
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, head[..4]);
        static int Be(byte[] b, int at) => b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3];
        Assert.Equal(256, Be(head, 16));
        Assert.Equal(256, Be(head, 20));
        Assert.Equal(8, head[24]);  // 8 bits a channel
        Assert.Equal(6, head[25]);  // RGBA
        Assert.NotEqual(File.ReadAllBytes(Path.Combine(d.FullName, ShaperWandItem.IconPath)), File.ReadAllBytes(path));
    }

    [Fact]
    public void The_settings_file_keeps_the_brush_across_a_relog()
    {
        var preset = new BrushPreset("paint", 6.5, 0.45, "linear", Pattern: "9:2,12:1", Mask: "ground,5");
        Assert.Equal(preset, BrushPreset.Parse(preset.Text));
        Assert.Null(BrushPreset.Parse(""));
        Assert.Null(BrushPreset.Parse("kind=wobbly"));
        Assert.Null(BrushPreset.Parse("kind=add;radius=1e12")); // s8-1218: 99 is fine now (no cap of 64)
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<KilnShaper.Client.ShaperClientSettings>(ConfigKind.Client, "brush-relog-test");
            Assert.True(config.Value.ShowBrushHologram);
            Assert.True(config.TrySet(KilnShaper.Client.ShaperClient.BrushSettingKey, preset.Text, out string? error), error);
            Assert.Equal(preset, BrushPreset.Parse(config.Value.Brush));
        });
    }

    // ---- //brush ----

    [Fact]
    public void Brush_gives_the_brush_once_and_says_so()
    {
        var r = Brush(Ada, "smooth", "6", "0.5", "edge=soft");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Brush set: smooth, size 6, strength 50%, soft edge. A Shaper Brush is in your bag.", r.Text);
        Assert.Equal([Ada], given);
        r = Brush(Ada, "dig");
        Assert.True(r.Ok, r.Text);
        Assert.Equal([Ada], given); // already in the bag: not given again
        Assert.DoesNotContain("bag", r.Text);
    }

    [Theory]
    [InlineData("smooth", "6", "50%")]
    [InlineData("smooth", "6", "0.5")]
    [InlineData("smooth", "6", "strength=50%")]
    [InlineData("smooth", "6", "strength=0.5")]
    [InlineData("smooth", "size=6", "50%")]
    [InlineData("smooth", "50%", "6")]
    public void Strength_takes_a_percentage_or_a_fraction_and_always_answers_in_percent(string a, string b, string c)
    {
        var r = Brush(Ada, a, b, c);
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("Brush set: smooth, size 6, strength 50%, firm edge.", r.Text);
        Assert.Equal(0.5, Forwarded(r).GetDouble("strength"));
    }

    [Theory]
    [InlineData("strength=50")]
    [InlineData("strength=150%")]
    [InlineData("strength=-0.1")]
    public void A_strength_out_of_range_says_both_forms(string word)
    {
        var r = Brush(Ada, "smooth", word);
        Assert.False(r.Ok);
        Assert.Equal("Type the strength as 0 to 1 or as 0% to 100% (0.5 and 50% are the same).", r.Text);
    }

    [Fact]
    public void Only_the_typed_values_change_and_the_rest_are_kept()
    {
        Brush(Ada, "smooth", "6", "0.5", "edge=soft");
        var r = Brush(Ada, "8");
        Assert.StartsWith("Brush set: smooth, size 8, strength 50%, soft edge.", r.Text);
        r = Brush(Ada, "strength=0.25");
        Assert.StartsWith("Brush set: smooth, size 8, strength 25%, soft edge.", r.Text);
        r = Brush(Ada, "paint", "stone");
        Assert.StartsWith("Brush set: paint, size 8, strength 25%, soft edge, stone.", r.Text);
        var args = Forwarded(r);
        Assert.Equal("paint", args.Get("kind"));
        Assert.Equal(8, args.GetInt("radius"));
        Assert.Equal(0.25, args.GetDouble("strength"));
        Assert.Equal("smooth", args.Get("falloff"));
        Assert.Equal("9", args.Get("pattern"));
        // Another player's brush is their own.
        perms.Grant(Bo, ShaperNodes.Use);
        Assert.StartsWith("Brush set: dig, size 4, strength 100%, firm edge.", Brush(Bo, "dig").Text);
    }

    [Fact]
    public void Brush_alone_shows_the_settings_and_gives_a_missing_brush()
    {
        Brush(Ada, "flatten", "3");
        inBag = false;
        var r = Brush(Ada);
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Your brush: level, size 3, strength 100%, firm edge. A Shaper Brush is in your bag.", r.Text);
        Assert.Equal(2, given.Count);
        Assert.Equal("flatten", Forwarded(r).Get("kind"));
    }

    [Fact]
    public void A_full_bag_still_saves_the_settings()
    {
        giveAnswer = GiveOutcome.BagFull;
        var r = Brush(Ada, "dig", "5");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Brush set: dig, size 5, strength 100%, firm edge. Your bag is full, so there's no brush to hold. Settings saved.", r.Text);
        Assert.Equal("dig", Forwarded(r).Get("kind"));
        giveAnswer = GiveOutcome.Given;
        Assert.StartsWith("Your brush: dig, size 5", Brush(Ada).Text);
    }

    // ---- review fixes (s3-brush review of 8dd42ee) ----

    [Fact]
    public void A_flatten_height_is_typed_kept_forwarded_and_cleared()
    {
        var r = Brush(Ada, "flatten", "6", "y=40");
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("Brush set: level, size 6, strength 100%, firm edge, levels to y=40.", r.Text);
        Assert.Equal(40, Forwarded(r).GetInt("y"));
        r = Brush(Ada, "8");
        Assert.StartsWith("Brush set: level, size 8, strength 100%, firm edge, levels to y=40.", r.Text);
        var preset = BrushPreset.Read(Forwarded(r).Items)!;
        Assert.Equal(40, preset.Y);
        Assert.Equal(preset, BrushPreset.Parse(preset.Text));
        r = Brush(Ada, "y=none");
        Assert.StartsWith("Brush set: level, size 8, strength 100%, firm edge.", r.Text);
        Assert.False(Forwarded(r).Has("y"));
        Assert.False(Brush(Ada, "y=high").Ok);
    }

    [Theory]
    [InlineData("wobble=3", "wobble")]
    [InlineData("confirm=1", "confirm")]
    public void Setting_up_refuses_a_word_it_does_not_know_instead_of_dropping_it(string word, string key)
    {
        Brush(Ada, "smooth", "6");
        var r = Brush(Ada, "dig", word);
        Assert.False(r.Ok);
        Assert.Equal(RefusalCode.BadArguments, r.Code);
        Assert.Equal($"//brush doesn't know \"{key}=\". Type //brush [tool] [size] [strength] [material] [edge=…] [mask=…] [from=…] [y=…].", r.Text);
        Assert.StartsWith("Your brush: smooth, size 6,", Brush(Ada).Text);
    }

    [Fact]
    public void Strength_typed_twice_is_a_plain_error()
    {
        var r = Brush(Ada, "strength=0.3", "50%");
        Assert.False(r.Ok);
        Assert.Equal("Type the strength once: 0.5 or 50%.", r.Text);
    }

    [Fact]
    public void From_none_clears_replace_s_source()
    {
        Assert.True(Brush(Ada, "replace", "from=stone").Ok);
        var r = Brush(Ada, "paint", "from=none");
        Assert.True(r.Ok, r.Text);
        Assert.False(Forwarded(r).Has("from"));
        Assert.False(Brush(Ada, "replace").Ok); // no source any more
    }

    [Fact]
    public async Task Two_quick_brush_commands_give_one_brush()
    {
        var gate = new TaskCompletionSource<GiveResult>();
        ShaperBrushItem.Item.GiveOverride = p => { given.Add(p); return gate.Task; };
        var first = pipe.Submit(new ShaperCaller(Ada, "p", 0, FromCommand: true), new ShaperRequest(1, "brush", null, new ShaperArgs().Set("#0", "dig"), RequestFlags.None));
        var second = pipe.Submit(new ShaperCaller(Ada, "p", 0, FromCommand: true), new ShaperRequest(2, "brush", null, new ShaperArgs().Set("#0", "smooth"), RequestFlags.None));
        Assert.True(second.IsCompleted);
        Assert.Contains("A Shaper Brush is on its way to your bag.", (await second).Text);
        gate.SetResult(new GiveResult(GiveOutcome.Given, ""));
        Assert.Contains("A Shaper Brush is in your bag.", (await first).Text);
        Assert.Equal([Ada], given);
    }

    [Fact]
    public async Task Settings_change_while_a_stroke_is_still_running()
    {
        for (int x = -2; x <= 2; x++) for (int y = -2; y <= 2; y++) for (int z = -2; z <= 2; z++) world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        var loading = new TaskCompletionSource();
        world.LoadTurn = loading.Task; // its cells take a while
        var dab = pipe.Submit(new ShaperCaller(Ada, "p"), new ShaperRequest(1, "brush", null,
            new ShaperArgs().Set("kind", "dig").Set("radius", 1).Set("at", "0,0,0"), RequestFlags.None));
        Assert.False(dab.IsCompleted); // the stroke holds the player's change slot
        var sync = await pipe.Submit(new ShaperCaller(Ada, "p"), new ShaperRequest(2, "brush", null,
            new BrushPreset("smooth", 5, 0.3, "none").Write(new ShaperArgs()).Set(BrushPreset.SetKey, BrushPreset.Sync), RequestFlags.None));
        Assert.True(sync.Ok, sync.Text);
        var typed = Brush(Ada, "size=8");
        Assert.True(typed.Ok, typed.Text);
        Assert.StartsWith("Brush set: smooth, size 8, strength 30%", typed.Text);
        loading.SetResult();
        Assert.True((await dab).Ok);
    }

    [Theory]
    [InlineData("size=1e12")] // s8-1218: no size cap of Shaper's own (was 64), only what an int holds
    [InlineData("size=-1")]
    [InlineData("strength=1.5")]
    [InlineData("strength=NaN")]
    [InlineData("edge=wobbly")]
    [InlineData("falloff=wobbly")]
    [InlineData("mask=sideways")]
    [InlineData("material=unobtainium")]
    [InlineData("replace")] // needs from=
    public void Caps_and_names_are_checked_on_the_server_and_a_refusal_keeps_the_old_settings(string word)
    {
        Brush(Ada, "add", "4", "stone");
        var r = Brush(Ada, word);
        Assert.False(r.Ok);
        Assert.Equal(RefusalCode.BadArguments, r.Code);
        Assert.StartsWith("Your brush: raise, size 4, strength 100%, firm edge, stone.", Brush(Ada).Text);
    }

    [Fact]
    public void The_group_s_size_limit_caps_the_brush()
    {
        settings.Builder.MaxSelectionCells = 32 * 1024; // up to (2 × 15 + 1)³ = 29,791 cells
        var r = Brush(Ada, "dig", "16");
        Assert.False(r.Ok);
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Contains("up to 31 cells across (size 15)", r.Text);
        Assert.True(Brush(Ada, "dig", "15").Ok);
        Assert.True(Brush(Root, "dig", "64").Ok); // admins have no cell limit
    }

    [Fact]
    public void Edge_words_and_the_hidden_falloff_alias_set_the_same_edge()
    {
        Assert.Contains("fading edge", Brush(Ada, "edge=fading").Text);
        Assert.Contains("soft edge", Brush(Ada, "falloff=smooth").Text);
        Assert.Contains("firm edge", Brush(Ada, "edge=firm").Text);
        Assert.Contains("soft edge", Brush(Ada, "soft").Text);
    }

    [Fact]
    public void A_material_can_be_cleared_and_a_mask_set()
    {
        Assert.Contains("stone", Brush(Ada, "add", "stone").Text);
        var r = Brush(Ada, "mask=surface");
        Assert.Equal("surface", Forwarded(r).Get("mask"));
        r = Brush(Ada, "material=none");
        Assert.DoesNotContain("stone", r.Text);
        Assert.Null(Forwarded(r).Get("pattern"));
    }

    [Fact]
    public async Task The_game_s_own_sync_stores_quietly_and_gives_nothing()
    {
        var args = new ShaperArgs().Set("kind", "smooth").Set("radius", 7).Set("size", 7).Set("strength", 0.4).Set("falloff", "linear")
            .Set(BrushPreset.SetKey, BrushPreset.Sync);
        var r = await pipe.Submit(new ShaperCaller(Ada, "p"), new ShaperRequest(9, "brush", null, args, RequestFlags.None));
        Assert.True(r.Ok, r.Text);
        Assert.Empty(given);
        Assert.False(ClientCommand.IsForward(r.Data, out _, out _));
        Assert.StartsWith("Your brush: smooth, size 7, strength 40%, fading edge.", Brush(Ada).Text);
    }

    [Fact]
    public async Task The_panel_s_start_shaping_takes_the_same_path_and_gives_the_brush()
    {
        var args = new ShaperArgs().Set("kind", "add").Set("radius", 3).Set("size", 3).Set("strength", 1).Set("falloff", "none")
            .Set("material", "9").Set(BrushPreset.SetKey, "1");
        var r = await pipe.Submit(new ShaperCaller(Ada, "p"), new ShaperRequest(9, "brush", null, args, RequestFlags.None));
        Assert.True(r.Ok, r.Text);
        Assert.Equal([Ada], given);
        Assert.Contains("Hold it", r.Text);
        Assert.Equal("add", Forwarded(r).Get("kind"));
        Assert.Equal("1", Forwarded(r).Get(BrushPreset.SetKey)); // the panel arms its own tool
    }

    [Fact]
    public async Task A_typed_one_dab_at_a_spot_still_applies_at_once()
    {
        var p = ShaperCommandLine.Parse(["add", "1", "1", "stone", "at=0,0,0"], "brush", false, out _)!;
        var r = await pipe.Submit(new ShaperCaller(Root, "p", 0, FromCommand: true), new ShaperRequest(1, p.Op, null, p.Args, p.Flags));
        Assert.True(r.Ok || r.Code == RefusalCode.Unavailable, r.Text);
        Assert.DoesNotContain("Brush set", r.Text);
        Assert.False(ClientCommand.IsForward(r.Data, out _, out _));
        Assert.Empty(given);
    }

    [Fact]
    public void Brush_needs_shaper_use()
    {
        var r = Brush(Bo, "dig");
        Assert.False(r.Ok);
        Assert.Empty(given);
    }
}
