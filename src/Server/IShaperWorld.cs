using System.Numerics;
using Kiln;

namespace KilnShaper.Server;

/// <summary>The world as Shaper edits it: Kiln.Build's cells, transactions, undo/redo and kept areas, behind
/// one seam so the request pipeline and the operations run against a fake in host tests (Kiln.TestKit has no
/// Kiln.Build). The server's implementation is <see cref="KilnBuildWorld"/>. Tick thread only.</summary>
public interface IShaperWorld
{
    /// <summary>Whether world edits work here now (a server world, Kiln.Build's reader and writer).</summary>
    bool Available { get; }

    /// <summary>Why not, in plain words ("" when available).</summary>
    string WhyUnavailable { get; }

    /// <summary>Why not, in <paramref name="language"/> (a player's; "" when available). Defaults to
    /// <see cref="WhyUnavailable"/>.</summary>
    string WhyUnavailableIn(string? language) => WhyUnavailable;

    /// <summary>The grid's cell size in metres.</summary>
    double CellSize { get; }

    /// <summary>The grid's origin (cell (0,0,0)'s low corner) in world metres.</summary>
    WorldPosition Origin { get; }

    /// <summary>The cells the world has: no area is worked on past it (<see cref="SafeCells.PastTheEdge"/>). Null: unknown.</summary>
    CellBox? Extent => null;

    /// <summary>The cell holding a world position.</summary>
    CellPos CellOf(WorldPosition p);

    /// <summary>A cell's low corner in world metres.</summary>
    WorldPosition CornerOf(CellPos c);

    /// <summary>Opens a transaction (Kiln.Build's <c>BeginTransaction</c>), which every edit goes in (cells chunk by chunk,
    /// props, a paste): every call made with <see cref="IShaperEditGroup.Options"/> is one undo entry.</summary>
    IShaperEditGroup BeginGroup(EditSettings settings);

    /// <summary>Kiln.Build's options for one call with these settings (actor, kept/temporary, bases, label).</summary>
    BuildOptions OptionsFor(EditSettings settings);

    /// <summary>Undoes the owner's newest entry.</summary>
    Task<HistoryStep?> Undo(string owner);

    /// <summary>perf-mod: undoes one entry by its id (an edit that failed partway puts back what it did). Null: not available.</summary>
    Task<HistoryStep?> UndoEntry(long journalId) => Task.FromResult<HistoryStep?>(null);

    /// <summary>Redoes the owner's newest undone entry.</summary>
    Task<HistoryStep?> Redo(string owner);

    /// <summary>The owner's history, newest first.</summary>
    IReadOnlyList<HistoryEntry> History(string owner);

    /// <summary>The owner's redo stack, next first.</summary>
    IReadOnlyList<HistoryEntry> RedoHistory(string owner);

    /// <summary>Sets the owner's history depth (entries and cells).</summary>
    void ConfigureHistory(string owner, int entries, long cells);

    /// <summary>Drops the owner's history (a player who left: their entity id goes to the next player).</summary>
    void ForgetHistory(string owner);

    /// <summary>Stops keeping a box in the save (Kiln.Build's <c>Release</c>): the terrain there reverts at the next
    /// restart. Returns the kept chunks released.</summary>
    long Release(CellBox box);

    /// <summary>The 16 m chunks Kiln keeps in the save, every mod's (<c>Build.KeptChunks</c>), or null when it can't
    /// tell.</summary>
    IReadOnlyList<KeptChunk>? KeptChunks() => null;

    /// <summary>Whether a building-material cell with zero paint is an (unpainted) block, which a voxel alone can't tell
    /// from the stale material the game leaves on air next to a surface (Kiln.Build's <c>BlockAt</c>). Null: unknown.
    /// Tick thread.</summary>
    bool? BlockOccupied(CellPos cell) => null;

    /// <summary>Whether a voxel alone tells a block, so <see cref="BlockOccupied"/> would add nothing and Shaper asks it
    /// nothing (perf-mod). Kiln.Build's <c>BlockAt</c> derives a cell's kind from its material (building ids 128-255), which
    /// is what an unanswered ask already assumes. Any thread.</summary>
    bool OccupancyFromVoxel => false;

    /// <summary>Waits until the tiles under a box are loaded (Kiln.Build's <c>Load</c>); false after the timeout. Tick
    /// thread.</summary>
    Task<bool> LoadAsync(CellBox box) => Task.FromResult(false);

