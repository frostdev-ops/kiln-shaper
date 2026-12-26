using System.Numerics;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;
using CoreCurve = KilnShaper.Core.Selections.Curve;
using CoreCurvePoint = KilnShaper.Core.Selections.CurvePoint;
using CoreCurveSection = KilnShaper.Core.Selections.CurveSection;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Tests;

/// <summary>Invisible walls that hold water, by the game's own rule for the cells a wall keeps water out of, and what Shaper does at a
/// server start so that the water beside slanted ones stays.</summary>
public sealed class WaterWallTests
{
    public WaterWallTests() => CoreSelection.Register();

    // ---------------------------------------------------------------- the seams of a row

    /// <summary>The cells a wall keeps water out of (server 27054986). Along the world's axes: its box, each side at the nearest line
    /// of cells. Else each cell of that box by itself, by nine points in it: the wall has to hold most of them.</summary>
    private static void Block(HashSet<(int X, int Y, int Z)> into, Vector3 half, WorldPosition at, Quaternion turn)
    {
        var reach = PiecePlacing.Extent(turn, half);
        static int Line(double v) => (int)Math.Round(v * 2, MidpointRounding.AwayFromZero);
        bool slanted = WaterWallStart.Slanted(turn);
        var back = Quaternion.Conjugate(turn);
        bool In(double x, double y, double z)
        {
            var p = Vector3.Abs(Vector3.Transform(new((float)(x - at.X), (float)(y - at.Y), (float)(z - at.Z)), back));
            return p.X <= half.X && p.Y <= half.Y && p.Z <= half.Z;
        }
        for (int x = Line(at.X - reach.X); x < Line(at.X + reach.X); x++)
            for (int y = Line(at.Y - reach.Y); y < Line(at.Y + reach.Y); y++)
                for (int z = Line(at.Z - reach.Z); z < Line(at.Z + reach.Z); z++)
                {
                    int n = 0;
                    for (int i = 0; slanted && i < 8; i++)
                        if (In(x * .5 + .125 + (i & 1) * .25, y * .5 + .125 + (i >> 1 & 1) * .25, z * .5 + .125 + (i >> 2) * .25)) n++;
                    if (n >= 4 && In(x * .5 + .25, y * .5 + .25, z * .5 + .25)) n++;
                    if (!slanted || n >= 5) into.Add((x, y, z));
                }
    }

