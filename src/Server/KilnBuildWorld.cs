using Kiln;

namespace KilnShaper.Server;

/// <summary><see cref="IShaperWorld"/> on Kiln.Build (K2: transactions, redo, per-owner history).
/// Every edit names the player as its actor, so it lands in the player's own history (<c>player:&lt;id&gt;</c>).</summary>
[ServerOnly]
internal sealed partial class KilnBuildWorld(Func<CellBox, long>? release = null) : IShaperWorld
{
    private readonly Func<CellBox, long> release = release ?? (static box => Build.Available ? Build.Release(box) : 0); // a test's own

    public bool Available => Build.Available && Build.TransactionsAvailable && Build.JobsAvailable && Build.Grid is not null;

    public string WhyUnavailable => WhyUnavailableIn(ShaperLocale.English);

    public string WhyUnavailableIn(string? language)
    {
        if (!Build.Available) return ShaperLocale.In(language, "errors.world.unavailable");
        if (Build.Grid is null) return ShaperLocale.In(language, "errors.world.not_running");
        if (!Build.TransactionsAvailable || !Build.JobsAvailable)
            return ShaperLocale.In(language, "errors.world.kiln_too_old", ShaperKilnVersion.OrNewerIn(language));
        return "";
    }

    public double CellSize => Build.Available ? Build.Grid?.CellSize ?? 0.5 : 0.5;

    public WorldPosition Origin => Build.Available ? Build.Grid?.Origin ?? default : default;

    // Kiln's grid is this many cells high on every world; its VoxelGrid only carries the width and the length.
    private const int WorldHeight = 8192;

    public CellBox? Extent => Build.Available && Build.Grid is { CellsX: > 0, CellsZ: > 0 } g ? new CellBox(0, 0, 0, g.CellsX, WorldHeight, g.CellsZ) : null;

    public CellPos CellOf(WorldPosition p) => Build.Available ? Build.CellOf(p) : throw Off();

    public WorldPosition CornerOf(CellPos c) => Build.Available ? Build.CornerOf(c) : throw Off();

    public BuildOptions OptionsFor(EditSettings s) => new()
    {
        Actor = s.Actor,
        Flags = Flags(s, Gameplay.Available),
        Journal = true,
        Label = s.Label,
    };

    public IShaperEditGroup BeginGroup(EditSettings settings) =>
        Build.TransactionsAvailable ? new Group(Build.BeginTransaction(OptionsFor(settings)), settings) : throw Off();

    public async Task<HistoryStep?> Undo(string owner)
    {
        if (!Build.Available) return null;
        return Step(await Build.Undo(owner));
    }

    public async Task<HistoryStep?> UndoEntry(long journalId)
    {
        if (!Build.Available || journalId == 0) return null;
        return Step(await Build.UndoEntry(journalId));
    }

    public async Task<HistoryStep?> Redo(string owner)
    {
        if (!Build.TransactionsAvailable) return null;
        return Step(await Build.Redo(owner));
    }

    public IReadOnlyList<HistoryEntry> History(string owner) => Entries(Build.History(owner));

    public IReadOnlyList<HistoryEntry> RedoHistory(string owner) => Entries(Build.RedoHistory(owner));

    public void ConfigureHistory(string owner, int entries, long cells) =>
        Build.ConfigureHistory(new BuildHistoryDepth { Entries = entries, Cells = cells }, owner);

    public void ForgetHistory(string owner)
    {
        var depth = Build.HistoryDepth(owner);
        Build.ConfigureHistory(new BuildHistoryDepth { Entries = 0, Cells = depth.Cells }, owner);
        Build.ConfigureHistory(depth, owner);
    }

    public long Release(CellBox box) => release(box);

    public IReadOnlyList<KeptChunk>? KeptChunks()
    {
        if (!Build.Available) return null;
        try { return WithBases(Build.KeptChunks(), Build.Bases.Where(b => !b.Abandoned).Select(KilnGuardSource.AreaOf).ToArray()); }
        // No list on this build, or no world: Shaper goes by its own marks.
        catch (Exception e) when (e is KilnUnavailableException or BuildException or InvalidOperationException) { return null; }
    }

