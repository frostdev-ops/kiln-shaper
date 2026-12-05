using System.Runtime;
using KilnShaper.Core.Ops;
using KilnShaper.Ops;
using KilnShaper.Perf;
using KilnShaper.Protocol;

// perf-mod: Kiln Shaper's heavy edits, stage by stage and end to end on a simulated tick.
string what = args.Length > 0 ? args[0] : "all";
string outDir = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "perf-out");
Directory.CreateDirectory(outDir);
Bench.Say($"# perf-mod run {DateTime.Now:yyyy-MM-dd HH:mm} | {Environment.ProcessorCount} cores | .NET {Environment.Version} | " +
          $"GC server={GCSettings.IsServerGC} latency={GCSettings.LatencyMode} | mode {what}");

var loop = new TickLoop();
SynchronizationContext.SetSynchronizationContext(loop);
var world = new DenseWorld(loop, Scenes.SX, Scenes.SY, Scenes.SZ);
var t0 = System.Diagnostics.Stopwatch.StartNew();
Scenes.Build(world);
Bench.Say($"world {Scenes.SX}x{Scenes.SY}x{Scenes.SZ} built in {t0.ElapsedMilliseconds} ms");

var dig46 = new Stages.BrushCase("brush dig r46 firm", BrushKind.Dig, 46);
var dig46soft = new Stages.BrushCase("brush dig r46 soft", BrushKind.Dig, 46, "smooth");
var add46 = new Stages.BrushCase("brush add r46 firm", BrushKind.Add, 46);
var smooth64 = new Stages.BrushCase("brush smooth r64 firm", BrushKind.Smooth, 64);
var terrainSpot = Stages.Ground(100, 100);
var baseSpot = Stages.Ground(260, 260);

if (what is "stages" or "all")
{
    Stages.Brush(world, dig46, terrainSpot);
    Stages.Brush(world, dig46 with { Name = "brush dig r46 firm (base)" }, baseSpot);
    Stages.Brush(world, add46, terrainSpot);
    Stages.Brush(world, smooth64, terrainSpot);
    Stages.Brush(world, dig46soft with { Radius = 24, Name = "brush dig r24 soft" }, terrainSpot);
    Stages.Brush(world, dig46soft, terrainSpot);
    Stages.Paste(world, 160, 100, 262, new(180, 80, 90));
}

if (what is "count")
{
    // perf-mod: counting a curve's or sphere's cells (each visits every cell). --inline counts on the tick (as before).
    var e2e = new EndToEnd(loop, world, offTick: !args.Contains("--inline"));
    if (args.Contains("--60hz")) loop.PeriodMs = 1000.0 / 60;
    KilnShaper.Adapters.CoreSelection.Register();
    Bench.Say($"count: {(e2e.Tasks is null ? "inline on the tick (before)" : "off the tick (after)")}");
    e2e.Run("warm-up: curve add", "curve", RequestFlags.None, "add", "pos=0,0,0", "radius=2");
    e2e.Run("warm-up: curve add 2", "curve", RequestFlags.None, "add", "pos=8,0,0");
    e2e.Run("warm-up: curve clear", "curve", RequestFlags.None, "clear");
    e2e.Run("curve r64: 1st point", "curve", RequestFlags.None, "add", "pos=0,40,0", "radius=64");
    e2e.Run("curve r64: 2nd point (800 cells on)", "curve", RequestFlags.None, "add", "pos=800,40,0");
    e2e.Run("curve r64: 3rd point (bend)", "curve", RequestFlags.None, "add", "pos=400,40,300");
    e2e.Run("sel curve flat (re-section)", "sel", RequestFlags.None, "curve", "flat");
    e2e.Run("pos1", "pos1", RequestFlags.None, "0,0,0");
    // An admin's biggest ball: 256^3 cell tests, 4x the admin limit (box-cap's SizeHeadroom).
    e2e.Run("pos2", "pos2", RequestFlags.None, "255,255,255");
    e2e.Run("sel sphere 256^3 box (admin's biggest)", "sel", RequestFlags.None, "sphere");
    e2e.Run("shift that sphere 5 up (a new shape)", "shift", RequestFlags.None, "5", "up");
}