    /// <summary>Rows of walls of any size round closed lines, straight and bent, on the level and climbing, each wall's turn and place a
    /// little off as after a restart: in no layer of cells does water get from the outside in.</summary>
    [Fact]
    public void A_row_that_holds_water_is_tight_by_the_games_own_rule_also_after_a_restart()
    {
        var random = new Random(27);
        int tried = 0, slanted = 0, stacked = 0;
        var open = new List<string>();
        for (int run = 0; run < 700; run++)
        {
            // round a middle, so that there is an inside: a square, a slanted square, a star, or anything between
            int count = random.Next(3, 9), climb = random.Next(2) == 0 ? 14 : 1;
            double from = random.Next(3) * Math.PI / 4;
            var cells = Enumerable.Range(0, count).Select(i =>
            {
                double angle = from + i * 2 * Math.PI / count, far = random.Next(2) == 0 ? 20 : random.Next(12, 28);
                return new CoreCurvePoint(new SCellPos((int)Math.Round(far * Math.Cos(angle)), random.Next(climb), (int)Math.Round(far * Math.Sin(angle))));
            }).ToArray();
            bool straight = random.Next(2) == 0;
            var area = CoreSelection.FromCurve(CoreCurve.Create(cells, CoreCurveSection.Flat, width: 2, height: 1, closed: true));
            int one = InvisiblePieces.Sides[random.Next(6)], other = InvisiblePieces.Sides[random.Next(1, 5)], quarter = other > one ? 1 : 0;
            var piece = InvisiblePieces.Of(one, other, water: true)!;
            var line = LineAlong.Of(area.ToWire(), .5, default, straight)!;
            var thing = LineAlong.Piece(piece, 0, false, false, quarter, .5);
            var places = LineAlong.Places(line, thing)!;
            var solid = new HashSet<(int X, int Y, int Z)>();
            double low = double.MinValue, high = double.MaxValue;
            foreach (var foot in places.GroupBy(p => (p.X, p.Z, p.Yaw)))
            {
                if (foot.Count() > 1) stacked++;
                low = Math.Max(low, foot.Min(p => p.Low) - thing.Below);
                high = Math.Min(high, foot.Max(p => p.Low) - thing.Below + 2 * thing.HalfHeight);
            }
            foreach (var p in places)
            {
                var (at, turn) = LineAlong.Stand(p, thing, .5, 0);
                float Off(double most) => (float)((random.NextDouble() * 2 - 1) * most);
                if (run % 2 == 1)
                    (at, turn) = (new(at.X + Off(.0005), at.Y + Off(.0005), at.Z + Off(.0005)),
                        Quaternion.Normalize(new(turn.X + Off(.0007), turn.Y + Off(.0007), turn.Z + Off(.0007), turn.W + Off(.0007))));
                if (WaterWallStart.Slanted(turn)) slanted++;
                Block(solid, piece.Half, at, turn);
            }
            // the layers in which there is a wall all round (a wall's top layer may be less than most of a cell)
            // the line runs through the middle of its cells, and what is clicked is their top
            int bottom = (int)Math.Ceiling((low + .25) * 2) + 1, top = (int)Math.Floor((high + .25) * 2) - 1;
            for (int y = bottom; y < top; y++)
            {
                tried++;
                if (!Tight(solid, y)) open.Add($"run {run}, layer {y} of {bottom} to {top}: {one} x {other}, {(straight ? "straight" : "bent")}, {string.Join(" ", cells.Select(c => c.Cell))}");
            }
        }
        Assert.True(open.Count == 0, $"{open.Count} of {tried} layers are open:\n{string.Join("\n", open.Take(12))}");
        Assert.True(tried > 1500 && slanted > 5000 && stacked > 300, $"{tried} layers, {slanted} slanted walls, {stacked} stacks");
    }

    /// <summary>A row of floors: no cell that lies wholly over them lets water through, the seams included.</summary>
    [Fact]
    public void A_row_of_floors_that_holds_water_has_no_hole_in_it()
    {
        var random = new Random(5);
        int looked = 0, slanted = 0;
        var open = new List<string>();
        for (int run = 0; run < 400; run++)
        {
            var cells = Enumerable.Range(0, random.Next(2, 6)).Select(i => new CoreCurvePoint(new SCellPos(i * random.Next(8, 22), 4, random.Next(-14, 14)))).ToArray();
            if (cells.Distinct().Count() < cells.Length) continue;
            bool straight = random.Next(2) == 0;
            var area = CoreSelection.FromCurve(CoreCurve.Create(cells, CoreCurveSection.Flat, width: 2, height: 1));
            int one = InvisiblePieces.Sides[random.Next(1, 6)], other = InvisiblePieces.Sides[random.Next(1, 5)], quarter = other > one ? 1 : 0;
            var piece = InvisiblePieces.Of(one, other, water: true)!;
            var thing = LineAlong.Piece(piece, 0, false, true, quarter, .5);
            var solid = new HashSet<(int X, int Y, int Z)>();
            var laid = new List<(WorldPosition At, Quaternion Back)>();
            foreach (var p in LineAlong.Places(LineAlong.Of(area.ToWire(), .5, default, straight)!, thing)!)
            {
                var (at, turn) = LineAlong.Stand(p, thing, .5, 0);
                if (WaterWallStart.Slanted(turn)) slanted++;
                laid.Add((at, Quaternion.Conjugate(turn)));
                Block(solid, piece.Half, at, turn);
            }
            bool Over(double x, double z) => laid.Any(f =>
            {
                var p = Vector3.Abs(Vector3.Transform(new((float)(x - f.At.X), 0, (float)(z - f.At.Z)), f.Back));
                return p.X <= piece.Half.X && p.Y <= piece.Half.Y;
            });
            int layer = (int)Math.Floor(laid[0].At.Y * 2);
            foreach (var (x, z) in solid.SelectMany(c => new[] { (c.X, c.Z), (c.X + 1, c.Z), (c.X, c.Z + 1) }).Distinct())
            {
                bool whole = true;
                for (int i = 0; whole && i < 16; i++) whole = Over(x * .5 + (i & 3) / 6.0, z * .5 + (i >> 2) / 6.0);
                if (!whole) continue;
                looked++;
                if (!solid.Contains((x, layer, z))) open.Add($"run {run}, cell {x} {z}: {one} x {other}, {(straight ? "straight" : "bent")}, {string.Join(" ", cells.Select(c => c.Cell))}");
            }
        }
        Assert.True(open.Count == 0, $"{open.Count} of {looked} cells are open:\n{string.Join("\n", open.Take(12))}");
        Assert.True(looked > 50_000 && slanted > 1000, $"{looked} cells, {slanted} slanted floors");
    }

