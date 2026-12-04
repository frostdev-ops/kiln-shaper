using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Tests.Fakes;

/// <summary>A world that records what Shaper asked of it.</summary>
public sealed class FakeWorld : IShaperWorld
{
    public bool Available { get; set; } = true;
    public string WhyUnavailable { get; set; } = "";
    public double CellSize => 0.5;
    public WorldPosition Origin => default;
    public CellPos CellOf(WorldPosition p) => new((int)Math.Floor(p.X / 0.5), (int)Math.Floor(p.Y / 0.5), (int)Math.Floor(p.Z / 0.5));
    public WorldPosition CornerOf(CellPos c) => new(c.X * 0.5, c.Y * 0.5, c.Z * 0.5);

    public List<(CellBox Box, EditSettings Settings)> Jobs { get; } = [];
    public List<string> Undos { get; } = [];
    public List<string> Redos { get; } = [];
    public List<string> Forgotten { get; } = [];
    public List<(string Owner, int Entries, long Cells)> Depths { get; } = [];
    public List<CellBox> Released { get; } = [];
    public HistoryStep? NextUndo { get; set; } = new(1, "Fill", 10, 0, true, "");
    public TaskCompletionSource<JobOutcome>? Hold { get; set; }
    public FakeJob? LastJob { get; private set; }

    /// <summary>The world's cells (absent: air). Read by <see cref="ReadAsync"/>; written by jobs when <see cref="ApplyEdits"/>.</summary>
    public Dictionary<CellPos, Voxel> Cells { get; } = [];
    public bool ApplyEdits { get; set; }
    public Dictionary<CellPos, Voxel> Written { get; } = [];
    public List<CellBox> Reads { get; } = [];
    /// <summary>Runs just before a job writes (someone else changing cells after the read).</summary>
    public Action? BeforeJob { get; set; }
    public Dictionary<CellPos, bool> Blocks { get; } = [];

    public Task<Voxel[]> ReadAsync(CellBox box)
    {
        Reads.Add(box);
        var cells = new Voxel[box.Count];
        int i = 0;
        for (int z = box.Z; z < box.Z + box.SizeZ; z++)
        for (int y = box.Y; y < box.Y + box.SizeY; y++)
        for (int x = box.X; x < box.X + box.SizeX; x++)
            cells[i++] = Cells.TryGetValue(new CellPos(x, y, z), out var v) ? v : default;
        return Task.FromResult(cells);
    }

    public bool? BlockOccupied(CellPos cell) => Blocks.TryGetValue(cell, out var b) ? b : null;

    /// <summary>What the voxel ray counts as ground; null: a cell of <see cref="Cells"/> with some fill.</summary>
    public Func<CellPos, bool>? Solid { get; set; }
    /// <summary>False: the ray can't tell (Kiln.Queries off, the area not loaded).</summary>
    public bool RaysKnown { get; set; } = true;
    public List<(WorldPosition From, WorldPosition To)> Rays { get; } = [];

    /// <summary>An exact walk through the 0.5 m cells: the point where the segment enters the first solid cell.</summary>
    public ShaperRayAnswer CastRay(WorldPosition from, WorldPosition to)
    {
        Rays.Add((from, to));
        if (!RaysKnown) return ShaperRayAnswer.Unknown("not loaded");
        bool IsSolid(CellPos c) => Solid?.Invoke(c) ?? (Cells.TryGetValue(c, out var v) && v.Fill > 0);
        double[] o = [from.X, from.Y, from.Z], d = [to.X - from.X, to.Y - from.Y, to.Z - from.Z];
        double length = Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        for (int i = 0; i < 3; i++) d[i] /= length;
        var cell = CellOf(from);
        int[] c = [cell.X, cell.Y, cell.Z], step = new int[3];
        double[] next = new double[3], delta = new double[3];
        for (int i = 0; i < 3; i++)
        {
            step[i] = Math.Sign(d[i]);
            delta[i] = step[i] == 0 ? double.PositiveInfinity : 0.5 / Math.Abs(d[i]);
            double edge = (c[i] + (step[i] > 0 ? 1 : 0)) * 0.5;
            next[i] = step[i] == 0 ? double.PositiveInfinity : (edge - o[i]) / d[i];
        }
        if (IsSolid(cell)) return ShaperRayAnswer.At(from);
        while (true)
        {
            int axis = next[0] <= next[1] && next[0] <= next[2] ? 0 : next[1] <= next[2] ? 1 : 2;
            double t = next[axis];
            if (t > length) return ShaperRayAnswer.Clear;
            c[axis] += step[axis];
            next[axis] += delta[axis];
            if (IsSolid(new CellPos(c[0], c[1], c[2])))
                return ShaperRayAnswer.At(new WorldPosition(o[0] + d[0] * t, o[1] + d[1] * t, o[2] + d[2] * t));
        }
    }

    public IShaperJob StartJob(CellBox box, Func<CellPos, Voxel, Voxel> edit, EditSettings settings)
    {
        Jobs.Add((box, settings));
        if (ApplyEdits)
        {
            BeforeJob?.Invoke();
            for (int z = box.Z; z < box.Z + box.SizeZ; z++)
            for (int y = box.Y; y < box.Y + box.SizeY; y++)
            for (int x = box.X; x < box.X + box.SizeX; x++)
            {
                var p = new CellPos(x, y, z);
                var before = Cells.TryGetValue(p, out var v) ? v : default;
                var after = edit(p, before);
                if (after.Raw == before.Raw) continue;
                Cells[p] = after;
                Written[p] = after;
            }
        }
        LastJob = new FakeJob(box.Count, Hold?.Task ?? Task.FromResult(new JobOutcome(true, false, false, 42, box.Count, "")))
        { Options = OptionsFor(settings) };
        return LastJob;
    }

