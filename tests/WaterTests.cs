using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.WaterOps;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>A fake of the water seam: records every call and answers as a test says.</summary>
public sealed class FakeWater : IShaperWater
{
    public bool Available { get; set; } = true;
    public List<WaterEditSettings> Begins { get; } = [];
    public List<(string Kind, CellBox Box)> Calls { get; } = [];
    public int Commits { get; private set; }
    public int Disposed { get; private set; }
    public long Journal { get; set; } = 77;
    public FakeCellHistory? CellHistory { get; set; }
    public Exception? BeginFailure { get; set; }

    /// <summary>The answer for a call (default: done, two cells of water per column).</summary>
    public Func<string, CellBox, int, WaterCall>? Answer { get; set; }

    /// <summary>When set, the first call waits for it.</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>drain-order: the column reads (<see cref="IShaperWater.HasWater"/>), in order.</summary>
    public List<CellBox> Reads { get; } = [];

    /// <summary>drain-order: whether a read finds water (null: the read failed). Unset: every read fails.</summary>
    public Func<CellBox, bool?>? Wet { get; set; }

    /// <summary>The water in a column, in cells (null: the read failed). Unset: every read fails.</summary>
    public Func<CellBox, double?>? Amount { get; set; }

    public double? WaterIn(CellBox column) => Amount?.Invoke(column);

    public bool? HasWater(CellBox column)
    {
        Reads.Add(column);
        return Wet?.Invoke(column);
    }

    public IShaperWaterEdit Begin(WaterEditSettings settings)
    {
        Begins.Add(settings);
        if (BeginFailure is { } failure) throw failure;
        return new Edit(this, settings);
    }

    private sealed class Edit(FakeWater water, WaterEditSettings settings) : IShaperWaterEdit
    {
        public Task<WaterCall> Fill(CellBox box) => Call("fill", box);
        public Task<WaterCall> Clear(CellBox box) => Call("clear", box);

        private async Task<WaterCall> Call(string kind, CellBox box)
        {
            water.Calls.Add((kind, box));
            if (water.Gate is { } gate) { water.Gate = null; await gate.Task; }
            int columns = box.SizeX * box.SizeZ;
            var result = water.Answer?.Invoke(kind, box, water.Calls.Count) ??
                   new WaterCall(true, "", kind == "fill" ? 2.0 * columns : 0, kind == "clear" ? 2.0 * columns : 0, columns, 0);
            if (kind == "fill" && water.CellHistory is { } history && settings.SharedOptions is { } options)
            {
                double left = result.Added;
                for (int z = box.Z; z < box.Z + box.SizeZ; z++)
                for (int y = box.Y; y < box.Y + box.SizeY; y++)
                for (int x = box.X; x < box.X + box.SizeX && left > 0; x++)
                {
                    double amount = Math.Min(1, left);
                    history.Pour(options, new(x, y, z), amount); left -= amount;
                }
            }
            return result;
        }

        public long Commit() { water.Commits++; return water.Journal; }
        public void Dispose() => water.Disposed++;
    }
}

/// <summary>s4-water: <c>//set water</c>, <c>//fill water</c> and <c>//drain</c> on Kiln.Water, through the request pipeline.</summary>
public sealed class WaterTests
{
    private const byte Dirt = 5;
    private static readonly EntityId Root = new(5), Ada = new(3);
    private readonly FakeWorld world = new();
    private readonly FakeGuard guard = new();
    private readonly FakeLocator locator = new();
    private readonly FakePermissions perms = new();
    private readonly FakeReplies replies = new();
    private readonly ShaperServerSettings settings = new();
    private readonly FakeWater water = new();
    private RequestPipeline? pipe;

    /// <summary>drain-order review: where <see cref="FakeWater.Calls"/> stood at each server tick.</summary>
    private readonly List<int> tickMarks = [];
    private uint nextId = 1;
    private long later;

