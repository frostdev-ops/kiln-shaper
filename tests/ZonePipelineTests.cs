using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>KILN-1: a protected zone stops Shaper's real operations before the first cell is written, and in their
/// previews.</summary>
public sealed class ZonePipelineTests
{
    private static readonly EntityId Ada = new(3), Root = new(5);
    private readonly FakeWorld world = new() { ApplyEdits = true, DirectCells = true, OccupancyFromVoxel = true };
    private readonly FakeGuard guard = new();
    private readonly FakePermissions perms = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public ZonePipelineTests()
    {
        var services = new ShaperServices(world, guard, new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        CoreSelection.Register();
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies(), null,
            async () => { world.Tick++; await Task.Yield(); });
        perms.Grant(Ada, ShaperNodes.Use);
        perms.Grant(Root, ShaperNodes.Admin);
        for (int x = 0; x < 8; x++)
        for (int y = 0; y < 4; y++)
        for (int z = 0; z < 8; z++)
            world.Cells[new CellPos(x, y, z)] = Voxel.Of(5, 255);
    }

    private Task<OperationOutcome> Send(EntityId who, string op, RequestFlags flags, bool typed, params string[] words)
    {
        var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(who, "p") { FromCommand = typed },
            new ShaperRequest(nextId++, parsed.Op, null, parsed.Args, flags | parsed.Flags, 3));
    }

    private void Select(EntityId who) => pipe.StateOf(who).SetSelection(new CuboidSelection(new CellBox(0, 0, 0, 8, 4, 8)));

    [Theory]
    [InlineData("set", "pattern=9")]
    [InlineData("excavate")]
    [InlineData("raise", "2")]
    [InlineData("cut")]
    [InlineData("move", "4", "east")]
    [InlineData("stack", "1", "east")]
    [InlineData("paste", "at=6,0,0")]
    [InlineData("brush", "kind=add", "size=2", "material=9", "at=7,2,2")]
    public async Task A_zone_the_edit_only_partly_reaches_refuses_all_of_it_and_its_preview(string op, params string[] words)
    {
        Select(Ada);
        Assert.True((await Send(Ada, "copy", RequestFlags.None, false)).Ok);
        guard.Zones.Add(("The zone \"Spawn\"", new CellBox(7, 0, 0, 20, 20, 20)));
        foreach (var flags in new[] { RequestFlags.Preview, RequestFlags.None })
        {
            var r = await Send(Ada, op, flags, false, words);
            Assert.Equal((RefusalCode.Protected, "The zone \"Spawn\" is protected: move the selection."), (r.Code, r.Text));
        }
        Assert.Empty(world.Written);
        Assert.Empty(world.Groups);
        Assert.Empty(world.Jobs);
        guard.Zones.Clear();
        Assert.NotEqual(RefusalCode.Protected, (await Send(Ada, op, RequestFlags.None, false, words)).Code);
    }

    [Fact]
    public async Task An_admin_gets_past_a_zone_only_with_protected_objects_included()
    {
        Select(Root);
        guard.Zones.Add(("This area", new CellBox(0, 0, 0, 20, 20, 20)));
        Assert.Contains("add -p to the command", (await Send(Root, "set", RequestFlags.None, true, "pattern=9")).Text);
        Assert.StartsWith("This area is protected. To change it, tick", (await Send(Root, "set", RequestFlags.None, false, "pattern=9")).Text);
        Assert.Empty(world.Written);
        Assert.True((await Send(Root, "set", RequestFlags.IncludeProtected, false, "pattern=9")).Ok);
        Assert.False(world.Groups[^1].Options.Flags.HasFlag(BuildFlags.RespectZones));
        // Kiln is asked to check the zones for everything else, whatever this check said.
        guard.Zones.Clear();
        Assert.True((await Send(Root, "set", RequestFlags.None, false, "pattern=8")).Ok);
        Assert.True(world.Groups[^1].Options.Flags.HasFlag(BuildFlags.RespectZones));
    }

    [Fact]
    public async Task Setting_up_a_zone_or_an_altar_and_reading_are_not_building()
    {
        guard.Zones.Add(("This area", new CellBox(-100, -100, -100, 200, 200, 200)));
        // The zone and altar operations change rules, not cells: whoever may set up zones need not be allowed to build in them.
        registry.Register(new TestOp("zoneish", OperationTraits.Edits) { FootprintOf = _ => new OperationFootprint(new CellBox(0, 0, 0, 4, 4, 4), 0) });
        Select(Root);
        Assert.True((await Send(Root, "zoneish", RequestFlags.None, false)).Ok);
        Select(Ada);
        Assert.True((await Send(Ada, "copy", RequestFlags.None, false)).Ok);
    }
}