    /// <summary>Kiln learns which chunks a base saves at the next world save. Until then the bases' areas tell, so an edit in
    /// one's own base doesn't show as a kept area for a while.</summary>
    internal static IReadOnlyList<KeptChunk> WithBases(IReadOnlyList<KeptChunk> chunks, IReadOnlyList<CellBox> bases) =>
        bases.Count == 0 || chunks.All(c => c.SavedByBase is not null) ? chunks
            : chunks.Select(c => c.SavedByBase is null && bases.Any(b => KeptAreas.Inside(c.Bounds, b)) ? c with { SavedByBase = true } : c).ToArray();

    /// <summary>Native <c>BlockAt</c> answers Building for every building-material cell (perf-kiln): asking per cell (up to
    /// 65,536 calls on the tick for a big read) adds nothing.</summary>
    public bool OccupancyFromVoxel => true;

    public Task<bool> LoadAsync(CellBox box) => Build.Available ? Build.Load(box, TimeSpan.FromSeconds(30)) : throw Off();

    public Voxel[] Read(CellBox box) => Build.Available ? Build.Read(box) : throw Off();

    public CellWrite WriteIfUnchanged(CellBox box, ReadOnlySpan<Voxel> cells, ReadOnlySpan<Voxel> expected, BuildOptions options,
        ReadOnlySpan<bool> mask)
    {
        if (!Build.Available) throw Off();
        return Written(Build.WriteIfUnchanged(box, cells, expected, options, mask));
    }

    /// <summary>Kiln's answer to a write, as Shaper's.</summary>
    internal static CellWrite Written(BuildResult r)
    {
        var refusal = r.Refusal switch
        {
            BuildRefusal.None or BuildRefusal.DryRun => CellWriteRefusal.None,
            BuildRefusal.Changed => CellWriteRefusal.Changed,
            BuildRefusal.NotLoaded => CellWriteRefusal.NotLoaded,
            _ => CellWriteRefusal.Refused,
        };
        return new CellWrite(r.CellsChanged, refusal, refusal == CellWriteRefusal.None ? "" : r.Refusal.ToString());
    }

    // ---- prepared block writes and reads into Shaper's buffer: everything that decides what to write is in Ops.CellIo ----

    // BuildPatchSet takes a commit block of 1 to 128 cells per edge (Enshrouded's is 8).
    public bool PatchCells => Build.Available && Build.TransactionsAvailable && Build.PatchesAvailable && Build.Grid is { BlockEdge: > 0 and <= 128 };

    public IShaperPatchSet NewPatchSet() =>
        Build.Available && Build.Grid is { } grid ? new KilnPatchSet(new BuildPatchSet(grid)) : throw Off();

    /// <summary><c>Build.ReadInto</c> reads into the caller's span and allocates nothing.</summary>
    public bool ReadsInPlace => Build.Available && Build.PatchesAvailable;

    public bool ReadInto(CellBox box, Span<Voxel> cells)
    {
        if (!Build.Available) throw Off();
        // PatchesAvailable guards build.read (KILN121). Without it, read a copy instead of failing the edit.
        if (Build.PatchesAvailable) return Build.ReadInto(box, cells);
        var read = Read(box);
        if (read.LongLength != box.Count) throw new BuildException("The world read the wrong number of cells.");
        read.CopyTo(cells);
        return true;
    }

    public bool? BlockOccupied(CellPos cell)
    {
        if (!Build.Available || !Capabilities.Is("build.block_info")) return null;
        try
        {
            var corner = Build.CornerOf(cell);
            double half = (Build.Grid?.CellSize ?? 0.5) / 2;
            var r = Build.BlockAt(new WorldPosition(corner.X + half, corner.Y + half, corner.Z + half));
            return r.Ok && r.Info is { } info ? info.Kind == BuildBlockKind.Building : null;
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or BuildException)
        {
            return null;
        }
    }