    // The line goes round the middle of the world: does the water of the one layer get out from there?
    private static bool Tight(HashSet<(int X, int Y, int Z)> solid, int y)
    {
        var seen = new HashSet<(int X, int Z)> { (0, 0) };
        var next = new Stack<(int X, int Z)>(seen);
        while (next.TryPop(out var at))
        {
            if (Math.Max(Math.Abs(at.X), Math.Abs(at.Z)) > 60) return false;
            foreach (var to in new[] { (at.X + 1, at.Z), (at.X - 1, at.Z), (at.X, at.Z + 1), (at.X, at.Z - 1) })
                if (!solid.Contains((to.Item1, y, to.Item2)) && seen.Add(to)) next.Push(to);
        }
        return true;
    }

    [Fact]
    public void Along_the_worlds_axes_a_row_takes_no_more_walls_than_dry_ones()
    {
        var square = new SelectionWire(SelectionShape.PolygonPrism, new CellBox(0, 4, 0, 33, 1, 33), 1, [(0, 0), (32, 0), (32, 32), (0, 32)]);
        var askew = new SelectionWire(SelectionShape.PolygonPrism, new CellBox(0, 4, 0, 33, 1, 33), 1, [(16, 0), (32, 16), (16, 32), (0, 16)]);
        int Count(SelectionWire wire, bool water) =>
            LineAlong.Places(LineAlong.Of(wire, .5, default, false)!, LineAlong.Piece(InvisiblePieces.Of(4, 3, water)!, 0, false, false, 0, .5))!.Length;
        Assert.Equal(Count(square, false), Count(square, true));
        Assert.True(Count(askew, true) > Count(askew, false));
    }

    // ---------------------------------------------------------------- a server start

