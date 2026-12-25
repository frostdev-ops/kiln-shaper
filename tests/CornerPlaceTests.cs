using Kiln;
using KilnShaper.Adapters;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>A typed corner or point takes a place in the same words as <c>//paste</c>: cells as numbers or <c>at=</c>, metres as
/// <c>x= y= z=</c>. One that can't be read is refused; the player's own spot is only for a command without a place.</summary>
public sealed class CornerPlaceTests
{
    private static readonly EntityId Root = new(5);
    private static readonly CellPos Stands = new(400, 20, 600);
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public CornerPlaceTests()
    {
        var perms = new FakePermissions();
        perms.Grant(Root, ShaperNodes.Admin);
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var where = new FakeLocator();
        where.Positions[Root.Value] = new(200.1, 10.1, 300.1);
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), where, () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        CoreSelection.Register();
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
    }

    private Task<OperationOutcome> Type(string line)
    {
        var words = line.Split(' ');
        var p = ShaperCommandLine.Parse(words[1..], words[0], false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Root, "root", FromCommand: true), new ShaperRequest(nextId++, p.Op, null, p.Args, p.Flags));
    }

    private PlayerShaperState State => pipe.StateOf(Root);

    [Theory]
    [InlineData("pos1 10 -2 30")]
    [InlineData("pos1 10,-2,30")]
    [InlineData("pos1 at=10,-2,30")]
    [InlineData("pos1 pos=10,-2,30")]
    [InlineData("pos1 x=5 y=-1 z=15")]
    [InlineData("pos1 x=5.49 y=-0.51 z=15.2")]
    public async Task ACornerTakesCellsAndMetres(string line)
    {
        Assert.True((await Type(line)).Ok);
        Assert.Equal(new CellPos(10, -2, 30), State.Pos1);
    }

    [Fact]
    public async Task TheSecondCornerAndBothTogetherTakeMetres()
    {
        await Type("pos1 x=5 y=1 z=15");
        var said = await Type("pos2 x=7.2 y=3.4 z=16");
        Assert.True(said.Ok, said.Text);
        Assert.Equal(new CellPos(14, 6, 32), State.Pos2);
        Assert.Equal(new CellBox(10, 2, 30, 5, 5, 3), State.Selection!.Bounds);
    }

    [Fact]
    public async Task WithoutAPlaceItIsWhereThePlayerStands()
    {
        Assert.True((await Type("pos1")).Ok);
        Assert.Equal(Stands, State.Pos1);
    }

    [Theory]
    [InlineData("pos1 x=5 z=15")]
    [InlineData("pos1 y=3")]
    [InlineData("pos2 x=5 y=here z=15")]
    [InlineData("pos1 x=5 y=1 z=1e300")]
    [InlineData("pos1 at=5,1")]
    [InlineData("pos1 5.5 1 2")]
    [InlineData("polygon x=5 z=15")]
    [InlineData("polygon add x=5 z=15")]
    [InlineData("curve add x=5 z=15")]
    [InlineData("curve x=5 z=15")]
    public async Task APlaceThatCannotBeReadIsRefusedAndMarksNothing(string line)
    {
        var said = await Type(line);
        Assert.False(said.Ok);
        Assert.Equal(RefusalCode.BadArguments, said.Code);
        Assert.Contains("x= y= z=", said.Text, StringComparison.Ordinal);
        Assert.Null(State.Pos1);
        Assert.Null(State.Pos2);
        Assert.Null(State.Selection);
    }

    [Theory]
    [InlineData("polygon x=5 y=-1 z=15")]
    [InlineData("polygon add x=5 y=-1 z=15")]
    [InlineData("polygon at=10,-2,30")]
    [InlineData("curve add x=5 y=-1 z=15")]
    [InlineData("curve add at=10,-2,30")]
    [InlineData("curve x=5 y=-1 z=15")]
    [InlineData("curve at=10,-2,30 radius=2")]
    public async Task PointsOfAnOutlineAndACurveTakeThemToo(string line)
    {
        var said = await Type(line);
        Assert.True(said.Ok, said.Text);
        Assert.Contains("10, -2, 30", said.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("curve size=150 x=5 y=1 z=15")]
    [InlineData("curve size=150 at=10,2,30")]
    [InlineData("curve size=150 pos=10,2,30")]
    public async Task TheSizeGoesToThePointNearestThePlace(string line)
    {
        await Type("curve add 10 2 30");
        await Type("curve add 20 2 30");
        Assert.True((await Type(line)).Ok);
        Assert.Equal([150, 100], CurveSelections.Of(State.Selection)!.Points.Select(p => p.Size));
        Assert.False((await Type("curve size=150 x=5")).Ok);
    }

    [Fact]
    public async Task ACurvePointMovesToMetres()
    {
        await Type("curve add 10 2 30");
        await Type("curve add 20 2 30");
        Assert.True((await Type("curve move x=11 y=1 z=17")).Ok);
        var points = CurveSelections.Of(State.Selection)!.Points.Select(p => p.Cell.ToKiln());
        Assert.Contains(new CellPos(22, 2, 34), points);
    }
}