    public IShaperEditGroup BeginGroup(EditSettings settings) => throw new NotSupportedException();
    public BuildOptions OptionsFor(EditSettings settings) => new() { Actor = settings.Actor, Label = settings.Label };
    public Task<HistoryStep?> Undo(string owner) { Undos.Add(owner); return Task.FromResult(NextUndo); }
    public Task<HistoryStep?> Redo(string owner) { Redos.Add(owner); return Task.FromResult(NextUndo); }
    public List<HistoryEntry> HistoryList { get; } = [];
    public IReadOnlyList<HistoryEntry> History(string owner) => HistoryList.Count > 0 ? HistoryList : [new(1, "Fill", 10, DateTimeOffset.UnixEpoch)];
    public List<HistoryEntry> RedoList { get; } = [];
    public IReadOnlyList<HistoryEntry> RedoHistory(string owner) => RedoList;
    public void ConfigureHistory(string owner, int entries, long cells) => Depths.Add((owner, entries, cells));
    public void ForgetHistory(string owner) => Forgotten.Add(owner);
    public long Release(CellBox box) { Released.Add(box); return 1; }
}

public sealed class FakeJob(long total, Task<JobOutcome> done) : IShaperJob
{
    public long Total { get; } = total;
    public BuildOptions Options { get; init; } = new();
    public long Processed => Completed.IsCompleted ? Total : 0;
    public bool RollingBack { get; private set; }
    public bool Canceled { get; private set; }
    public void Cancel() { Canceled = true; RollingBack = true; }
    public Task<JobOutcome> Completed { get; } = done;
}

public sealed class FakeGuard : IWorldGuard
{
    public List<TouchedBase> Bases { get; } = [];
    public List<(CellBox Box, GuardedObject Object)> Protected { get; } = [];
    public int ProtectedCalls { get; private set; }

    public IReadOnlyList<TouchedBase> BasesTouching(EntityId player, CellBox box) =>
        Bases.Where(b => Selections.BoxMath.Overlaps(b.Area, box)).ToArray();

    public IReadOnlyList<GuardedObject> ProtectedIn(CellBox box)
    {
        ProtectedCalls++;
        return Protected.Where(p => box.Contains(p.Box.Min)).Select(p => p.Object).ToArray();
    }
}

public sealed class FakePermissions : IPermissionSource
{
    public Dictionary<uint, HashSet<string>> Nodes { get; } = [];
    public Dictionary<uint, List<string>> Groups { get; } = [];

    public FakePermissions Grant(EntityId player, params string[] nodes)
    {
        if (!Nodes.TryGetValue(player.Value, out var set)) Nodes[player.Value] = set = [];
        foreach (var n in nodes) set.Add(n);
        return this;
    }

    public bool Has(EntityId player, string node) => Nodes.TryGetValue(player.Value, out var set) && set.Contains(node);
    public IReadOnlyList<string> GroupsOf(EntityId player) => Groups.TryGetValue(player.Value, out var g) ? g : [];
}

public sealed class FakeReplies : IShaperReplies
{
    public List<(EntityId Player, ShaperProgress Progress)> Progresses { get; } = [];
    public List<(EntityId Player, ShaperPreviewPage Page)> Previews { get; } = [];
    public List<(EntityId Player, ShaperSelectionState State)> Selections { get; } = [];
    public void Progress(EntityId player, ShaperProgress progress) => Progresses.Add((player, progress));
    public void Preview(EntityId player, ShaperPreviewPage page) => Previews.Add((player, page));
    public void Selection(EntityId player, ShaperSelectionState state) => Selections.Add((player, state));
}

public sealed class FakeLocator : IPlayerLocator
{
    public Dictionary<uint, WorldPosition> Positions { get; } = [];
    public Dictionary<uint, Vector3> Aims { get; } = [];

    public bool TryGetPosition(EntityId player, out WorldPosition position) => Positions.TryGetValue(player.Value, out position);

    public bool TryGetAim(EntityId player, out WorldPosition origin, out Vector3 direction)
    {
        origin = Positions.GetValueOrDefault(player.Value);
        return Aims.TryGetValue(player.Value, out direction);
    }
}

/// <summary>An operation whose traits and behaviour a test sets.</summary>
[ShaperDiscoveryIgnore]
public sealed class TestOp(string id, OperationTraits traits, ShaperTabs tab = ShaperTabs.Shape, string? node = null) : IShaperOperation
{
    public string Id { get; } = id;
    public string DisplayName => "Test " + Id;
    public ShaperTabs Tab { get; } = tab;
    public OperationTraits Traits { get; } = traits;
    public string? PermissionNode { get; } = node;
    public string Usage => Id;
    public int Runs { get; private set; }
    public OperationContext? Last { get; private set; }
    public Func<OperationContext, Task<OperationOutcome>>? Body { get; set; }

    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = null;
        return context.Selection is { } s ? OperationFootprint.Of(s) : OperationFootprint.None;
    }

    public Task<OperationOutcome> RunAsync(OperationContext context)
    {
        Runs++;
        Last = context;
        return Body?.Invoke(context) ?? Task.FromResult(OperationOutcome.Done("ok", context.Selection?.CellCount ?? 0));
    }
}