    /// <summary>Reads the cells of a loaded box now, x fastest, then y, then z (Kiln.Build's <c>Read</c>). Tick thread.</summary>
    Voxel[] Read(CellBox box) => throw new NotSupportedException("this world can't read cells directly");

    /// <summary>A compare-and-write (Kiln.Build's <c>WriteIfUnchanged</c>): writes <paramref name="cells"/> where
    /// <paramref name="mask"/> is true only if the world still holds <paramref name="expected"/> in every one of those cells;
    /// if one differs nothing is written (<see cref="CellWriteRefusal.Changed"/>). Tick thread.</summary>
    CellWrite WriteIfUnchanged(CellBox box, ReadOnlySpan<Voxel> cells, ReadOnlySpan<Voxel> expected, BuildOptions options,
        ReadOnlySpan<bool> mask) => throw new NotSupportedException("this world can't write cells directly");

    /// <summary>The first terrain or building voxel on the segment (Kiln.Queries' voxel ray; s3-brush, additive): where a
    /// brush dab lands. Props, creatures and players are not seen. Tick thread.</summary>
    ShaperRayAnswer CastRay(WorldPosition from, WorldPosition to) => ShaperRayAnswer.Unknown("this world can't cast rays");

    /// <summary>s8-1218 (additive): reads the cells of a loaded box into <paramref name="cells"/> (x fastest, then y, then z;
    /// at least <see cref="CellBox.Count"/> long). False: a tile under the box isn't loaded (it is asked for). Kiln 32.18's
    /// <c>Build.ReadInto</c> allocates nothing; the default copies a <see cref="Read"/>. Tick thread.</summary>
    bool ReadInto(CellBox box, Span<Voxel> cells)
    {
        var read = Read(box);
        if (read.LongLength != box.Count) throw new BuildException("The world read the wrong number of cells.");
        read.CopyTo(cells);
        return true;
    }

    /// <summary>s8-1218 (additive): <see cref="ReadInto"/> reads straight into the caller's buffer, with no array of its own,
    /// so a read may take bigger parts per call (<see cref="Ops.CellIo.ReadIntoCells"/>) without large-object garbage.</summary>
    bool ReadsInPlace => false;

    /// <summary>s8-1218 (additive): this world takes prepared block writes (Kiln 32.18's <c>Build.PatchesAvailable</c>,
    /// capability <c>build.patches</c>): a change is collected off the tick in a <see cref="NewPatchSet"/> and written a few
    /// engine blocks a call, each block once, inside the edit's transaction. False: the chunk writes of
    /// <see cref="WriteIfUnchanged"/>.</summary>
    bool PatchCells => false;

    /// <summary>s8-1218 (additive): a new empty patch set for this world's grid (Kiln's <c>new BuildPatchSet(Build.Grid)</c>).
    /// Tick thread; the set is then filled on any thread and applied on the tick.</summary>
    IShaperPatchSet NewPatchSet() => throw new NotSupportedException("this world can't write prepared blocks");
}

/// <summary>s8-1218: cells prepared ahead for one compare-and-write (Kiln 32.18's <c>BuildPatchSet</c>), binned into the
/// engine's commit blocks (<see cref="BlockEdge"/> cells per edge). Filled on any thread (<see cref="Add"/>), then applied on
/// the tick a few blocks a call (<see cref="Apply"/>); the first apply seals it.</summary>
public interface IShaperPatchSet
{
    /// <summary>The engine's commit block edge in cells (8 in Enshrouded).</summary>
    int BlockEdge { get; }

    /// <summary>Blocks that hold a cell of the set.</summary>
    int Blocks { get; }

    /// <summary>Cells the set holds.</summary>
    long Cells { get; }

    /// <summary>The cells of a box where <paramref name="mask"/> is true: each is written only while the world still holds
    /// its <paramref name="expected"/> value when its block commits (a cell changed since is left alone and counted in
    /// <see cref="ShaperPatchProgress.CellsKept"/>). Any thread; one value per cell of the box in every span.</summary>
    void Add(CellBox box, ReadOnlySpan<Voxel> after, ReadOnlySpan<Voxel> expected, ReadOnlySpan<bool> mask);

    /// <summary>Applies the next blocks, at most <paramref name="maxBlocks"/>, in one call (Kiln's <c>Build.ApplyPatches</c>),
    /// with <paramref name="options"/> (a transaction's: the whole set is one undo entry). The answer is the set's totals so
    /// far and what stopped this call. Throws as Kiln.Build's writes do (a writer fault). Tick thread.</summary>
    ShaperPatchProgress Apply(int maxBlocks, BuildOptions options);
}