if (what is "e2e" or "all")
{
    var e2e = new EndToEnd(loop, world, offTick: !args.Contains("--inline"));
    if (args.Contains("--60hz")) loop.PeriodMs = 1000.0 / 60;
    // perf-mod item 3: --one-task plans every kernel on one task (no z slabs), as before.
    if (args.Contains("--one-task") && e2e.Tasks is { } one) one.Parallelism = 1;
    world.DirectCells = !args.Contains("--jobpath");
    // s8-1218: Kiln 32.18's prepared block writes by default; --chunkpath brings back 32.17's chunk writes (the "before").
    world.PatchCells = world.DirectCells && !args.Contains("--chunkpath");
    if (args.FirstOrDefault(a => a.StartsWith("--patchcost=", StringComparison.Ordinal)) is { } cost)
        world.PatchMicrosPerBlock = double.Parse(cost["--patchcost=".Length..], System.Globalization.CultureInfo.InvariantCulture);
    Bench.Say($"e2e: planning {(e2e.Tasks is null ? "inline on the tick" : "off the tick (thread pool, 2 like Kiln)")}, ticks {(loop.PeriodMs > 0 ? "paced at 60 Hz" : "back to back")}, writes {(world.PatchCells ? $"patch sets (Kiln 32.18, modelled 20 µs a call + {world.PatchMicrosPerBlock} µs a block)" : world.DirectCells ? "direct chunks (Kiln-modelled cost)" : "StartJob path")}");
    string at(Kiln.CellPos p) => $"center={p.X},{p.Y},{p.Z}";
    // Warm the JIT once on small requests so the timed ones are steady-state.
    e2e.Run("warm-up: brush r4 preview", "brush", RequestFlags.Preview, "kind=dig", "size=4", at(terrainSpot));
    e2e.Run("warm-up: brush r4 dab", "brush", RequestFlags.None, "kind=dig", "size=4", at(Stages.Ground(60, 60)));
    if (args.Contains("--warm-paste"))
    {
        // JIT the paste path on a small file first: what's left on the 4.19M file's first preview is then its own cost.
        e2e.Services.Schematics.Accept(EndToEnd.Player, "small", Stages.BlueprintBytes(16, 10, 16, out _));
        e2e.Run("warm-up: small blueprint paste preview", "schem", RequestFlags.Preview, "paste", "small", "props=no", "at=20,80,20");
    }
    var bytes = Stages.BlueprintBytes(160, 100, 262, out _);
    if (!e2e.Services.Schematics.Accept(EndToEnd.Player, "big", bytes)) Bench.Say("!! the inbox refused the 4M Blueprint");
    (string Label, string Op, RequestFlags Flags, string[] Words)[] cases =
    [
        ("brush dig r46 firm: hologram preview", "brush", RequestFlags.Preview, ["kind=dig", "size=46", at(terrainSpot)]),
        ("brush dig r46 firm: dab", "brush", RequestFlags.None, ["kind=dig", "size=46", at(terrainSpot)]),
        ("brush dig r46 firm: dab at base", "brush", RequestFlags.None, ["kind=dig", "size=46", at(baseSpot)]),
        ("brush add r46 firm: dab", "brush", RequestFlags.None, ["kind=add", "size=46", at(terrainSpot)]),
        ("brush smooth r64 firm: hologram preview", "brush", RequestFlags.Preview, ["kind=smooth", "size=64", at(terrainSpot)]),
        ("brush smooth r64 firm: dab", "brush", RequestFlags.None, ["kind=smooth", "size=64", at(terrainSpot)]),
        ("brush dig r46 soft: dab", "brush", RequestFlags.None, ["kind=dig", "size=46", "edge=soft", at(terrainSpot)]),
        ("blueprint paste 4.19M: preview", "schem", RequestFlags.Preview, ["paste", "big", "props=no", "at=180,80,90"]),
        ("blueprint paste 4.19M: apply (no token)", "schem", RequestFlags.None, ["paste", "big", "props=no", "at=180,80,90"]),
    ];
    string? only = args.FirstOrDefault(a => a.StartsWith("--only=", StringComparison.Ordinal))?["--only=".Length..];
    foreach (var c in cases.Where(c => only is null || only.Split('|').Any(o => c.Label.Contains(o, StringComparison.OrdinalIgnoreCase))))
        for (int run = 1; run <= 3; run++)
        {
            Scenes.Build(world); // the same ground every run
            e2e.Run($"{c.Label} #{run}{(run == 1 ? " cold" : "")}", c.Op, c.Flags, c.Words);
        }
}

if (what is "proto" or "all") Proto.Run(world, loop, dig46, dig46soft, smooth64, terrainSpot);

File.WriteAllText(Path.Combine(outDir, $"run-{what}.log"), Bench.Log.ToString());
Bench.Say($"log: {Path.Combine(outDir, $"run-{what}.log")}");