    private static readonly Quaternion askewTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4);

    private sealed class Host : IWaterWallHost
    {
        public readonly Dictionary<EntityId, WaterWall?> World = [];
        public readonly HashSet<EntityId> Unreadable = [], Passed = [];
        public readonly List<string> Did = [];
        public readonly List<TaskCompletionSource> Loads = [], Wakes = [];
        public bool Ready { get; set; } = true;
        public double CellSize => .5;
        public WorldPosition Origin => default;
        public int Asked;
        public IReadOnlyList<EntityId> Parts() { Asked++; return [.. World.Keys]; }
        public bool Look(EntityId entity, out WaterWall? wall) { wall = World[entity]; return !Unreadable.Contains(entity); }
        public bool Exists(EntityId entity) => World.ContainsKey(entity);
        public bool Steps = true; // the game's world runs
        public bool Looked(EntityId entity) => Steps;
        public void PassOver(WaterWall wall, bool passed)
        {
            Did.Add($"{(passed ? "wait" : "in")} {wall.Entity.Value}");
            if (passed) Passed.Add(wall.Entity); else Passed.Remove(wall.Entity);
        }
        public Task Load(WorldPosition at) => Wait("load", at, Loads);
        public Task Wake(WorldPosition at) => Wait("wake", at, Wakes);
        private Task Wait(string what, WorldPosition at, List<TaskCompletionSource> into)
        {
            Did.Add(FormattableString.Invariant($"{what} {at.X} {at.Y} {at.Z}"));
            into.Add(new());
            return into[^1].Task;
        }

        public EntityId Add(uint id, double x, double z, Quaternion turn, bool counted = false)
        {
            var entity = new EntityId(id);
            World[entity] = new(entity, InvisiblePieces.Of(4, 3, true)!, new(x, 11.5, z), turn, counted);
            return entity;
        }
    }

    // The game looks at the walls once when it has loaded and then with every step.
    private static void Ticks(WaterWallStart start, int n = 3)
    {
        for (int i = 0; i < n; i++) start.Tick();
    }

    private static (WaterWallStart Start, Host Host, List<string> Log, long[] Now) Server()
    {
        var host = new Host();
        var log = new List<string>();
        long[] now = [1000];
        return (new(host, () => now[0], log.Add), host, log, now);
    }

    [Fact]
    public void A_slanted_wall_waits_until_the_water_round_it_is_simulated_and_others_dont()
    {
        var (start, host, log, _) = Server();
        host.Steps = false;
        start.Tick();
        // in the middle of one square of 8 m; a straight one, one the game has taken in, one of the game's own
        host.Add(1, 4, 4, askewTurn);
        host.Add(2, 4, 4, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2 + .0008f));
        host.Add(3, 4, 4, askewTurn, counted: true);
        host.World[new(4)] = null;
        start.Tick();
        Assert.Equal(["wait 1"], host.Did);
        Ticks(start, 5);
        host.Steps = true; // it has loaded: that alone doesn't mean its world runs
        start.Tick();
        host.Steps = false;
        Ticks(start, 5);
        Assert.Equal(["wait 1"], host.Did);
        host.Steps = true;
        start.Tick();
        Assert.Equal(["wait 1", "load 4.25 11.5 4.25"], host.Did);
        start.Tick();
        Assert.Equal(2, host.Did.Count);
        host.Loads[0].SetResult();
        Assert.Equal(["wait 1", "load 4.25 11.5 4.25", "wake 4.25 11.5 4.25"], host.Did);
        Assert.Equal(1, start.Waiting);
        host.Wakes[0].SetResult();
        Assert.Equal("in 1", host.Did[^1]);
        Ticks(start);
        Assert.Equal((0, 4), (start.Waiting, host.Did.Count));
        Assert.Empty(host.Passed);
        Assert.Empty(log);
    }

    [Fact]
    public void Each_wall_goes_in_as_soon_as_all_its_own_water_is_simulated()
    {
        var (start, host, _, _) = Server();
        host.Add(1, 4, 4, askewTurn);
        host.Add(2, 8, 4, askewTurn); // over the line between two squares
        Ticks(start);
        Assert.Equal(["wait 1", "wait 2"], host.Did.Take(2));
        Assert.Equal(2, host.Loads.Count); // each square once
        host.Loads[0].SetResult();
        Assert.Empty(host.Wakes); // all the ground first: water that is simulated runs through a wall that waits
        host.Loads[1].SetResult();
        host.Wakes[0].SetResult();
        Assert.Equal([new EntityId(2)], host.Passed);
        host.Wakes[1].SetResult();
        Assert.Empty(host.Passed);
    }

    [Fact]
    public void No_wall_is_left_waiting_when_something_fails_or_Shaper_goes()
    {
        var (start, host, log, now) = Server();
        host.Add(1, 4, 4, askewTurn);
        Ticks(start);
        host.Loads[0].SetException(new BuildException("no ground"));
        Assert.Empty(host.Passed);
        Assert.Contains("no ground", Assert.Single(log));

        // one that is taken away while it waits doesn't hold up those that came with it
        var gone = host.Add(2, 4, 4, askewTurn);
        host.Add(3, 4, 4, askewTurn);
        start.Tick();
        host.World.Remove(gone);
        Ticks(start, 2);
        Assert.Equal(2, host.Loads.Count);
        start.Release();
        Assert.Empty(host.Passed);
        int did = host.Did.Count;
        host.Loads[1].SetResult(); // nothing more happens
        Assert.Equal(did, host.Did.Count);

        // the game's world never runs: they go in when the time is up
        (start, host, _, now) = Server();
        host.Steps = false;
        host.Add(1, 4, 4, askewTurn);
        Ticks(start, 9);
        Assert.Single(host.Passed);
        now[0] += WaterWallStart.WatchMs + 1;
        start.Tick();
        Assert.Empty(host.Passed);
    }

    [Fact]
    public void It_looks_only_for_two_minutes_after_a_world_is_there_and_anew_in_the_next()
    {
        var (start, host, _, now) = Server();
        host.Ready = false;
        start.Tick();
        now[0] += 10 * WaterWallStart.WatchMs;
        host.Ready = true;
        var wall = host.Add(1, 4, 4, askewTurn);
        host.Unreadable.Add(wall);
        start.Tick();
        Assert.Empty(host.Did);
        host.Unreadable.Clear();
        Ticks(start);
        Assert.Equal("wait 1", host.Did[0]);

        // the server stops with a wall still waiting: nothing is written into the world that is gone, and the next one is watched
        start.Reset();
        host.Did.Clear();
        host.Loads[0].SetResult();
        Assert.Empty(host.Did);
        host.Add(2, 4, 4, askewTurn);
        start.Tick();
        Assert.Equal(["wait 1", "wait 2"], host.Did);
        now[0] += WaterWallStart.WatchMs + 1;
        start.Tick();
        int asked = host.Asked;
        host.Add(3, 4, 4, askewTurn);
        start.Tick();
        Assert.Equal(asked, host.Asked);
    }

    /// <summary>The places asked for lie in the wall's own box, one in each square of cells it reaches into.</summary>
    [Fact]
    public void Every_square_of_water_a_wall_reaches_into_is_asked_for_once()
    {
        var (start, _, _, _) = Server();
        var random = new Random(3);
        for (int i = 0; i < 300; i++)
        {
            var piece = InvisiblePieces.All[random.Next(InvisiblePieces.All.Count)];
            var turn = Quaternion.CreateFromYawPitchRoll(random.NextSingle() * 6, i % 3 == 0 ? random.NextSingle() : 0, 0);
            var at = new WorldPosition(100 + random.NextDouble() * 50, 30, 100 + random.NextDouble() * 50);
            var half = PiecePlacing.Extent(turn, piece.Half);
            var areas = start.Areas(new(new(1), piece, at, turn, false));
            var expected = new HashSet<(int, int)>();
            for (double x = at.X - half.X; ; x = Math.Min(x + .5, at.X + half.X))
            {
                for (double z = at.Z - half.Z; ; z = Math.Min(z + .5, at.Z + half.Z))
                {
                    expected.Add(((int)Math.Floor(x / 8), (int)Math.Floor(z / 8)));
                    if (z >= at.Z + half.Z) break;
                }
                if (x >= at.X + half.X) break;
            }
            Assert.Equal(expected.Order(), areas.Select(a => a.Area).Order());
            foreach (var (area, to) in areas)
            {
                Assert.Equal(area, ((int)Math.Floor(to.X / 8), (int)Math.Floor(to.Z / 8)));
                Assert.True(Math.Abs(to.X - at.X) <= half.X + .5 && Math.Abs(to.Z - at.Z) <= half.Z + .5 && to.Y == at.Y);
            }
        }
    }
}