/// <summary>s8-1218: a patch set's totals after an apply (Kiln 32.18's <c>BuildPatchProgress</c>).</summary>
/// <param name="BlocksApplied">Blocks applied so far.</param>
/// <param name="BlocksLeft">Blocks still to apply.</param>
/// <param name="CellsChanged">Cells changed so far.</param>
/// <param name="CellsKept">Cells left alone because someone changed them since they were read.</param>
/// <param name="Waiting">The call stopped at a block whose tiles aren't loaded (they are asked for); the blocks before it
/// went.</param>
/// <param name="Refused">The world refused the call (a zone, a base, a handler): nothing of it was written, and the set stays
/// where it was.</param>
/// <param name="Reason">Why the call stopped short, in the world's words (logs); empty otherwise.</param>
public readonly record struct ShaperPatchProgress(int BlocksApplied, int BlocksLeft, long CellsChanged, long CellsKept, bool Waiting,
    bool Refused, string Reason = "")
{
    /// <summary>No block is left.</summary>
    public bool Done => BlocksLeft == 0;
}

/// <summary>What one <see cref="IShaperWorld.WriteIfUnchanged"/> did.</summary>
/// <param name="CellsChanged">Cells whose value changed.</param>
/// <param name="Refusal">Why it wrote nothing, or <see cref="CellWriteRefusal.None"/>.</param>
/// <param name="Reason">The world's reason, in its words (logs).</param>
public readonly record struct CellWrite(long CellsChanged, CellWriteRefusal Refusal = CellWriteRefusal.None, string Reason = "");

/// <summary>Why a <see cref="CellWrite"/> wrote nothing.</summary>
public enum CellWriteRefusal
{
    /// <summary>It was not refused.</summary>
    None,
    /// <summary>A compared cell no longer held what was read.</summary>
    Changed,
    /// <summary>A tile under the box is not loaded.</summary>
    NotLoaded,
    /// <summary>The world refused it (a zone, a base, a handler).</summary>
    Refused,
}

/// <summary>A voxel ray's answer: <see cref="Known"/> with <see cref="Hit"/> (where the segment met the first voxel) or with
/// no hit (the segment is clear), or not known (<see cref="Reason"/>).</summary>
public readonly record struct ShaperRayAnswer(bool Known, WorldPosition? Hit, string Reason)
{
    /// <summary>The segment is clear.</summary>
    public static ShaperRayAnswer Clear => new(true, null, "");

    /// <summary>The segment met a voxel at <paramref name="hit"/>.</summary>
    public static ShaperRayAnswer At(WorldPosition hit) => new(true, hit, "");

    /// <summary>Nothing is known.</summary>
    public static ShaperRayAnswer Unknown(string reason) => new(false, null, reason);
}

/// <summary>How a write ended.</summary>
/// <param name="Succeeded">It wrote everything.</param>
/// <param name="Canceled">It was canceled.</param>
/// <param name="RollbackComplete">After a cancel or failure, everything it wrote is back.</param>
/// <param name="JournalId">Its undo entry, or 0.</param>
/// <param name="CellsChanged">Cells it changed.</param>
/// <param name="Reason">Why it stopped (empty on success).</param>
/// <param name="NotUndoable">It was larger than the history keeps (undoable only while it is the newest edit), or undo is off here,
/// or materials are being paid for.</param>
public sealed record JobOutcome(bool Succeeded, bool Canceled, bool RollbackComplete, long JournalId, long CellsChanged,
    string Reason, bool NotUndoable = false)
{
    /// <summary>perf-mod's chunked writes: it stopped partway (canceled, or the world stopped it) and what it wrote stays,
    /// as one undo entry (<see cref="JournalId"/>), instead of being put back.</summary>
    public bool Partial { get; init; }

    /// <summary>With <see cref="Partial"/>: it went through to its end, and the world refused only some of its cells (a
    /// protected area).</summary>
    public bool RefusedSome { get; init; }

    /// <summary>With <see cref="Partial"/>: it stopped because more wouldn't have fitted in the memory.</summary>
    public bool NoMemory { get; init; }
}

/// <summary>An open transaction: pass <see cref="Options"/> to every Kiln.Build call of the operation.</summary>
public interface IShaperEditGroup : IDisposable
{
    /// <summary>The options for each call (actor, transaction, kept/temporary, bases).</summary>
    BuildOptions Options { get; }