    public ShaperRayAnswer CastRay(WorldPosition from, WorldPosition to)
    {
        if (!Capabilities.Is("queries.voxel_ray")) return ShaperRayAnswer.Unknown("the server's voxel ray is off");
        try
        {
            var r = Queries.RaycastVoxels(from, to);
            return !r.Ok ? ShaperRayAnswer.Unknown(r.Reason ?? "unknown") : r.Hit is { } hit ? ShaperRayAnswer.At(hit.Position) : ShaperRayAnswer.Clear;
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
        {
            return ShaperRayAnswer.Unknown(e.Message);
        }
    }

    private KilnUnavailableException Off() => new("kiln.build", WhyUnavailable);

    /// <summary>What Kiln checks for an edit. Protected zones stop everyone except an admin who included protected objects,
    /// the rule water edits have too. <paramref name="zones"/> false: Kiln.Gameplay is off, so no zone is in force anywhere, and
    /// Kiln would refuse every edit that asks for the check.</summary>
    internal static BuildFlags Flags(EditSettings s, bool zones = true)
    {
        var f = BuildFlags.None;
        if (zones && !s.IncludeProtected) f |= BuildFlags.RespectZones;
        if (s.Temporary) f |= BuildFlags.Transient;
        if (s.InBases) f |= BuildFlags.InBases;
        return f;
    }

    private static HistoryStep? Step(UndoResult? r) =>
        r is null ? null : new(r.Id, r.Label, r.CellsRestored, r.CellsKept, r.Complete, r.Reason)
        {
            WaterRestored = r.WaterRestored,
            WaterMissing = r.WaterMissing,
        };

    private static IReadOnlyList<HistoryEntry> Entries(IReadOnlyList<JournalInfo> list) =>
        list.Select(j => new HistoryEntry(j.Id, j.Label, j.Cells, j.At) { Objects = j.PropsPlaced + j.PropsRemoved }).ToArray();

    private sealed class Group(BuildTransaction tx, EditSettings settings) : IShaperEditGroup
    {
        public BuildOptions Options => tx.Options;

        public BuildOptions OptionsFor(EditSettings call) => new()
        {
            Actor = call.Actor,
            Flags = Flags(call, Gameplay.Available),
            Journal = true,
            Label = call.Label,
            Transaction = tx,
        };

        public PasteOptions PasteOptions(PasteOptions? from = null) => new()
        {
            Rotation = from?.Rotation ?? 0,
            Offset = from?.Offset ?? default,
            Mode = from?.Mode ?? default,
            Props = from?.Props ?? true,
            ClearProps = from?.ClearProps ?? false,
            LoadTimeout = from?.LoadTimeout ?? TimeSpan.FromSeconds(30),
            Actor = settings.Actor,
            Flags = (from?.Flags ?? BuildFlags.None) | Flags(settings, Gameplay.Available),
            Journal = true,
            Label = settings.Label,
            Transaction = tx,
        };

        public long Commit() => tx.Commit();

        public void Dispose() => tx.Dispose();
    }

    private sealed class KilnPatchSet(BuildPatchSet set) : IShaperPatchSet
    {
        public int BlockEdge => set.BlockEdge;

        public int Blocks => set.Blocks;

        public long Cells => set.Cells;

        public void Add(CellBox box, ReadOnlySpan<Voxel> after, ReadOnlySpan<Voxel> expected, ReadOnlySpan<bool> mask) =>
            set.Add(box, after, expected, mask);

        // review: the PatchesAvailable test in reach of the call is what Kiln's KILN121 rule (capability not checked) looks for;
        // without it the Release build (TreatWarningsAsErrors) fails. Off now: Kiln.Build's own exception.
        public ShaperPatchProgress Apply(int maxBlocks, BuildOptions options)
        {
            if (!Build.PatchesAvailable) throw new KilnUnavailableException("build.patches", "Prepared block writes aren't available on this server right now.");
            var p = Build.ApplyPatches(set, maxBlocks, options);
            return new(p.BlocksApplied, p.BlocksLeft, p.CellsChanged, p.CellsKept, p.Waiting, p.Refused, p.Reason);
        }
    }
}