    private RequestPipeline Pipe()
    {
        if (pipe is not null) return pipe;
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, guard, locator, () => settings, registry) { Water = water };
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        perms.Grant(Root, ShaperNodes.Admin);
        perms.Grant(Ada, ShaperNodes.Use);
        return pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies, () => Environment.TickCount64 + later,
            nextTick: async () => { tickMarks.Add(water.Calls.Count); await Task.Yield(); });
    }

    private Task<OperationOutcome> Run(EntityId who, string op, params string[] words) => Send(who, RequestFlags.None, op, words);

    private Task<OperationOutcome> Send(EntityId who, RequestFlags flags, string op, params string[] words)
    {
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return Pipe().Submit(new ShaperCaller(who, "p", 0, true), new ShaperRequest(nextId++, p.Op, null, p.Args, p.Flags | flags, 7));
    }

    /// <summary>A panel request (not typed): named arguments only.</summary>
    private Task<OperationOutcome> Panel(EntityId who, RequestFlags flags, string op, ShaperArgs args) =>
        Pipe().Submit(new ShaperCaller(who, "p", 0, false), new ShaperRequest(nextId++, op, null, args, flags, 7));

    private async Task Select(EntityId who, string a, string b)
    {
        Assert.True((await Run(who, "pos1", a)).Ok);
        Assert.True((await Run(who, "pos2", b)).Ok);
    }

    /// <summary>Ground below y=0 from -8 to 8, with a 2×2×3 pit at x 2..3, z 0..1; the player stands at the origin.</summary>
    private void PitWorld(EntityId who)
    {
        for (int x = -10; x <= 10; x++)
        for (int z = -10; z <= 10; z++)
        for (int y = -9; y < 0; y++)
            if (!(x is >= 2 and <= 3 && z is >= 0 and <= 1 && y >= -3))
                world.Cells[new CellPos(x, y, z)] = Voxel.Of(Dirt, 255);
        locator.Positions[who.Value] = new WorldPosition(0.25, 0.0, 0.25);
    }

    // ---- //set water ----

    [Fact]
    public async Task Set_water_fills_the_selection_through_Kiln_Water_as_one_undo_entry()
    {
        await Select(Root, "0,0,0", "3,1,2");
        var r = await Run(Root, "set", "water");
        Assert.True(r.Ok, r.Text);
        var begin = Assert.Single(water.Begins);
        Assert.Equal("Water: 12 columns", begin.Label);
        Assert.Equal(Root, begin.Actor);
        Assert.Equal(3, water.Calls.Count);
        Assert.All(water.Calls, c => Assert.Equal("fill", c.Kind));
        Assert.Equal([new CellBox(0, 0, 0, 4, 2, 1), new CellBox(0, 0, 1, 4, 2, 1), new CellBox(0, 0, 2, 4, 2, 1)], water.Calls.Select(c => c.Box));
        Assert.Equal(1, water.Commits);
        Assert.Equal(77, r.JournalId);
        Assert.Equal(24, r.CellsChanged);
        Assert.Contains("about 24 cells of water in 12 columns", r.Text);
        Assert.Contains("Undo takes back what's still there.", r.Text);
        world.AssertUntouched(); // never a voxel job
    }

    [Fact]
    public async Task Set_water_from_the_panel_hands_over_too_and_the_material_word_is_any_case()
    {
        await Select(Root, "0,0,0", "1,0,1");
        Assert.True((await Panel(Root, RequestFlags.None, "set", new ShaperArgs().Set("material", "Water"))).Ok);
        Assert.True((await Run(Root, "set", "pattern=water")).Ok);
        Assert.Equal(2, water.Begins.Count);
    }

    [Fact]
    public async Task A_round_selection_hands_Kiln_one_span_per_column()
    {
        KilnShaper.Adapters.CoreSelection.Register();
        await Select(Root, "0,0,0", "4,4,4");
        Assert.True((await Run(Root, "sel", "sphere")).Ok);
        var r = await Run(Root, "set", "water");
        Assert.True(r.Ok, r.Text);
        Assert.All(water.Calls, c => { Assert.Equal(1, c.Box.SizeX); Assert.Equal(1, c.Box.SizeZ); });
        Assert.Equal(water.Calls.Count, water.Calls.Select(c => (c.Box.X, c.Box.Z)).Distinct().Count());
    }

    [Fact]
    public async Task Water_mixed_with_materials_or_in_other_actions_is_refused_plainly()
    {
        await Select(Root, "0,0,0", "1,0,1");
        var mix = await Run(Root, "set", "water:1,5:1");
        Assert.False(mix.Ok);
        Assert.Equal(KernelArgs.NoWater, mix.Text);
        Assert.Equal(KernelArgs.NoWater, (await Run(Root, "replace", "5", "water:1,6:1")).Text);
        Assert.Contains("can't use a mask", (await Run(Root, "set", "water", "mask=surface")).Text);
        Assert.Empty(water.Begins);
    }

    [Fact]
    public async Task Too_tall_an_area_for_the_tier_is_refused_before_anything_runs()
    {
        perms.Grant(Ada, ShaperNodes.WaterFill, ShaperNodes.WaterDrain);
        settings.Builder.WaterMaxHeight = 128; // a height limit the server owner set (none by default)
        await Select(Ada, "0,0,0", "1,200,1");
        var r = await Run(Ada, "set", "water");
        Assert.False(r.Ok);
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Equal("That's 201 cells tall. You can change water up to 128 cells tall at once. Mark a smaller area.", r.Text);
        Assert.Equal(r.Text, (await Run(Ada, "drain")).Text);
        Assert.Equal(RefusalCode.TooLarge, (await Send(Ada, RequestFlags.Preview, "set", "water")).Code); // previews too
        Assert.Empty(water.Begins);

        settings.Builder.WaterMaxHeight = 10;
        await Select(Ada, "0,0,0", "1,10,1");
        Assert.Equal("That's 11 cells tall. You can change water up to 10 cells tall at once. Mark a smaller area.",
            (await Run(Ada, "set", "water")).Text);
        await Select(Ada, "0,0,0", "1,9,1");
        Assert.True((await Run(Ada, "set", "water")).Ok);
    }

    [Fact]
    public void No_tier_has_a_water_height_limit_by_default()
    {
        // s8-1218 (owner: no size limit): was 128 (64 for limited), none for admins.
        var s = new ShaperServerSettings();
        Assert.Equal(0, s.Admin.WaterMaxHeight);
        Assert.Equal(0, s.Trusted.WaterMaxHeight);
        Assert.Equal(0, s.Builder.WaterMaxHeight);
        Assert.Equal(0, s.Limited.WaterMaxHeight);
        var restored = System.Text.Json.JsonSerializer.Deserialize<ShaperServerSettings>("""{"Builder":{"WaterMaxHeight":40}}""")!;
        Assert.Equal(40, restored.Builder.WaterMaxHeight);
    }

    [Fact]
    public async Task With_no_Shaper_height_limit_Kiln_s_own_refusal_is_passed_on()
    {
        await Select(Root, "0,0,0", "1,199,1"); // 200 tall: no Shaper limit for admins
        var ok = await Run(Root, "set", "water");
        Assert.True(ok.Ok, ok.Text);
        Assert.Equal(200, Height(water.Calls));
        Assert.All(water.Calls, c => Assert.InRange(c.Box.SizeY, 1, 8));

        // a Kiln that still caps the height (deb62379) says so; Shaper doesn't check for it first
        water.Answer = (_, box, _) => new WaterCall(false, "water columns are at most 128 cells tall per edit (sampling safety budget)", 0, 0, 0, box.SizeX);
        var r = await Run(Root, "set", "water");
        Assert.Equal(RefusalCode.WorldRefused, r.Code);
        Assert.Equal("Water columns are at most 128 cells tall per edit. Nothing was changed.", r.Text);
    }

    [Fact]
    public async Task The_drain_radius_and_the_fill_depth_follow_the_tier_s_height()
    {
        perms.Grant(Ada, ShaperNodes.WaterFill, ShaperNodes.WaterDrain);
        locator.Positions[Ada.Value] = new WorldPosition(0.25, 0.0, 0.25);
        settings.Builder.WaterMaxHeight = 128; // a height limit the server owner set (none by default)
        Assert.Contains("from 1 to 63", (await Run(Ada, "drain", "64")).Text); // 128 tall: 2 × 63 + 1
        settings.Builder.WaterMaxHeight = 21;
        Assert.Contains("from 1 to 10", (await Run(Ada, "drain", "11")).Text);
        water.Calls.Clear();
        Assert.True((await Run(Ada, "drain", "10")).Ok);
        Assert.Equal(21, Height(water.Calls)); // in slabs from the top down (drain-order)

        PitWorld(Ada);
        settings.Builder.WaterMaxHeight = 3;
        Assert.Contains("from 1 to 3", (await Run(Ada, "fill", "water", "4", "4")).Text);
        Assert.True((await Run(Ada, "fill", "water", "4")).Ok); // the default depth stays within the limit

        locator.Positions[Root.Value] = new WorldPosition(0.25, 0.0, 0.25);
        water.Calls.Clear();
        var big = await Run(Root, "drain", "70");                  // admins: no Shaper height limit
        Assert.True(big.Ok, big.Text);
        Assert.Equal(141, Height(water.Calls));
    }

    /// <summary>The calls with the parts of a row that follow each other joined again (the drain cuts a row where a tick ends).</summary>
    private static List<CellBox> Merged(IEnumerable<CellBox> calls)
    {
        var merged = new List<CellBox>();
        foreach (var b in calls)
        {
            if (merged.Count > 0 && merged[^1] is var last && last.Y == b.Y && last.Z == b.Z && last.SizeY == b.SizeY
                && last.SizeZ == 1 && b.SizeZ == 1 && last.X + last.SizeX == b.X)
                merged[^1] = last with { SizeX = last.SizeX + b.SizeX };
            else merged.Add(b);
        }
        return merged;
    }

    /// <summary>How tall the calls reach, from the lowest cell to the highest.</summary>
    private static int Height(List<(string Kind, CellBox Box)> calls) =>
        calls.Max(c => c.Box.Y + c.Box.SizeY) - calls.Min(c => c.Box.Y);

    // ---- refusals and rights ----

    [Fact]
    public async Task Without_Kiln_Water_the_refusal_says_this_game_build_can_t_edit_water()
    {
        water.Available = false;
        await Select(Root, "0,0,0", "1,0,1");
        var r = await Run(Root, "set", "water");
        Assert.Equal(RefusalCode.Unavailable, r.Code);
        Assert.Equal("Kiln can't change water on this server's version of the game yet.", r.Text);
        Assert.Equal(r.Text, (await Run(Root, "drain")).Text);
        PitWorld(Root);
        Assert.Equal(r.Text, (await Run(Root, "fill", "water", "4")).Text);
        Assert.Empty(water.Begins);
    }

    [Fact]
    public void The_minimum_Kiln_comes_from_the_one_project_constant()
    {
        Assert.Equal("32.17", ShaperKilnVersion.Short("0.2.0-dev.32.17"));
        Assert.Equal("32.18", ShaperKilnVersion.Short("0.2.0-dev.32.18-local"));
        Assert.Equal("0.3.0", ShaperKilnVersion.Short("0.3.0"));
        // the manifest's kiln dependency and the refusals read the same project constant
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KilnShaper.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        string project = File.ReadAllText(Path.Combine(dir!.FullName, "KilnShaper.csproj"));
        // 1.4.0 ships as a .kiln package (Context.Files, Kiln 32.23): one minimum, 32.23.
        Assert.Equal("0.2.0-dev.33.7", ShaperKilnVersion.Minimum);
        Assert.Contains("<ShaperMinKiln>0.2.0-dev.33.7</ShaperMinKiln>", project);
        Assert.Contains("<KilnDependency Include=\"kiln\" Version=\"&gt;=$(ShaperMinKiln)\" />", project);
        Assert.Equal(1, project.Split("<KilnDependency Include=\"kiln\"").Length - 1);
        foreach (var built in Directory.EnumerateFiles(Path.Combine(dir.FullName, "bin"), "kiln.mod.json", SearchOption.AllDirectories))
            Assert.Contains($"\"kiln\": \">={ShaperKilnVersion.Minimum}\"", File.ReadAllText(built));
    }

    [Fact]
    public async Task Water_needs_its_own_permission_nodes()
    {
        await Select(Ada, "0,0,0", "1,0,1");
        var r = await Run(Ada, "set", "water");
        Assert.Equal(RefusalCode.NoPermission, r.Code);
        Assert.Contains("Water", r.Text);
        perms.Grant(Ada, ShaperNodes.WaterFill);
        Assert.True((await Run(Ada, "set", "water")).Ok);
        Assert.Equal(RefusalCode.NoPermission, (await Run(Ada, "drain")).Code);
        perms.Grant(Ada, ShaperNodes.WaterDrain);
        Assert.True((await Run(Ada, "drain")).Ok);
        Assert.Contains(ShaperNodes.All, n => n.Node == "shaper.water.fill");
        Assert.Contains(ShaperNodes.All, n => n.Node == "shaper.water.drain");
    }

    [Fact]
    public async Task The_pipeline_checks_bases_and_size_first()
    {
        perms.Grant(Ada, ShaperNodes.WaterFill, ShaperNodes.Bases);
        guard.Bases.Add(new TouchedBase("Bo's base", new CellBox(0, 0, 0, 4, 4, 4), false, "You can't build in Bo's base."));
        await Select(Ada, "0,0,0", "1,0,1");
        var r = await Run(Ada, "set", "water");
        Assert.Equal(RefusalCode.Base, r.Code);
        Assert.Empty(water.Begins);
        settings.Builder.MaxSelectionCells = 10;
        await Select(Ada, "10,0,10", "20,0,20");
        Assert.Equal(RefusalCode.TooLarge, (await Run(Ada, "set", "water")).Code);
        Assert.Empty(water.Begins);
    }

    /// <summary>Kiln asks about the columns around the water too: when it pours, and before it takes a pour or a drain back.</summary>
    [Theory]
    [InlineData("set", "water")]
    [InlineData("drain")]
    public async Task Water_keeps_one_more_row_away_from_another_players_base(params string[] line)
    {
        perms.Grant(Ada, ShaperNodes.WaterFill, ShaperNodes.WaterDrain, ShaperNodes.Bases);
        guard.WaterSides = 1;
        await Select(Ada, "0,0,0", "1,0,1");
        async Task Both(bool goes, CellBox home, bool mine = false)
        {
            guard.Bases.Clear();
            guard.Found("Bo's base", home, mine);
            water.Begins.Clear();
            foreach (var flags in new[] { RequestFlags.Preview, RequestFlags.None })
            {
                later += 1_000; // not too fast
                var r = await Send(Ada, flags, line[0], line[1..]);
                Assert.True(goes ? r.Ok : r.Code == RefusalCode.Base && r.Text == "You can't build in Bo's base.", $"{home} {flags}: {r.Code} {r.Text}");
            }
            Assert.Equal(goes ? 1 : 0, water.Begins.Count);
        }
        foreach (int free in new[] { 0, 1, 2 }) // rows between the water and the base
        {
            await Both(free > 1, new CellBox(2 + free, 0, 0, 8, 8, 8));
            await Both(free > 1, new CellBox(-8 - free, 0, 0, 8, 8, 8));
            await Both(free > 1, new CellBox(0, 0, 2 + free, 8, 8, 8));
            await Both(free > 1, new CellBox(0, 0, -8 - free, 8, 8, 8));
            await Both(free > 0, new CellBox(0, 1 + free, 0, 8, 8, 8)); // above and below it only touches
            await Both(free > 0, new CellBox(0, -8 - free, 0, 8, 8, 8));
        }
        await Both(true, new CellBox(3, 0, 0, 8, 8, 8), mine: true);
        await Both(true, new CellBox(0, 0, 0, 8, 8, 8), mine: true);
    }

    [Fact]
    public void No_tier_has_a_water_column_limit_by_default()
    {
        // s8-1218 (owner: no size limit): was 8,192 / 4,096 / 1,024, none for admins.
        var s = new ShaperServerSettings();
        Assert.Equal(0, s.Admin.WaterColumnsPerEdit);
        Assert.Equal(0, s.Trusted.WaterColumnsPerEdit);
        Assert.Equal(0, s.Builder.WaterColumnsPerEdit);
        Assert.Equal(0, s.Limited.WaterColumnsPerEdit);
        var restored = System.Text.Json.JsonSerializer.Deserialize<ShaperServerSettings>("""{"Builder":{"WaterColumnsPerEdit":300}}""")!;
        Assert.Equal(300, restored.Builder.WaterColumnsPerEdit);
    }

    [Fact]
    public async Task A_water_edit_over_the_tier_s_column_limit_is_refused_in_plain_words()
    {
        perms.Grant(Ada, ShaperNodes.WaterFill, ShaperNodes.WaterDrain);
        settings.Builder.WaterColumnsPerEdit = 12;
        await Select(Ada, "0,0,0", "3,0,3"); // 16 columns
        var r = await Run(Ada, "set", "water");
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Equal("That's 16 columns of water. You can change up to 12 at once. Mark a smaller area.", r.Text);
        Assert.Equal(RefusalCode.TooLarge, (await Send(Ada, RequestFlags.Preview, "set", "water")).Code); // previews too
        Assert.Equal(RefusalCode.TooLarge, (await Run(Ada, "drain")).Code);
        Assert.Empty(water.Begins);
        await Select(Ada, "0,0,0", "2,0,3"); // 12 columns
        Assert.True((await Run(Ada, "set", "water")).Ok);

        // Kiln no longer caps water itself: an admin (0, no limit) can pour more than any other tier's default.
        await Select(Root, "0,0,0", "99,0,99");
        var big = await Run(Root, "set", "water");
        Assert.True(big.Ok, big.Text);
        Assert.Contains("10,000 columns", big.Text);
    }

    [Fact]
    public async Task Kiln_checks_every_base_and_protected_area_the_water_touches()
    {
        perms.Grant(Ada, ShaperNodes.WaterFill, ShaperNodes.Bases);
        guard.Bases.Add(new TouchedBase("Ada's base", new CellBox(0, 0, 0, 8, 8, 8), true, ""));
        guard.Bases.Add(new TouchedBase("Bo's base", new CellBox(20, 0, 0, 8, 8, 8), false, "no"));
        await Select(Ada, "1,0,1", "2,0,2");
        Assert.True((await Run(Ada, "set", "water")).Ok);
        var s = Assert.Single(water.Begins);
        Assert.True(s.InBases);
        Assert.True(s.RespectZones);
        Assert.NotNull(s.MayEditBaseArea);
        Assert.True(s.MayEditBaseArea!(new CellBox(0, 0, 0, 8, 8, 8)));
        Assert.False(s.MayEditBaseArea(new CellBox(20, 0, 0, 8, 8, 8)));
        Assert.False(s.MayEditBaseArea(new CellBox(100, 0, 100, 2, 2, 2))); // no base known there: refused

        await Select(Root, "1,0,1", "2,0,2");
        Assert.True((await Run(Root, "set", "water")).Ok);
        Assert.Null(water.Begins[^1].MayEditBaseArea); // admins: any base
        Assert.True(water.Begins[^1].RespectZones);
        Assert.True((await Run(Root, "set", "water", "-p")).Ok);
        Assert.False(water.Begins[^1].RespectZones); // an admin's "include protected"
    }

    [Fact]
    public async Task Kiln_reasons_come_back_in_plain_words_with_what_was_done()
    {
        water.Answer = (kind, box, n) => n == 2
            ? new WaterCall(false, "the actor may not edit that base", 1.5, 0, 1, 3)
            : new WaterCall(true, "", 8, 0, 4, 0);
        await Select(Root, "0,0,0", "3,0,2");
        var r = await Run(Root, "set", "water");
        Assert.False(r.Ok);
        Assert.Equal(RefusalCode.WorldRefused, r.Code);
        Assert.StartsWith("That reaches into a base you can't build in.", r.Text);
        Assert.Contains("about 10 cells of water went into 5 columns", r.Text);
        Assert.Equal(2, water.Calls.Count); // it stopped there
        Assert.Equal(1, water.Commits);     // and kept what it did as one undo entry
    }

    [Theory]
    [InlineData("inside a base (pass InBases)", "That reaches into a base")]
    [InlineData("a protected zone", "protected area")]
    [InlineData("outside the voxel grid", "edge of the world")]
    [InlineData("that water isn't loaded yet, or the game's water isn't running (timed out)", "isn't loaded yet")]
    [InlineData("the water area's voxel tiles aren't loaded yet (timed out)", "isn't loaded yet")]
    [InlineData("the step's water write budget is spent (timed out)", "busy with water")]
    [InlineData("water is off on this server", "Kiln can't change water on this server's version of the game yet.")]
    [InlineData("the water edit was canceled", "Another mod stopped this water edit.")]
    [InlineData("something new from Kiln", "The game refused part of the water change.")]
    public void Every_Kiln_reason_has_plain_words(string kiln, string plain) => Assert.Contains(plain, WaterWords.Plain(kiln));

    [Fact]
    public async Task Another_mod_s_veto_is_not_called_a_cancel()
    {
        water.Answer = (_, box, _) => new WaterCall(false, "the water edit was canceled", 0, 0, 0, box.SizeX * box.SizeZ);
        await Select(Root, "0,0,0", "1,0,1");
        var r = await Run(Root, "set", "water");
        Assert.Equal(RefusalCode.WorldRefused, r.Code);
        Assert.Equal("Another mod stopped this water edit. Nothing was changed.", r.Text);
    }

    [Fact]
    public async Task Nothing_to_fill_is_said_and_no_entry_is_kept()
    {
        water.Answer = (_, box, _) => new WaterCall(true, "", 0, 0, box.SizeX, 0);
        await Select(Root, "0,0,0", "1,0,1");
        var r = await Run(Root, "set", "water");
        Assert.Equal(RefusalCode.Nothing, r.Code);
        Assert.Contains("no room for more water", r.Text);
    }

    // ---- previews and tokens ----

    [Fact]
    public async Task A_preview_sends_a_box_marker_and_a_token_and_changes_nothing()
    {
        await Select(Root, "0,0,0", "3,1,2");
        world.Cells[new CellPos(0, 0, 0)] = Voxel.Of(Dirt, 255); // one solid cell: 23 open
        var p = await Send(Root, RequestFlags.Preview, "set", "water");
        Assert.True(p.Ok, p.Text);
        Assert.Empty(water.Begins);
        Assert.Equal("box", p.Data!.Get("preview"));
        Assert.Equal(1.0, p.Data.GetDouble("x"));
        Assert.Equal(2.0, p.Data.GetDouble("sizeX"));
        Assert.Equal(23, p.Data.GetInt("cells"));
        Assert.Contains("up to 23 empty cells in 12 columns", p.Text);
        string token = p.Data.Get("preview.token")!;
        Assert.False(string.IsNullOrEmpty(token));

        Assert.True((await Run(Root, "set", "water", "preview.token=" + token)).Ok);
        Assert.Single(water.Begins);
        // a token is used once, and never for other words
        Assert.Contains("out of date", (await Run(Root, "set", "water", "preview.token=" + token)).Text);
        var again = await Send(Root, RequestFlags.Preview, "set", "water");
        Assert.Contains("out of date", (await Run(Root, "set", "water", "-t", "preview.token=" + again.Data!.Get("preview.token"))).Text);
    }

    [Fact]
    public async Task A_fill_preview_pins_where_the_player_stood()
    {
        PitWorld(Root);
        var p = await Send(Root, RequestFlags.Preview, "fill", "water", "6");
        Assert.True(p.Ok, p.Text);
        Assert.Contains("up to 12 empty cells in 4 columns", p.Text);
        locator.Positions[Root.Value] = new WorldPosition(-4.0, 0.0, -4.0); // walked away
        var r = await Run(Root, "fill", "water", "6", "preview.token=" + p.Data!.Get("preview.token"));
        Assert.True(r.Ok, r.Text);
        Assert.Equal(4, water.Calls.Count);
        Assert.All(water.Calls, c => Assert.Equal(new CellBox(c.Box.X, -3, c.Box.Z, 1, 3, 1), c.Box));
    }

    // ---- //fill water ----

    [Fact]
    public async Task Fill_water_fills_the_basin_below_the_feet_column_by_column()
    {
        PitWorld(Root);
        var r = await Run(Root, "fill", "water", "6");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Water: 4 columns", Assert.Single(water.Begins).Label);
        Assert.Equal(
            [new CellBox(2, -3, 0, 1, 3, 1), new CellBox(3, -3, 0, 1, 3, 1), new CellBox(2, -3, 1, 1, 3, 1), new CellBox(3, -3, 1, 1, 3, 1)],
            water.Calls.Select(c => c.Box));
        world.AssertUntouched();
    }

    [Fact]
    public async Task Fill_water_takes_a_default_radius_and_says_what_is_wrong()
    {
        PitWorld(Root);
        Assert.True((await Run(Root, "fill", "water")).Ok); // radius 8 by default
        Assert.Contains("radius", (await Run(Root, "fill", "water", "0")).Text); // s8-1218: no top radius (was 64)
        Assert.Contains("depth", (await Run(Root, "fill", "water", "4", "0")).Text);
        locator.Positions[Root.Value] = new WorldPosition(-3.0, 0.0, -3.0); // flat ground, no pit within two cells
        Assert.Contains("no hole", (await Run(Root, "fill", "water", "2")).Text);
        locator.Positions[Root.Value] = new WorldPosition(4.25, -1.0, 4.25);
        Assert.Contains("solid", (await Run(Root, "fill", "water", "2")).Text);
        Assert.Single(water.Begins);
    }

    // ---- //drain ----

    [Fact]
    public async Task Drain_clears_the_selection()
    {
        await Select(Root, "0,0,0", "3,1,2");
        var r = await Run(Root, "drain");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Drain: 12 columns", Assert.Single(water.Begins).Label);
        Assert.All(water.Calls, c => Assert.Equal("clear", c.Kind));
        Assert.Contains("Drained about 24 cells of water from 12 columns", r.Text);
    }

    [Fact]
    public async Task Drain_with_a_radius_clears_the_round_area_around_the_player()
    {
        locator.Positions[Root.Value] = new WorldPosition(0.25, 0.0, 0.25);
        var r = await Run(Root, "drain", "2");
        Assert.True(r.Ok, r.Text);
        // radius 2: rows of 3, 5, 5, 5, 3 columns (dx² + dz² ≤ 6), 5 cells tall from two below the feet
        Assert.Equal([3, 5, 5, 5, 3], water.Calls.Select(c => c.Box.SizeX));
        Assert.All(water.Calls, c => { Assert.Equal(-2, c.Box.Y); Assert.Equal(5, c.Box.SizeY); });
        Assert.Equal("Drain: 21 columns", water.Begins[0].Label);
    }

    [Fact]
    public async Task Drain_without_a_selection_or_radius_says_what_to_do()
    {
        var r = await Run(Root, "drain");
        Assert.Equal(RefusalCode.NoSelection, r.Code);
        Assert.Contains("/sh drain 6", r.Text);
        perms.Grant(Ada, ShaperNodes.WaterDrain);
        settings.Builder.WaterMaxHeight = 128; // a height limit the server owner set (none by default)
        Assert.Contains("radius", (await Run(Ada, "drain", "99")).Text);
        Assert.Empty(water.Begins);
    }

    // ---- confirm, temporary, cancel ----

    [Fact]
    public async Task With_undo_off_a_typed_water_command_needs_confirm()
    {
        settings.HistoryEntries = 0;
        await Select(Root, "0,0,0", "1,0,1");
        var ask = await Run(Root, "set", "water");
        Assert.True(ask.Ok);
        Assert.Contains("can't be undone", ask.Text);
        Assert.Contains("/sh set water -k confirm", ask.Text);
        Assert.Empty(water.Begins);
        var done = await Run(Root, "set", "water", "confirm");
        Assert.True(done.Ok, done.Text);
        Assert.Contains("Undo is off", done.Text);
        Assert.Single(water.Begins);
        locator.Positions[Root.Value] = new WorldPosition(0.25, 0.0, 0.25);
        Assert.Contains("/sh drain 3 -k confirm", (await Run(Root, "drain", "3")).Text);
        settings.HistoryEntries = 64;
        Assert.True((await Run(Root, "drain")).Ok); // undo on: no confirm
    }

    // Undo and redo are refused while materials have to be paid for, so the reply doesn't offer them.
    [Fact]
    public async Task Water_offers_no_undo_while_materials_are_paid_for()
    {
        settings.RequireMaterials = true;
        settings.AdminsBuildFree = false;
        await Select(Root, "0,0,0", "1,0,1");
        var done = await Run(Root, "set", "water");
        Assert.True(done.Ok, done.Text);
        Assert.Contains("Undo is off", done.Text);
        Assert.DoesNotContain("//undo", done.Text);
        Assert.Equal(RefusalCode.InsufficientMaterials, (await Run(Root, "undo")).Code);
    }

    [Fact]
    public async Task The_confirm_line_keeps_the_temporary_kept_and_protected_switches()
    {
        settings.HistoryEntries = 0;
        await Select(Root, "0,0,0", "1,0,1");
        var temp = await Run(Root, "set", "water", "-t");
        Assert.Contains("/sh set water -t confirm", temp.Text);
        Assert.Empty(water.Begins);
        var done = await Run(Root, "set", "water", "-t", "confirm");
        Assert.True(done.Ok, done.Text);
        Assert.True(Assert.Single(water.Begins).Temporary); // the confirmed edit is still temporary

        locator.Positions[Root.Value] = new WorldPosition(0.25, 0.0, 0.25);
        var prot = await Run(Root, "drain", "3", "-p");
        Assert.Contains("/sh drain 3 -k -p confirm", prot.Text);
        Assert.True((await Run(Root, "drain", "3", "-k", "-p", "confirm")).Ok);
        Assert.False(water.Begins[1].Temporary);
        Assert.False(water.Begins[1].RespectZones); // admin with -p goes through kept areas
    }

    [Fact]
    public async Task Temporary_water_says_where_the_game_keeps_it_anyway()
    {
        await Select(Root, "0,0,0", "1,0,1");
        var r = await Run(Root, "set", "water", "-t");
        Assert.True(r.Ok);
        Assert.True(water.Begins[0].Temporary);
        Assert.Contains("inside bases and kept areas", r.Text);
    }

    [Fact]
    public async Task Cancel_stops_between_calls_and_keeps_what_was_done_as_one_entry()
    {
        var gate = water.Gate = new TaskCompletionSource();
        await Select(Root, "0,0,0", "3,0,3");
        var running = Run(Root, "set", "water");
        Assert.False(running.IsCompleted);
        Assert.Equal(RefusalCode.Busy, (await Run(Root, "set", "water")).Code);
        Assert.True(Pipe().Cancel(Root, 0));
        gate.SetResult();
        var r = await running;
        Assert.False(r.Ok);
        Assert.StartsWith("Stopped after 4 of 16 columns", r.Text);
        Assert.Single(water.Calls);
        Assert.Equal(1, water.Commits);

        // The undo entry is named for the 4 columns done, not the 16 planned.
        world.HistoryList.Add(new HistoryEntry(77, "Water: 16 columns", 8, DateTimeOffset.UnixEpoch));
        Assert.Equal("Water: 4 columns", (await Run(Root, "history")).Data!.Get("undo.0.label"));
        Assert.StartsWith("Undoing Water: 4 columns would", (await Send(Root, RequestFlags.Preview, "undo")).Text);
        world.NextUndo = new HistoryStep(77, "Water: 16 columns", 0, 0, true, "") { WaterRestored = 8 };
        Assert.Equal("Undid Water: 4 columns: about 8 cells of water back as they were.", (await Run(Root, "undo")).Text);
    }

    [Fact]
    public async Task A_water_edit_Kiln_stops_partway_is_named_for_the_columns_done()
    {
        water.Answer = (kind, box, n) => n == 2 ? new WaterCall(false, "the area is outside the loaded world", 0, 0, 0, box.SizeX)
            : new WaterCall(true, "", 2.0 * box.SizeX, 0, box.SizeX, 0);
        await Select(Root, "0,0,0", "3,0,3");
        var r = await Run(Root, "set", "water");
        Assert.False(r.Ok);
        world.HistoryList.Add(new HistoryEntry(77, "Water: 16 columns", 8, DateTimeOffset.UnixEpoch));
        Assert.Equal("Water: 4 columns", (await Run(Root, "history")).Data!.Get("undo.0.label"));
    }

    // ---- undo ----

    [Fact]
    public async Task Undo_says_how_much_water_went_back_and_Kiln_s_reason_when_some_moved_on()
    {
        Pipe();
        world.NextUndo = new HistoryStep(5, "Water: 12 columns", 0, 0, false,
            "some water had flowed or drained away since, or could not be restored") { WaterRestored = 20.4, WaterMissing = 3.5 };
        var r = await Run(Root, "undo");
        Assert.True(r.Ok);
        Assert.Equal("Undid Water: 12 columns: about 20 cells of water back as they were. Some water had flowed or drained away since, or could not be restored.", r.Text);

        world.NextUndo = new HistoryStep(6, "Water: 4 columns", 0, 0, true, "") { WaterRestored = 8 };
        Assert.Equal("Undid Water: 4 columns: about 8 cells of water back as they were.", (await Run(Root, "undo")).Text);
        world.NextUndo = new HistoryStep(7, "Fill", 10, 0, true, "");
        Assert.Equal("Undid Fill: 10 cells back as they were.", (await Run(Root, "undo")).Text); // cells as before
    }

    [Fact]
    public void Undo_reasons_keep_Kiln_s_plain_words_and_translate_the_rest()
    {
        Assert.Equal("Some water had flowed or drained away since, or could not be restored. That reaches into a base you can't build in.",
            WaterWords.Sentence("4 cells changed since and were left alone; some water had flowed or drained away since, or could not be restored; the actor may not edit that base"));
    }

    // ---- status, help, completion ----

    [Fact]
    public async Task Water_status_tells_the_panel_whether_water_works()
    {
        var on = await Run(Root, "water.status");
        Assert.True(on.Ok);
        Assert.True(on.Data!.GetBool("available"));
        water.Available = false;
        var off = await Run(Root, "water.status");
        Assert.False(off.Data!.GetBool("available"));
        Assert.Equal("Kiln can't change water on this server's version of the game yet.", off.Data.Get("text"));
    }

    [Fact]
    public async Task Water_status_says_which_water_rights_the_player_has()
    {
        var none = await Run(Ada, "water.status");
        Assert.True(none.Ok, none.Text);
        Assert.True(none.Data!.GetBool("available"));
        Assert.False(none.Data.GetBool("fill", true));
        Assert.False(none.Data.GetBool("drain", true));
        perms.Grant(Ada, ShaperNodes.WaterDrain);
        var drain = (await Run(Ada, "water.status")).Data!;
        Assert.False(drain.GetBool("fill", true));
        Assert.True(drain.GetBool("drain"));
        var admin = (await Run(Root, "water.status")).Data!;
        Assert.True(admin.GetBool("fill"));
        Assert.True(admin.GetBool("drain"));
    }

    [Fact]
    public async Task Help_shows_water_only_to_players_with_the_water_nodes()
    {
        string group = (await Run(Ada, "help", "fill")).Text;
        Assert.DoesNotContain("/sh set water", group);
        Assert.DoesNotContain("/sh drain", group);
        Assert.DoesNotContain("water", (await Run(Ada, "help", "set")).Text);
        var drain = await Run(Ada, "help", "drain");
        Assert.Equal(RefusalCode.NoPermission, drain.Code);
        Assert.Equal("Your group can't use water on this server.", drain.Text);

        perms.Grant(Ada, ShaperNodes.WaterFill);
        group = (await Run(Ada, "help", "fill")).Text;
        Assert.Contains("/sh set water | /sh fill water [radius] [depth]", group);
        Assert.DoesNotContain("/sh drain", group);
        string set = (await Run(Ada, "help", "set")).Text;
        Assert.Contains("/sh set water fills the marked area", set);
        Assert.DoesNotContain("/sh drain", set);

        perms.Grant(Ada, ShaperNodes.WaterDrain);
        Assert.Contains("/sh drain [radius]", (await Run(Ada, "help", "fill")).Text);
        Assert.Contains("use /sh drain", (await Run(Ada, "help", "set")).Text);
        Assert.Contains("round area around you", (await Run(Ada, "help", "drain")).Text);
    }

    [Fact]
    public async Task Help_lists_the_water_commands()
    {
        var group = await Run(Root, "help", "fill");
        Assert.Contains("/sh set water | /sh fill water [radius] [depth]", group.Text);
        Assert.Contains("/sh drain [radius]", group.Text);
        Assert.Contains("/sh drain", (await Run(Root, "help", "set")).Text);
        Assert.Contains("round area around you", (await Run(Root, "help", "drain")).Text);
        Assert.Contains("fill water", (await Run(Root, "help", "fill")).Text);
    }

    [Fact]
    public void Water_is_no_material_completion_set_and_fill_offer_it_on_their_own()
    {
        Assert.DoesNotContain("water", KilnShaper.Tools.MaterialNameSet.Empty.Completions);
        Assert.Null(KilnShaper.Tools.MaterialNameSet.Empty.Lookup("water")); // never a voxel material
        Assert.Equal(["set", "fill"], WaterIds.MaterialOps);
    }

    // s6-adopt item 5: how many columns Kiln pours per server tick is a group setting (Kiln 32.17's WaterOptions.ColumnsPerStep).

    [Fact]
    public void Each_tier_pours_a_set_number_of_columns_per_tick_and_admins_the_most()
    {
        var s = new ShaperServerSettings();
        Assert.Equal(64, s.Admin.WaterColumnsPerStep);
        Assert.Equal(32, s.Trusted.WaterColumnsPerStep);
        Assert.Equal(16, s.Builder.WaterColumnsPerStep);
        Assert.Equal(8, s.Limited.WaterColumnsPerStep);
        var restored = System.Text.Json.JsonSerializer.Deserialize<ShaperServerSettings>("""{"Builder":{"WaterColumnsPerStep":3}}""")!;
        Assert.Equal(3, restored.Builder.WaterColumnsPerStep);
        var range = typeof(ShaperGroupLimits).GetProperty(nameof(ShaperGroupLimits.WaterColumnsPerStep))!
            .GetCustomAttributes(typeof(RangeAttribute), false).Cast<RangeAttribute>().Single();
        Assert.Equal(1, Convert.ToInt64(range.Min));
        Assert.Equal(256, Convert.ToInt64(range.Max));
    }

    [Fact]
    public async Task The_water_edit_asks_Kiln_for_the_tier_s_columns_per_tick()
    {
        perms.Grant(Ada, ShaperNodes.WaterFill, ShaperNodes.WaterDrain);
        await Select(Ada, "0,0,0", "3,0,3");
        Assert.True((await Run(Ada, "set", "water")).Ok);
        Assert.Equal(16, water.Begins[^1].ColumnsPerStep);
        settings.Builder.WaterColumnsPerStep = 5;
        Assert.True((await Run(Ada, "drain")).Ok);
        Assert.Equal(5, water.Begins[^1].ColumnsPerStep);
        // a value outside the range (a hand-edited file) is held to it, never 0 or a flood
        settings.Builder.WaterColumnsPerStep = 0;
        Assert.True((await Run(Ada, "set", "water")).Ok);
        Assert.Equal(1, water.Begins[^1].ColumnsPerStep);
        settings.Builder.WaterColumnsPerStep = 100_000;
        Assert.True((await Run(Ada, "set", "water")).Ok);
        Assert.Equal(256, water.Begins[^1].ColumnsPerStep);
        await Select(Root, "0,0,0", "3,0,3");
        Assert.True((await Run(Root, "set", "water")).Ok);
        Assert.Equal(64, water.Begins[^1].ColumnsPerStep);
    }

    [Fact]
    public async Task Set_water_pours_slabs_lowest_first_with_distinct_columns_and_one_entry()
    {
        await TallBox(Root);
        var result = await Run(Root, "set", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(Rows(0, 8).Concat(Rows(8, 8)).Concat(Rows(16, 8)), water.Calls.Select(c => c.Box));
        Assert.Equal(12, result.Data!.GetInt("columns"));
        Assert.Equal(72, result.CellsChanged);
        Assert.Single(water.Begins); Assert.Equal(1, water.Commits);
    }

    [Fact]
    public async Task A_slab_pour_uses_the_cost_matched_pace_and_cuts_calls_at_the_tick_budget()
    {
        settings.Admin.WaterColumnsPerStep = 4;
        await Select(Root, "0,0,0", "9,15,1");
        var result = await Run(Root, "set", "water", "-p");
        Assert.True(result.Ok, result.Text);
        int pace = DrainPlan.Of([new(0, 0, 0, 10, 16, 1), new(0, 0, 1, 10, 16, 1)], .5, false, 4).Pace;
        Assert.Equal(pace, water.Begins[0].ColumnsPerStep);
        Assert.All(water.Calls, c => Assert.True(c.Box.SizeX <= pace));
        int previous = 0;
        foreach (int mark in tickMarks.Where(m => m > previous))
        {
            Assert.Equal(pace, water.Calls.Skip(previous).Take(mark - previous).Sum(c => c.Box.SizeX));
            previous = mark;
        }
        Assert.True(water.Calls.Zip(water.Calls.Skip(1)).All(p => p.First.Box.Y <= p.Second.Box.Y));
    }

    [Fact]
    public async Task Cancel_in_a_later_slab_counts_distinct_columns_not_slab_visits()
    {
        await TallBox(Root);
        water.Answer = (_, b, n) =>
        {
            if (n == 4) Pipe().Cancel(Root, 0);
            return new(true, "", b.Count, 0, b.SizeX, 0);
        };
        var result = await Run(Root, "set", "water");
        Assert.False(result.Ok);
        Assert.StartsWith("Stopped after 12 of 12 columns", result.Text);
        Assert.Equal(1, water.Commits);
        Assert.Equal([0, 0, 0, 8], water.Calls.Select(c => c.Box.Y));
    }

    [Fact]
    public async Task Fill_water_around_the_player_uses_the_same_lowest_first_slabs()
    {
        for (int x = -6; x <= 6; x++)
        for (int z = -6; z <= 6; z++)
        for (int y = -24; y < 0; y++)
            if (!(x is >= 2 and <= 3 && z is >= 0 and <= 1 && y >= -20)) world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        locator.Positions[Root.Value] = new(.25, 0, .25);
        var result = await Run(Root, "fill", "water", "4", "24");
        Assert.True(result.Ok, result.Text);
        Assert.True(water.Calls.Select(c => c.Box.Y).Distinct().Count() >= 3);
        Assert.True(water.Calls.Zip(water.Calls.Skip(1)).All(p => p.First.Box.Y <= p.Second.Box.Y));
        Assert.All(water.Calls, c => Assert.InRange(c.Box.SizeY, 1, 8));
        Assert.Single(water.Begins); Assert.Equal(1, water.Commits);
    }

    [Fact]
    public async Task A_partial_slab_refusal_counts_the_columns_Kiln_processed()
    {
        await TallBox(Root);
        water.Answer = (_, _, _) => new(false, "protected zone", 1, 0, 1, 3);
        var result = await Run(Root, "set", "water");
        Assert.False(result.Ok);
        Assert.Contains("went into 1 column", result.Text);
        Assert.Equal(1, water.Commits);
    }

    [Fact]
    public async Task A_cheap_solid_slab_read_skips_the_pour_but_keeps_the_full_area_count()
    {
        for (int x = 0; x < 4; x++)
        for (int z = 0; z < 3; z++)
        for (int y = 0; y < 8; y++) world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        await TallBox(Root);
        var result = await Run(Root, "set", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(Rows(8, 8).Concat(Rows(16, 8)), water.Calls.Select(c => c.Box));
        Assert.Equal(12, result.Data!.GetInt("columns"));
        water.Calls.Clear();
        await Select(Root, "0,0,0", "3,7,2");
        Assert.Contains("already full of water or solid", (await Run(Root, "set", "water")).Text);
        Assert.Empty(water.Calls);
    }

    // ---- drain-order: //drain empties water from the top down ----

    /// <summary>A 4 × 24 × 3 box (12 columns, 24 cells tall): three slabs of 8 cells at 0.5 m cells.</summary>
    private Task TallBox(EntityId who) => Select(who, "0,0,0", "3,23,2");

    private static IEnumerable<CellBox> Rows(int lo, int height, int x = 0, int width = 4) =>
        Enumerable.Range(0, 3).Select(z => new CellBox(x, lo, z, width, height, 1));

    [Fact]
    public async Task Drain_clears_slab_by_slab_from_the_highest_to_the_lowest()
    {
        await TallBox(Root);
        var r = await Run(Root, "drain");
        Assert.True(r.Ok, r.Text);
        Assert.All(water.Calls, c => Assert.Equal("clear", c.Kind));
        Assert.Equal(Rows(16, 8).Concat(Rows(8, 8)).Concat(Rows(0, 8)), water.Calls.Select(c => c.Box));
        // every column once per slab, and the slabs never go back up
        foreach (var slab in water.Calls.GroupBy(c => c.Box.Y))
            Assert.Equal(12, slab.SelectMany(c => Enumerable.Range(c.Box.X, c.Box.SizeX).Select(x => (x, c.Box.Z))).Distinct().Count());
        Assert.True(water.Calls.Zip(water.Calls.Skip(1)).All(p => p.First.Box.Y >= p.Second.Box.Y));
    }

    [Fact]
    public async Task A_lake_that_flowed_back_behind_the_drain_is_told()
    {
        // Lab, 12-22: 234,714 of 543,870 cells were still in a lake 200 m wide, and the answer didn't say so.
        await Select(Root, "0,0,0", "79,7,49"); // 4,000 columns
        int reads = 0;
        water.Amount = b => { reads++; return b.X < 40 ? 4 : 0; };
        var r = await Run(Root, "drain");
        Assert.True(r.Ok, r.Text);
        var still = System.Text.RegularExpressions.Regex.Match(r.Text, "There's still about ([0-9,]+) cells of water here");
        Assert.True(still.Success, r.Text);
        Assert.InRange(int.Parse(still.Groups[1].Value.Replace(",", "")), 7_900, 8_100);
        Assert.Equal(DrainPlan.Samples, reads);

        // A puddle isn't worth a word, nor is a column that can't be read.
        water.Amount = _ => .1;
        Assert.DoesNotContain("still", (await Run(Root, "drain")).Text);
        water.Amount = _ => null;
        Assert.DoesNotContain("still", (await Run(Root, "drain")).Text);
    }

    /// <summary>Water <paramref name="deep"/> cells deep in every column; what flows back behind each sweep is this part of what the
    /// sweep took.</summary>
    private void Flowing(int columns, double deep, double back)
    {
        double now = deep;
        int cleared = 0;
        water.Wet = _ => now > 0;
        water.Amount = _ => now;
        water.Answer = (_, box, _) =>
        {
            int n = box.SizeX * box.SizeZ;
            double took = now * n;
            if ((cleared += n) >= columns) { cleared = 0; now = now * back < .01 ? 0 : now * back; }
            return new WaterCall(true, "", 0, took, n, 0);
        };
    }

    [Fact]
    public async Task A_pool_is_drained_until_it_is_empty_in_one_undo_step()
    {
        // Lab, 12-22: a tenth of a pool 30 m wide was still there, and the player had to drain it again.
        await Select(Root, "0,0,0", "59,6,59");
        Flowing(3_600, 4, .15);
        var r = await Run(Root, "drain");
        Assert.True(r.Ok, r.Text);
        Assert.DoesNotContain("still", r.Text);
        Assert.InRange(water.Calls.Sum(c => c.Box.SizeX * c.Box.SizeZ), 3 * 3_600, 5 * 3_600);
        Assert.Contains("from 3,600 columns", r.Text);
        Assert.InRange(r.CellsChanged, 4 * 3_600 * 1.15, 4 * 3_600 * 1.2); // all of what it took
        Assert.Single(water.Begins);
        Assert.Equal(1, water.Commits);
    }

    [Theory]
    [InlineData("59,6,59", 3_600, .9)]     // the sea: as much comes in as goes
    [InlineData("149,6,149", 22_500, .3)]  // a wide lake: once more would take as long again
    public async Task Water_that_keeps_coming_or_is_wide_is_drained_once_and_told(string to, int columns, double back)
    {
        await Select(Root, "0,0,0", to);
        Flowing(columns, 4, back);
        var r = await Run(Root, "drain");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(columns, water.Calls.Sum(c => c.Box.SizeX * c.Box.SizeZ));
        Assert.Contains("There's still about", r.Text);
    }

    [Fact]
    public async Task A_pool_in_a_wide_area_is_drained_until_it_is_empty_too()
    {
        await Select(Root, "0,0,0", "149,6,149"); // 22,500 columns, 3,600 of them the pool
        double now = 4;
        int cleared = 0;
        water.Wet = b => b.X < 60 && b.Z < 60 && now > 0;
        water.Amount = b => water.Wet(b) == true ? now : 0;
        water.Answer = (_, box, _) =>
        {
            int n = box.Z < 60 ? Math.Clamp(60 - box.X, 0, box.SizeX) : 0;
            double took = now * n;
            if ((cleared += n) >= 3_600) (cleared, now) = (0, now * .15);
            return new WaterCall(true, "", 0, took, box.SizeX, 0);
        };
        var r = await Run(Root, "drain");
        Assert.True(r.Ok, r.Text);
        Assert.DoesNotContain("still", r.Text);
        Assert.Equal(22_500 + 2 * 3_600, water.Calls.Sum(c => c.Box.SizeX * c.Box.SizeZ));
        Assert.Equal(1, water.Commits);
    }

    [Fact]
    public async Task A_column_that_can_not_be_read_for_a_moment_is_drained_again_too()
    {
        await Select(Root, "0,0,0", "59,6,59");
        Flowing(3_600, 4, .15);
        var wet = water.Wet!;
        bool asked = false;
        water.Wet = b =>
        {
            if (asked) return wet(b);
            asked = true;
            return null;
        };
        Assert.True((await Run(Root, "drain")).Ok);
        Assert.Equal(3 * 3_600, water.Calls.Sum(c => c.Box.SizeX * c.Box.SizeZ));
    }

    [Fact]
    public async Task Water_that_ran_off_by_itself_is_not_told_as_still_there()
    {
        await Select(Root, "0,0,0", "59,6,59");
        int reads = 0;
        water.Amount = _ => reads++ < DrainPlan.Samples ? 1 : 0;
        water.Wet = _ => false;
        var r = await Run(Root, "drain");
        Assert.True(r.Ok, r.Text);
        Assert.DoesNotContain("still", r.Text);
        Assert.Equal(3_600, water.Calls.Sum(c => c.Box.SizeX * c.Box.SizeZ));
    }

    [Fact]
    public async Task Only_the_columns_that_still_hold_water_are_drained_again()
    {
        await Select(Root, "0,0,0", "59,6,59");
        int swept = 0;
        water.Wet = b => b.X < 10 && swept < 4_200;
        water.Amount = b => water.Wet(b) == true ? 1 : 0;
        water.Answer = (_, box, _) => { int n = box.SizeX * box.SizeZ; swept += n; return new WaterCall(true, "", 0, n, n, 0); };
        Assert.True((await Run(Root, "drain")).Ok);
        Assert.Equal(3_600 + 600, swept);
        Assert.All(water.Calls.Skip(water.Calls.Count - 60), c => Assert.InRange(c.Box.X + c.Box.SizeX, 1, 10));
    }

    [Fact]
    public async Task A_stop_while_it_drains_again_keeps_what_it_took_as_one_step()
    {
        await Select(Root, "0,0,0", "59,6,59");
        Flowing(3_600, 4, .3);
        var answer = water.Answer!;
        int taken = 0;
        water.Answer = (kind, box, n) => { if ((taken += box.SizeX) > 3_600) Pipe().Cancel(Root, 0); return answer(kind, box, n); };
        var r = await Run(Root, "drain");
        Assert.False(r.Ok);
        Assert.StartsWith("Stopped after 3,600 of 3,600 columns: drained about 14,", r.Text);
        Assert.InRange(taken, 3_601, 3_700);
        Assert.Equal(1, water.Commits);
    }

    [Fact]
    public async Task What_is_left_is_measured_over_uneven_rows_too()
    {
        CellBox[] rows = [new(0, 0, 0, 7, 4, 1), new(3, 0, 1, 1, 9, 1), new(-5, 2, 2, 900, 3, 1), new(0, 0, 3, 40, 1, 5)];
        var plan = DrainPlan.Of(rows, .5, true, 64);
        var seen = new HashSet<CellBox>();
        int ticks = 0;
        var spread = plan.Spread();
        double? left = await plan.Left(spread, b => { Assert.True(seen.Add(b)); return 2; }, () => { ticks++; return Task.CompletedTask; }, default);
        Assert.Equal(2 * (7 + 1 + 900 + 200), left!.Value, 6);
        Assert.All(seen, b => Assert.Contains(rows, r => b.Y == r.Y && b.SizeY == r.SizeY && b.X >= r.X && b.X < r.X + r.SizeX && b.Z >= r.Z && b.Z < r.Z + r.SizeZ));
        bool first = true;
        Assert.NotNull(await plan.Left(spread, _ => { bool failed = first; first = false; return failed ? null : 2; }, () => { ticks++; return Task.CompletedTask; }, default));
        Assert.Null(await plan.Left(spread, _ => null, () => { ticks++; return Task.CompletedTask; }, default));
        Assert.InRange(ticks, 2, 20);
    }

    /// <summary>A lake is deeper in the middle than at its edges, and fills up again from one side.</summary>
    [Theory]
    [InlineData(400, 400)]
    [InlineData(400, 200)]
    [InlineData(200, 400)]
    [InlineData(1200, 800)]
    [InlineData(137, 211)]
    [InlineData(20, 20)]
    [InlineData(3000, 1)]
    [InlineData(1, 3000)]
    [InlineData(400, 400, true)] // an outline is listed column by column
    [InlineData(200, 400, true)]
    [InlineData(20, 20, true)]
    public async Task What_is_left_of_a_lake_is_measured_all_over_it(int width, int depth, bool columns = false)
    {
        CellBox box = new(-7, 5, 11, width, 6, depth);
        var plan = DrainPlan.Of(columns ? [.. Enumerable.Range(0, width * depth).Select(i => new CellBox(-7 + i % width, 5, 11 + i / width, 1, 6, 1))] : [box], .5, true, 5000);
        Func<double, double, double>[] lakes =
        [
            (x, _) => x, (_, z) => z, (x, _) => 1 - x, (_, z) => 1 - z,
            (x, z) => Math.Max(0, 1 - 2 * Math.Sqrt((x - .5) * (x - .5) + (z - .5) * (z - .5))),
        ];
        var spread = plan.Spread();
        Assert.Equal(Math.Min(DrainPlan.Samples, width * depth), spread.Columns.Count);
        if (width * depth <= DrainPlan.Samples) Assert.Equal(spread.Columns.Count, spread.Columns.Distinct().Count());
        foreach (var lake in lakes)
        {
            double Water(int x, int z) => 6 * lake((x + .5) / width, (z + .5) / depth);
            double all = 0;
            for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++) all += Water(x, z);
            var left = await plan.Left(spread, b => Water(b.X + 7, b.Z - 11), () => Task.CompletedTask, default);
            Assert.InRange(left!.Value / all, .985, 1.015);
        }
    }

    [Fact]
    public async Task A_slab_drain_reports_distinct_columns_and_all_the_water_in_one_undo_entry()
    {
        await TallBox(Root);
        var r = await Run(Root, "drain");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Drain: 12 columns", Assert.Single(water.Begins).Label);
        Assert.Equal(1, water.Commits);
        Assert.Equal(77, r.JournalId);
        Assert.Contains("Drained about 72 cells of water from 12 columns", r.Text); // 9 calls × 4 columns × 2 cells
        Assert.Equal(12, r.Data!.GetInt("columns"));
        Assert.Equal(72, r.CellsChanged);
    }

    [Fact]
    public async Task Slabs_above_the_water_are_read_and_skipped()
    {
        water.Wet = b => b.Y < 10; // water up to y 10: the top slab is dry everywhere
        await TallBox(Root);
        var r = await Run(Root, "drain");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(Rows(8, 8).Concat(Rows(0, 8)), water.Calls.Select(c => c.Box));
        Assert.Equal(24, water.Reads.Count); // per column: the dry top slab, then the wet one; never below that
        Assert.All(water.Reads, b => { Assert.Equal(1, b.SizeX); Assert.Equal(1, b.SizeZ); Assert.Equal(8, b.SizeY); });
        Assert.Contains("from 12 columns", r.Text);
    }

    [Fact]
    public async Task Dry_columns_are_left_out_of_every_slab_but_still_counted()
    {
        water.Wet = b => b.X >= 2 && b.Y < 10;
        await TallBox(Root);
        var r = await Run(Root, "drain");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(Rows(8, 8, 2, 2).Concat(Rows(0, 8, 2, 2)), water.Calls.Select(c => c.Box));
        Assert.Equal(2 * 3 * 3 + 6 * 2, water.Reads.Count);
        Assert.Contains("Drained about 24 cells of water from 12 columns", r.Text);
    }

    [Fact]
    public async Task A_failed_read_counts_as_water_so_nothing_is_skipped()
    {
        water.Wet = _ => null;
        await TallBox(Root);
        Assert.True((await Run(Root, "drain")).Ok);
        Assert.Equal(9, water.Calls.Count);
        // the first unknown read stops the column's search; the first one is asked again a tick later (drain-order review:
        // Kiln answers nothing when the step's read budget is spent), and once that fails too the rest count as water at once
        Assert.Equal(13, water.Reads.Count);
    }

    [Fact]
    public async Task No_water_anywhere_is_said_and_no_edit_starts()
    {
        water.Wet = _ => false;
        await TallBox(Root);
        var r = await Run(Root, "drain");
        Assert.Equal(RefusalCode.Nothing, r.Code);
        Assert.Equal("There was no water to drain there.", r.Text);
        Assert.Empty(water.Calls);
        Assert.Empty(water.Begins);
    }

    [Fact]
    public async Task The_round_area_drains_in_slabs_too()
    {
        locator.Positions[Root.Value] = new WorldPosition(0.25, 0.0, 0.25);
        var r = await Run(Root, "drain", "6");
        Assert.True(r.Ok, r.Text);
        // radius 6: 13 cells tall from y -6, so a slab of 8 (y -1 to 7) and one of 5 (y -6 to -1)
        var disc = WaterSpans.Disc(new CellPos(0, 0, 0), 6);
        var expected = disc.Select(d => d with { Y = -1, SizeY = 8 }).Concat(disc.Select(d => d with { Y = -6, SizeY = 5 }));
        Assert.Equal(expected, Merged(water.Calls.Select(c => c.Box))); // rows cut where a tick ends join up again
        int columns = WaterSpans.Columns(disc);
        Assert.Equal($"Drain: {columns} columns", water.Begins[0].Label);
        Assert.Contains($"from {columns} columns", r.Text);
    }

    [Fact]
    public async Task Cancel_stops_a_slab_drain_between_calls_and_names_the_entry_for_the_columns_touched()
    {
        water.Wet = _ => true; // reads answer, so no retry tick: the gate holds the first clear call, not the scan
        var gate = water.Gate = new TaskCompletionSource();
        await TallBox(Root);
        var running = Run(Root, "drain");
        Assert.False(running.IsCompleted);
        Assert.True(Pipe().Cancel(Root, 0));
        gate.SetResult();
        var r = await running;
        Assert.False(r.Ok);
        Assert.StartsWith("Stopped after 4 of 12 columns: drained about 8 cells of water from 4 columns", r.Text);
        Assert.Single(water.Calls);
        Assert.Equal(1, water.Commits);
        world.HistoryList.Add(new HistoryEntry(77, "Drain: 12 columns", 8, DateTimeOffset.UnixEpoch));
        Assert.Equal("Drain: 4 columns", (await Run(Root, "history")).Data!.Get("undo.0.label"));
    }

    [Fact]
    public async Task A_refusal_partway_stops_every_slab_and_keeps_what_was_drained()
    {
        water.Answer = (kind, box, n) => n == 4
            ? new WaterCall(false, "the actor may not edit that base", 0, 2.25, 1, 3)
            : new WaterCall(true, "", 0, 8, 4, 0);
        await TallBox(Root);
        var r = await Run(Root, "drain");
        Assert.Equal(RefusalCode.WorldRefused, r.Code);
        Assert.StartsWith("That reaches into a base you can't build in.", r.Text);
        Assert.Contains("Before that, drained about 26 cells of water from 12 columns", r.Text);
        Assert.Equal(4, water.Calls.Count); // the first call of the second slab, then nothing
        Assert.Equal(1, water.Commits);
    }

    [Fact]
    public async Task A_slab_drain_asks_Kiln_for_more_of_its_shorter_columns_per_tick()
    {
        await TallBox(Root);
        Assert.True((await Run(Root, "drain")).Ok);
        // the same work a tick as 64 full-height (24 cell) columns, in 8 cell slab columns
        int pace = (int)(64 * DrainPlan.CallCost(24, 0.5, true) / DrainPlan.CallCost(8, 0.5, true));
        Assert.True(pace > 64);
        Assert.Equal(pace, water.Begins[0].ColumnsPerStep);
        // an area no taller than a slab drains as before: the tier's pace, one call per row, no reads
        water.Begins.Clear(); water.Calls.Clear(); water.Reads.Clear();
        await Select(Root, "0,0,0", "3,7,2");
        Assert.True((await Run(Root, "drain")).Ok);
        Assert.Equal(64, water.Begins[0].ColumnsPerStep);
        Assert.Equal(Rows(0, 8), water.Calls.Select(c => c.Box));
        Assert.Empty(water.Reads);
    }

    [Fact]
    public async Task A_slab_drain_clears_its_pace_each_tick_and_cuts_a_row_where_the_tick_ends()
    {
        // drain-order review: Kiln starts its own count of columns per step again at every call, so a row wider than the pace
        // left a part-filled tick at its end (up to half the pace lost) and narrow rows ran past it; the drain now cuts the
        // calls to what is left of the tick and waits itself.
        perms.Grant(Ada, ShaperNodes.WaterDrain);
        settings.Builder.WaterColumnsPerStep = 3;
        water.Wet = _ => true;
        await Select(Ada, "0,0,0", "9,23,1"); // rows of 10, two rows, three slabs
        var r = await Run(Ada, "drain");
        Assert.True(r.Ok, r.Text);
        int pace = water.Begins[0].ColumnsPerStep;
        Assert.Equal((int)(3 * DrainPlan.CallCost(24, 0.5, true) / DrainPlan.CallCost(8, 0.5, true)), pace);
        Assert.All(water.Calls, c => Assert.True(c.Box.SizeX * c.Box.SizeZ <= pace, $"{c.Box} is wider than the pace {pace}"));
        int Done(int calls) => water.Calls.Take(calls).Sum(c => c.Box.SizeX * c.Box.SizeZ);
        var marks = tickMarks.Where(m => m > 0).Select(Done).Append(Done(water.Calls.Count)).ToList();
        var perTick = marks.Zip(marks.Skip(1), (a, b) => b - a).Prepend(marks[0]).Where(n => n > 0).ToList();
        Assert.Equal(60, perTick.Sum());
        Assert.All(perTick.SkipLast(1), n => Assert.Equal(pace, n));
        foreach (var slab in water.Calls.GroupBy(c => c.Box.Y))
            Assert.Equal(20, slab.Sum(c => c.Box.SizeX * c.Box.SizeZ));
        Assert.True(water.Calls.Zip(water.Calls.Skip(1)).All(p => p.First.Box.Y >= p.Second.Box.Y));
        Assert.Contains("from 20 columns", r.Text);
    }

    [Fact]
    public async Task Fill_uses_bottom_up_slabs_without_the_drains_water_search()
    {
        await TallBox(Root);
        Assert.True((await Run(Root, "set", "water")).Ok);
        Assert.Equal(Rows(0, 8).Concat(Rows(8, 8)).Concat(Rows(16, 8)), water.Calls.Select(c => c.Box));
        Assert.Empty(water.Reads);
        Assert.Equal(DrainPlan.Of(Rows(0, 24).ToArray(), .5, true, 64).Pace, water.Begins[0].ColumnsPerStep);
    }
}