    /// <summary>Options joining this transaction with this call's checked settings. Held brush dabs can cross a base edge:
    /// InBases comes from each dab's checks, not whichever dab opened the stroke. Default: the group's options.</summary>
    BuildOptions OptionsFor(EditSettings settings) => Options;

    /// <summary>Paste options with the same transaction.</summary>
    PasteOptions PasteOptions(PasteOptions? from = null);

    /// <summary>Closes the group: its single undo entry's id (0 if it changed nothing).</summary>
    long Commit();
}

/// <summary>One undo/redo step's outcome.</summary>
/// <param name="JournalId">The entry.</param>
/// <param name="Label">Its label.</param>
/// <param name="CellsRestored">Cells put back.</param>
/// <param name="CellsKept">Cells left as they are because someone changed them since.</param>
/// <param name="Complete">Everything went back.</param>
/// <param name="Reason">Why not complete, in words.</param>
public sealed record HistoryStep(long JournalId, string Label, long CellsRestored, long CellsKept, bool Complete, string Reason)
{
    /// <summary>Full cells of water put back or taken back (Kiln's <c>UndoResult.WaterRestored</c>, s4-water).</summary>
    public double WaterRestored { get; init; }

    /// <summary>Full cells of recorded water that could not be restored: it flowed or drained away, or a base now refuses
    /// it (Kiln's <c>UndoResult.WaterMissing</c>). Under one cell is within Kiln's sampling and still complete.</summary>
    public double WaterMissing { get; init; }

    /// <summary>Whether this step moved, or meant to move, water.</summary>
    public bool HasWater => WaterRestored > 0 || WaterMissing > 0;
}

/// <summary>One history entry.</summary>
/// <param name="JournalId">Its id.</param>
/// <param name="Label">Its label.</param>
/// <param name="Cells">Cells it holds (before and after values).</param>
/// <param name="At">When it was made.</param>
public sealed record HistoryEntry(long JournalId, string Label, long Cells, DateTimeOffset At)
{
    /// <summary>Objects it placed or took away.</summary>
    public int Objects { get; init; }
}

/// <summary>Bases and protected objects, for the pipeline's checks. The server's implementation is
/// <see cref="KilnWorldGuard"/>. Tick thread only.</summary>
public interface IWorldGuard
{
    /// <summary>The bases whose area overlaps <paramref name="box"/>, each with whether <paramref name="player"/> may build
    /// there (Kiln.Blocks' <c>Bases.MayBuild</c>, K12).</summary>
    IReadOnlyList<TouchedBase> BasesTouching(EntityId player, CellBox box);

    /// <summary><see cref="BasesTouching(EntityId, CellBox)"/> with names and reasons in <paramref name="language"/> (the
    /// player's). Defaults to the plain one.</summary>
    IReadOnlyList<TouchedBase> BasesTouching(EntityId player, CellBox box, string? language) => BasesTouching(player, box);

    /// <summary>Objects in <paramref name="box"/> a destructive edit must not remove: Flame Altars, chests holding
    /// items.</summary>
    IReadOnlyList<GuardedObject> ProtectedIn(CellBox box);

    /// <summary><see cref="ProtectedIn(CellBox)"/> with names in <paramref name="language"/> (the player's). Defaults to the
    /// plain one.</summary>
    IReadOnlyList<GuardedObject> ProtectedIn(CellBox box, string? language) => ProtectedIn(box);

    /// <summary>brush-stutter: <see cref="ProtectedIn(CellBox, string?)"/> for a check that runs again and again (a held
    /// brush's dabs, up to 60 a second; Plan View's pointer). It finds objects by their position only and measures no body
    /// (<see cref="GuardedObject.Extent"/> stays null), because measuring reads the parts and collision shapes of every loaded
    /// object. An object whose body reaches into the box from outside is not found. With a <see cref="FootprintScope"/> the
    /// reach test then takes a usual size around the object's position. Defaults to the full check.</summary>
    IReadOnlyList<GuardedObject> ProtectedAt(CellBox box, string? language) => ProtectedIn(box, language);

    /// <summary><see cref="ProtectedIn(CellBox, string?)"/> for a caller that has the bodies already: <paramref name="bodies"/>
    /// are the objects whose body meets a box that holds this one, measured in the same request, so they aren't measured again
    /// (a site preview asks up to three times a second). Null: not known. Defaults to the full check.</summary>
    IReadOnlyList<GuardedObject> ProtectedIn(CellBox box, string? language, IReadOnlyList<PropGeometry>? bodies) => ProtectedIn(box, language);

