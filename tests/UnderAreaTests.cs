using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>An area marked on top of flat ground holds none of it (corner clicks give the empty cell above the surface), so
/// Replace has nothing to change there. It says why, and how to lower the area.</summary>
public sealed class UnderAreaTests
{
    private const byte Goo = 16, Other = 5;
    private static readonly EntityId Ada = new(3);
    private readonly FakeWorld world = new();
    private readonly FakeLocator locator = new();
    private readonly OperationRegistry registry = new();
    private readonly RequestPipeline pipe;

    public UnderAreaTests()
    {
        KilnShaper.Adapters.CoreSelection.Register();
        var settings = new ShaperServerSettings();
        var services = new ShaperServices(world, new FakeGuard(), locator, () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var perms = new FakePermissions();
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        perms.Grant(Ada, ShaperNodes.Use);
    }

    // Flat ground of one material from y = top down, under x and z 0..size-1.
    private void Ground(byte material, int top = -1, int depth = 3, int size = 8)
    {
        for (int x = 0; x < size; x++)
        for (int z = 0; z < size; z++)
        for (int y = top; y > top - depth; y--)
            world.Cells[new CellPos(x, y, z)] = new Voxel((ushort)(material | 255 << 8));
    }

    private OperationOutcome Run(string op, bool typed, RequestFlags flags = RequestFlags.None, params (string, object)[] args)
    {
        var a = new ShaperArgs();
        foreach (var (k, v) in args) a.Set(k, v.ToString()!);
        return pipe.Submit(new ShaperCaller(Ada, "p", 0, typed), new ShaperRequest(1, op, null, a, flags)).GetAwaiter().GetResult();
    }

    private void Mark(CellPos a, CellPos b)
    {
        Assert.True(Run("pos1", false, args: ("pos", $"{a.X},{a.Y},{a.Z}")).Ok);
        Assert.True(Run("pos2", false, args: ("pos", $"{b.X},{b.Y},{b.Z}")).Ok);
    }

    private OperationOutcome Replace(bool typed = false, RequestFlags flags = RequestFlags.None, byte from = Goo) =>
        Run("replace", typed, flags, ("from", from), ("material", Other));

    [Theory]
    [InlineData(RequestFlags.None)]
    [InlineData(RequestFlags.Preview)]
    public void An_area_on_top_of_the_goo_says_the_goo_is_under_it(RequestFlags flags)
    {
        Ground(Goo);
        Mark(new(0, 0, 0), new(7, 15, 7));
        var r = Replace(flags: flags);
        Assert.False(r.Ok);
        Assert.Contains("would change nothing", r.Text);
        Assert.Contains("right under the area", r.Text);
        Assert.Contains("Hold Q and turn the wheel down", r.Text);
        // what the client needs to name the player's own keys, and only that sentence of the answer
        Assert.Contains(r.Data!.Get(ShaperProtocol.UnderHowKey)!, r.Text);
        world.AssertUntouched();
    }

    [Fact]
    public void A_typed_command_names_the_shift_that_gets_it()
    {
        Ground(Goo, top: -2);
        Mark(new(0, 0, 0), new(7, 3, 7));
        var r = Replace(typed: true);
        Assert.Contains("//shift 2 down", r.Text);
        Assert.DoesNotContain("wheel", r.Text);
        Assert.Null(r.Data?.Get(ShaperProtocol.UnderHowKey));
    }

    [Theory]
    [InlineData(-5)] // five cells down: too far to say it is right under the area
    [InlineData(-8)]
    public void Far_under_the_area_says_only_that_nothing_would_change(int top)
    {
        Ground(Goo, top);
        Mark(new(0, 0, 0), new(7, 3, 7));
        Assert.DoesNotContain("under", Replace().Text);
    }

    [Fact]
    public void Another_material_under_the_area_says_nothing_of_it()
    {
        Ground(34);
        Mark(new(0, 0, 0), new(7, 3, 7));
        Assert.DoesNotContain("under", Replace().Text);
    }

    [Fact]
    public void Replace_that_finds_something_does_not_look_underneath()
    {
        Ground(Goo, top: 0, depth: 4);
        Mark(new(0, 0, 0), new(7, 3, 7));
        var r = Replace(flags: RequestFlags.Preview);
        Assert.True(r.Ok, r.Text);
        Assert.DoesNotContain(world.Reads, b => b.Y < -1); // the area and its border of one, nothing further down
    }

    [Fact]
    public void Only_the_areas_own_columns_count()
    {
        // a ball: goo only under a corner of its box, which the ball has no column in
        for (int y = -1; y > -4; y--) world.Cells[new CellPos(0, y, 0)] = new Voxel(Goo | 255 << 8);
        Assert.True(Run("sel", false, args: ("#0", "sphere")).Ok);
        Mark(new(8, 8, 8), new(16, 8, 8));
        Assert.DoesNotContain("under", Replace().Text);
    }

    [Fact]
    public void A_huge_area_is_looked_at_in_samples()
    {
        for (int x = 0; x < 800; x++)
        for (int z = 0; z < 40; z++) world.Cells[new CellPos(x, -1, z)] = new Voxel(Goo | 255 << 8);
        Mark(new(0, 0, 0), new(799, 0, 399));
        var r = Replace(flags: RequestFlags.Preview);
        Assert.Contains("right under the area", r.Text);
        long under = world.Reads.Where(b => b.SizeX == 1 && b.SizeZ == 1).Sum(b => b.Count); // the columns looked at underneath
        Assert.InRange(under, 1, UnderArea.MostCells);
    }
}
