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
    private readonly HashSet<int> bag = []; // the brush numbers in the bag
    private readonly List<int> givenNumbers = [];
    private bool inBag { get => bag.Contains(1); set { if (value) bag.Add(1); else bag.Remove(1); } }
    private ItemId hand; // what the player holds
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
        for (int i = 1; i <= ShaperBrushItem.Count; i++)
        {
            int number = i;
            ShaperBrushItem.Of(number).Use(IdOf(number));
            ShaperBrushItem.Of(number).InBagOverride = _ => bag.Contains(number);
            ShaperBrushItem.Of(number).GiveOverride = p =>
            {
                if (giveAnswer == GiveOutcome.Given) { given.Add(p); givenNumbers.Add(number); bag.Add(number); }
                return Task.FromResult(new GiveResult(giveAnswer, giveAnswer == GiveOutcome.BagFull ? "full" : ""));
            };
        }
        ShaperBrushItem.HandOverride = _ => hand;
        KernelArgs.MaterialNames = n => n switch { "stone" => 9, "sand" => 12, _ => null };
        KernelArgs.MaterialNameOf = m => m switch { 9 => "stone", 12 => "sand", _ => m.ToString() };
    }

    public void Dispose()
    {
        foreach (var item in ShaperBrushItem.Items)
        {
            item.InBagOverride = null;
            item.GiveOverride = null;
            item.Forget();
        }
        ShaperBrushItem.HandOverride = null;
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

    // Number 1 keeps the id the other tests know; the rest stand apart.
    private static ItemId IdOf(int number) => new((uint)(number == 1 ? 77 : 100 + number));

    // A game that says it knows every number (its hello), with a player holding none.
    private void KnowsAll(EntityId who, int brushes = ShaperBrushItem.Count) => pipe.StateOf(who).Brushes = brushes;

    private OperationOutcome Card(EntityId who, string number, params (string Key, string Value)[] settings)
    {
        var args = new ShaperArgs().Set(BrushPreset.SetKey, "1").Set(BrushPreset.NumberKey, number);
        foreach (var (key, value) in settings) args.Set(key, value);
        var task = pipe.Submit(new ShaperCaller(who, "p"), new ShaperRequest(9, "brush", null, args, RequestFlags.None));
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

    // ---- numbered brushes ----

    [Fact]
    public void Eight_brushes_each_have_their_own_name_item_colour_and_icon()
    {
        var blocks = Enumerable.Range(1, ShaperBrushItem.Count).Select(n => ShaperBrushItem.Block(n)).ToArray();
        Assert.Equal(8, blocks.Length);
        Assert.Equal(["Shaper Brush", "Shaper Brush 2", "Shaper Brush 3", "Shaper Brush 4", "Shaper Brush 5", "Shaper Brush 6",
            "Shaper Brush 7", "Shaper Brush 8"], blocks.Select(b => b.Name));
        Assert.Equal("shaper-brush", ShaperBrushItem.BlockNameOf(1));
        Assert.Equal("shaper-brush-8", ShaperBrushItem.BlockNameOf(8));
        Assert.Equal(8, blocks.Select(b => b.Visual!.Inline!.Tint).Distinct().Count());
        Assert.Equal("#e07a3a", blocks[0].Visual!.Inline!.Tint); // number 1 as before
        Assert.Equal(8, blocks.Select(b => b.Visual!.Inline!.Icon).Distinct().Count());
        Assert.Equal("icons/shaper-brush.png", blocks[0].Visual!.Inline!.Icon);
        for (int n = 1; n <= ShaperBrushItem.Count; n++)
        {
            Assert.Equal(n, ShaperBrushItem.NumberOf(IdOf(n)));
            Assert.True(ShaperBrushItem.Is(IdOf(n)));
            Assert.Equal(blocks[n - 1].Name, ShaperBrushItem.Of(n).NameIn(ShaperLocale.English));
        }
        Assert.Equal(0, ShaperBrushItem.NumberOf(new ItemId(5)));
        Assert.Equal(0, ShaperBrushItem.NumberOf(default));
        Assert.False(ShaperBrushItem.Is(new ItemId(5)));
    }

    [Fact]
    public void The_notice_carries_the_number_and_old_and_new_read_each_other()
    {
        var w = new NetWriter();
        WandHeldNotice.For(ShaperHeld.Brush, 3).Encode(w);
        var r = new NetReader(w.ToArray());
        Assert.Equal(3, WandHeldNotice.Decode(ref r).BrushNumber);
        var older = new NetReader(w.ToArray()); // an older client reads the two flags and leaves the rest
        Assert.False(older.Bool());
        Assert.True(older.Bool());
        var from = new NetWriter();
        from.Bool(false);
        from.Bool(true); // an older server: no number
        var read = new NetReader(from.ToArray());
        Assert.Equal(1, WandHeldNotice.Decode(ref read).BrushNumber);
        var state = new WandHeldState();
        state.Set(ShaperHeld.Brush, 1, 3);
        Assert.Equal(3, state.BrushNumberIn(1));
        Assert.Equal(0, state.BrushNumberIn(2));
        state.Set(ShaperHeld.Wand, 1);
        Assert.Equal(0, state.BrushNumberIn(1));
        Assert.True(state.HeldIn(1));
    }

    [Fact]
    public void A_switch_from_one_brush_to_another_is_told()
    {
        var t = new WandHeldTracker();
        var sent = new List<int>();
        bool Send(EntityId p, ShaperHeld h, int n) { sent.Add(n); return true; }
        t.Update([(Ada, ShaperHeld.Brush, 2)], Send);
        t.Update([(Ada, ShaperHeld.Brush, 2)], Send);
        t.Update([(Ada, ShaperHeld.Brush, 3)], Send);
        Assert.Equal([2, 3], sent);
    }

    [Fact]
    public void Typed_brush_sets_the_one_in_the_hand_else_the_lowest_in_the_bag()
    {
        KnowsAll(Ada);
        bag.UnionWith([2, 3]);
        hand = IdOf(3);
        var held = Brush(Ada, "dig", "2");
        Assert.StartsWith("Shaper Brush 3 set: dig, size 2,", held.Text);
        Assert.Equal("3", Forwarded(held).Get(BrushPreset.NumberKey));
        hand = new ItemId(5); // something else in the hand
        Assert.StartsWith("Shaper Brush 2 set: smooth,", Brush(Ada, "smooth").Text);
        Assert.Empty(given);
        hand = IdOf(3);
        Assert.StartsWith("Shaper Brush 3: dig, size 2,", Brush(Ada).Text); // number 2's change left number 3 alone
        bag.Clear();
        hand = default;
        var none = Brush(Ada, "paint");
        Assert.Equal([1], givenNumbers);
        Assert.False(Forwarded(none).Has(BrushPreset.NumberKey)); // left out: number 1
    }

    [Fact]
    public void Brush_new_gets_the_lowest_free_number_from_the_default_setup()
    {
        KnowsAll(Ada);
        Brush(Ada, "smooth", "9", "0.3"); // number 1, given
        hand = IdOf(1);
        var r = Brush(Ada, "new", "dig", "2", "mask=stone");
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("Shaper Brush 2 set: dig, size 2, strength 100%, firm edge, only stone.", r.Text);
        Assert.EndsWith("Your Shaper Brush 2 is in your bag.", r.Text);
        Assert.Equal("2", Forwarded(r).Get(BrushPreset.NumberKey));
        Assert.Equal([1, 2], givenNumbers);
        Assert.StartsWith("Shaper Brush: smooth, size 9,", Brush(Ada).Text); // number 1 untouched
        Assert.StartsWith("Shaper Brush 3 set: raise,", Brush(Ada, "new", "add").Text); // typed new always gives one
    }

    [Fact]
    public void With_every_number_in_the_bag_new_says_to_hold_one()
    {
        KnowsAll(Ada);
        bag.UnionWith(Enumerable.Range(1, ShaperBrushItem.Count));
        var r = Brush(Ada, "new", "dig");
        Assert.False(r.Ok);
        Assert.Contains("Hold the one you want to change", r.Text);
        Assert.Empty(given);
    }

    [Fact]
    public void The_card_s_new_brush_is_not_given_when_one_in_the_bag_is_set_up_like_it()
    {
        KnowsAll(Ada);
        (string, string)[] dig = [("kind", "dig"), ("radius", "2"), ("strength", "1"), ("falloff", "none")];
        var first = Card(Ada, BrushPreset.New, dig);
        Assert.Equal([1], givenNumbers);
        Assert.Equal("1", Forwarded(first).Get(BrushPreset.SetKey));
        var again = Card(Ada, BrushPreset.New, dig);
        Assert.True(again.Ok, again.Text);
        Assert.Equal("Your Shaper Brush is already set up like this.", again.Text);
        Assert.False(ClientCommand.IsForward(again.Data, out _, out _));
        Assert.Equal([1], givenNumbers);
        var other = Card(Ada, BrushPreset.New, ("kind", "smooth"), ("radius", "2"), ("strength", "1"), ("falloff", "none"));
        Assert.Contains("Your Shaper Brush 2 is in your bag. Hold it to shape.", other.Text);
        Assert.Equal([1, 2], givenNumbers);
    }

    [Fact]
    public void With_every_number_in_the_bag_the_card_still_names_the_one_set_up_like_it()
    {
        KnowsAll(Ada);
        bag.UnionWith(Enumerable.Range(1, ShaperBrushItem.Count));
        (string, string)[] dig = [("kind", "dig"), ("radius", "2"), ("strength", "1"), ("falloff", "none")];
        var no = Card(Ada, BrushPreset.New, dig);
        Assert.False(no.Ok);
        Assert.Contains("Hold the one you want to change", no.Text);
        Assert.True(Card(Ada, "5", dig).Ok);
        Assert.Equal("Your Shaper Brush 5 is already set up like this.", Card(Ada, BrushPreset.New, dig).Text);
        Assert.Empty(given);
    }

    [Fact]
    public void A_game_that_knows_one_brush_is_not_told_of_another_in_its_hand()
    {
        // it would dab with its only setup
        Assert.Equal(ShaperHeld.None, WandHeldServer.HeldOf(IdOf(2), 1, out int number));
        Assert.Equal(0, number);
        Assert.Equal(ShaperHeld.Brush, WandHeldServer.HeldOf(IdOf(1), 1, out number));
        Assert.Equal(1, number);
        Assert.Equal(ShaperHeld.Brush, WandHeldServer.HeldOf(IdOf(2), ShaperBrushItem.Count, out number));
        Assert.Equal(2, number);
        // and a number from a newer server is no brush here, never number 1
        var newer = new WandHeldNotice(false, true, ShaperBrushItem.Count + 1);
        Assert.Equal((ShaperHeld.None, 0), (newer.Item, newer.BrushNumber));
    }

    [Fact]
    public void The_card_sets_the_number_it_names_and_leaves_the_others()
    {
        KnowsAll(Ada);
        bag.UnionWith([1, 2]);
        var r = Card(Ada, "2", ("kind", "paint"), ("radius", "3"), ("strength", "1"), ("falloff", "none"));
        Assert.StartsWith("Shaper Brush 2 set: paint, size 3,", r.Text);
        Assert.EndsWith("Hold your Shaper Brush 2 to shape.", r.Text);
        Assert.StartsWith("Shaper Brush: raise, size 4,", Brush(Ada).Text);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("9")]
    [InlineData("0")]
    [InlineData("two")]
    public void A_game_that_knows_one_brush_is_never_given_another_number(string number)
    {
        bag.UnionWith([1]);
        hand = IdOf(2); // traded to them
        var typed = Brush(Ada, "dig");
        Assert.StartsWith("Shaper Brush set: dig,", typed.Text);
        Assert.False(Forwarded(typed).Has(BrushPreset.NumberKey));
        var asked = Card(Ada, number, ("kind", "dig"));
        Assert.False(asked.Ok);
        Assert.Equal($"There's no Shaper Brush {number}.", asked.Text);
        Assert.Equal("Update Kiln Shaper in your game to get more than one Shaper Brush.", Brush(Ada, "new", "add").Text);
        Assert.Empty(given);
    }

    [Fact]
    public async Task A_second_new_brush_waits_for_the_one_on_its_way()
    {
        KnowsAll(Ada);
        var gate = new TaskCompletionSource<GiveResult>();
        ShaperBrushItem.Item.GiveOverride = p => { given.Add(p); return gate.Task; };
        var first = pipe.Submit(new ShaperCaller(Ada, "p", 0, FromCommand: true), new ShaperRequest(1, "brush", null, new ShaperArgs().Set("#0", "new"), RequestFlags.None));
        var second = await pipe.Submit(new ShaperCaller(Ada, "p", 0, FromCommand: true), new ShaperRequest(2, "brush", null, new ShaperArgs().Set("#0", "new"), RequestFlags.None));
        Assert.False(second.Ok);
        gate.SetResult(new GiveResult(GiveOutcome.Given, ""));
        Assert.True((await first).Ok);
        Assert.Equal([Ada], given);
    }

    [Fact]
    public async Task Each_number_s_quiet_copy_is_kept_apart()
    {
        KnowsAll(Ada);
        foreach (var (number, kind) in new[] { ("", "smooth"), ("2", "dig"), ("3", "paint") })
        {
            var args = new BrushPreset(kind, 5, 1, "none").Write(new ShaperArgs()).Set(BrushPreset.SetKey, BrushPreset.Sync);
            if (number.Length > 0) args.Set(BrushPreset.NumberKey, number);
            hand = IdOf(3); // the game's copy never goes by the hand
            var r = await pipe.Submit(new ShaperCaller(Ada, "p"), new ShaperRequest(9, "brush", null, args, RequestFlags.None));
            Assert.True(r.Ok, r.Text);
        }
        var state = pipe.StateOf(Ada);
        Assert.Equal("smooth", ((BrushPreset)state.Extra[BrushPreset.StateKey]).Kind);
        Assert.Equal("dig", ((BrushPreset)state.Extra[BrushPreset.StateKeyOf(2)]).Kind);
        Assert.Equal("paint", ((BrushPreset)state.Extra[BrushPreset.StateKeyOf(3)]).Kind);
        Assert.Empty(given);
    }

    [Fact]
    public void The_settings_text_for_the_other_numbers_skips_a_broken_part()
    {
        var dig = new BrushPreset("dig", 2, 1, "none", Mask: "ground,5");
        var paint = new BrushPreset("paint", 6.5, 0.45, "linear", Pattern: "9:2,12:1");
        string text = BrushPreset.WithNumber(BrushPreset.WithNumber("", 3, paint), 2, dig);
        Assert.Equal("2:" + dig.Text + "|3:" + paint.Text, text);
        var read = BrushPreset.ParseNumbered(text + "|4:kind=wobbly|nonsense|12:" + dig.Text);
        Assert.Equal([2, 3], read.Keys.Order());
        Assert.Equal(dig, read[2]);
        Assert.Equal(paint, read[3]);
        Assert.Empty(BrushPreset.ParseNumbered(""));
        Assert.Equal(paint, BrushPreset.ParseNumbered(BrushPreset.WithNumber(text, 2, paint))[2]);
    }

    [Fact]
    public void Every_numbered_icon_ships_as_its_own_256_px_RGBA_png()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "KilnShaper.csproj"))) d = d.Parent;
        Assert.NotNull(d);
        var pictures = new HashSet<string>();
        for (int n = 1; n <= ShaperBrushItem.Count; n++)
        {
            byte[] file = File.ReadAllBytes(Path.Combine(d.FullName, ShaperBrushItem.IconPathOf(n)));
            Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, file[..4]);
            static int Be(byte[] b, int at) => b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3];
            Assert.Equal((256, 256, 8, 6), (Be(file, 16), Be(file, 20), (int)file[24], (int)file[25]));
            pictures.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)));
        }
        Assert.Equal(ShaperBrushItem.Count, pictures.Count);
    }

    // ---- //brush ----

    [Fact]
    public void Brush_gives_the_brush_once_and_says_so()
    {
        var r = Brush(Ada, "smooth", "6", "0.5", "edge=soft");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Shaper Brush set: smooth, size 6, strength 50%, soft edge. Your Shaper Brush is in your bag.", r.Text);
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
        Assert.StartsWith("Shaper Brush set: smooth, size 6, strength 50%, firm edge.", r.Text);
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
        Assert.StartsWith("Shaper Brush set: smooth, size 8, strength 50%, soft edge.", r.Text);
        r = Brush(Ada, "strength=0.25");
        Assert.StartsWith("Shaper Brush set: smooth, size 8, strength 25%, soft edge.", r.Text);
        r = Brush(Ada, "paint", "stone");
        Assert.StartsWith("Shaper Brush set: paint, size 8, strength 25%, soft edge, stone.", r.Text);
        var args = Forwarded(r);
        Assert.Equal("paint", args.Get("kind"));
        Assert.Equal(8, args.GetInt("radius"));
        Assert.Equal(0.25, args.GetDouble("strength"));
        Assert.Equal("smooth", args.Get("falloff"));
        Assert.Equal("9", args.Get("pattern"));
        // Another player's brush is their own.
        perms.Grant(Bo, ShaperNodes.Use);
        Assert.StartsWith("Shaper Brush set: dig, size 4, strength 100%, firm edge.", Brush(Bo, "dig").Text);
    }

    [Fact]
    public void Brush_alone_shows_the_settings_and_gives_a_missing_brush()
    {
        Brush(Ada, "flatten", "3");
        inBag = false;
        var r = Brush(Ada);
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Shaper Brush: level, size 3, strength 100%, firm edge. Your Shaper Brush is in your bag.", r.Text);
        Assert.Equal(2, given.Count);
        Assert.Equal("flatten", Forwarded(r).Get("kind"));
    }

    [Fact]
    public void A_full_bag_still_saves_the_settings()
    {
        giveAnswer = GiveOutcome.BagFull;
        var r = Brush(Ada, "dig", "5");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Shaper Brush set: dig, size 5, strength 100%, firm edge. Your bag is full, so there's no Shaper Brush to hold. Settings saved.", r.Text);
        Assert.Equal("dig", Forwarded(r).Get("kind"));
        giveAnswer = GiveOutcome.Given;
        Assert.StartsWith("Shaper Brush: dig, size 5", Brush(Ada).Text);
    }

    // ---- review fixes (s3-brush review of 8dd42ee) ----

    [Fact]
    public void A_flatten_height_is_typed_kept_forwarded_and_cleared()
    {
        var r = Brush(Ada, "flatten", "6", "y=40");
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("Shaper Brush set: level, size 6, strength 100%, firm edge, levels to y=40.", r.Text);
        Assert.Equal(40, Forwarded(r).GetInt("y"));
        r = Brush(Ada, "8");
        Assert.StartsWith("Shaper Brush set: level, size 8, strength 100%, firm edge, levels to y=40.", r.Text);
        var preset = BrushPreset.Read(Forwarded(r).Items)!;
        Assert.Equal(40, preset.Y);
        Assert.Equal(preset, BrushPreset.Parse(preset.Text));
        r = Brush(Ada, "y=none");
        Assert.StartsWith("Shaper Brush set: level, size 8, strength 100%, firm edge.", r.Text);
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
        Assert.StartsWith("Shaper Brush: smooth, size 6,", Brush(Ada).Text);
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
        Assert.Contains("Your Shaper Brush is on its way to your bag.", (await second).Text);
        gate.SetResult(new GiveResult(GiveOutcome.Given, ""));
        Assert.Contains("Your Shaper Brush is in your bag.", (await first).Text);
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
        Assert.StartsWith("Shaper Brush set: smooth, size 8, strength 30%", typed.Text);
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
        Assert.StartsWith("Shaper Brush: raise, size 4, strength 100%, firm edge, stone.", Brush(Ada).Text);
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
        Assert.StartsWith("Shaper Brush: smooth, size 7, strength 40%, fading edge.", Brush(Ada).Text);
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
        Assert.DoesNotContain("Shaper Brush set", r.Text);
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