    /// <summary>The protected zone (Shaper's Zones card, or any mod's <c>Gameplay.Protect</c>) that stops
    /// <paramref name="player"/> from building or changing ground somewhere in <paramref name="box"/>, as its name for players
    /// in <paramref name="language"/>, or null. <paramref name="reach"/>: the cells a shaped edit really reaches. Cheap with no
    /// zone near (a held brush asks for every dab). Defaults to none.</summary>
    string? ZoneDenying(EntityId player, CellBox box, FootprintReach? reach, string? language) => null;

    /// <summary>The protected zone that stops <paramref name="player"/> from placing an object at a point, or from taking one
    /// away there (<paramref name="taking"/>), named as <see cref="ZoneDenying"/> does, or null. Defaults to none.</summary>
    string? ZoneDenyingObject(EntityId player, WorldPosition at, bool taking, string? language) => null;

    /// <summary>The protected zone that keeps a new object of <paramref name="player"/>'s away from a point, a zone right beside it
    /// included where Kiln counts one, or null. An undo asks <see cref="ZoneDenyingObject"/>: Kiln itself asks nothing then.</summary>
    string? ZoneDenyingPlacing(EntityId player, WorldPosition at, string? language) => ZoneDenyingObject(player, at, taking: false, language);

    /// <summary>How many cells beside water poured or drained have to be free of zones and other players' bases too.</summary>
    int WaterSides => 0;
}

/// <summary>A base an edit reaches into, or touches.</summary>
/// <param name="Name">Its name for players ("Ada's base").</param>
/// <param name="Area">The cells Kiln counts as the base's: those in it, and the row outside that touches it. A write there needs
/// <see cref="BuildFlags.InBases"/>.</param>
/// <param name="MayBuild">The player may build there (owner, member, or the group's base right).</param>
/// <param name="Reason">Why not, in plain words.</param>
public sealed record TouchedBase(string Name, CellBox Area, bool MayBuild, string Reason)
{
    /// <summary>The cells in the base, without that row.</summary>
    public CellBox Inside { get; init; } = Area;

    /// <summary>Whether <paramref name="box"/> reaches into the base, not only up to it.</summary>
    public bool Holds(CellBox box) => Selections.BoxMath.Overlaps(Inside, box);

    /// <summary>Whether <paramref name="player"/> may build in the base whose cells are <paramref name="inside"/> (one altar's; the
    /// guard's base can have several). Another one that touches it has no say, one that holds its middle does; a base the guard
    /// doesn't know is refused.</summary>
    public static bool MayBuildIn(IWorldGuard guard, EntityId player, CellBox inside)
    {
        ArgumentNullException.ThrowIfNull(guard);
        if (inside.IsEmpty) return false;
        var middle = new CellPos(inside.X + inside.SizeX / 2, inside.Y + inside.SizeY / 2, inside.Z + inside.SizeZ / 2);
        var here = guard.BasesTouching(player, inside).Where(b => b.Inside.Contains(middle)).ToArray();
        return here.Any(b => KeptAreas.Inside(inside, b.Area)) && here.All(b => b.MayBuild);
    }
}

/// <summary>A protected object.</summary>
/// <param name="Entity">Its entity.</param>
/// <param name="Name">Its name for players ("Flame Altar").</param>
/// <param name="Position">Where it is.</param>
public sealed record GuardedObject(EntityId Entity, string Name, WorldPosition Position)
{
    /// <summary>protect-scope: the object's body in world metres (Kiln's collider bounds), or null when unknown. The pipeline
    /// pads it, or uses a fixed reach around <see cref="Position"/> without it (<see cref="FootprintReach"/>).</summary>
    public WorldAabb? Extent { get; init; }

    /// <summary>The object as Kiln told of it, or null when nobody said.</summary>
    public PlacedProp? Prop { get; init; }

    internal StandingObject Standing => new(Entity, Position, Prop?.Template, Prop?.Rotation, Prop?.Scale);
}

/// <summary>An object the way it stands: moved, turned or resized it's another one, and so is another object with the same id (the game
/// uses the ids of objects that are gone again).</summary>
internal readonly record struct StandingObject(EntityId Entity, WorldPosition At, Guid? Template, Quaternion? Rotation, Vector3? Scale);
