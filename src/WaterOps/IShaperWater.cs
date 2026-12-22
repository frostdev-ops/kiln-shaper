using Kiln;

namespace KilnShaper.WaterOps;

/// <summary>Simulated water as Kiln Shaper edits it: Kiln.Water (Kiln 32.17), behind one seam so the water operations run
/// against a fake in host tests. Water is not a voxel material: Kiln pours, draws and clears it with the game's own water
/// operations, and it flows afterwards. The server's implementation is <see cref="KilnWater"/>. Tick thread only.</summary>
public interface IShaperWater
{
    /// <summary>Whether this server can edit water (Kiln.Water's <c>Available</c>: a new enough Kiln on a game build with
    /// water writes).</summary>
    bool Available { get; }

    /// <summary>Opens one undo entry (a Kiln.Build transaction) for several water calls.</summary>
    IShaperWaterEdit Begin(WaterEditSettings settings);

    /// <summary>drain-order: whether there is any water in a one-column box (Kiln's <c>Water.Column</c>, a read: no writes,
    /// no waits). Null when it can't be read (the step's read budget is spent, the water isn't ready, an older host): the
    /// drain asks again next tick, and counts it as wet when that fails too.</summary>
    bool? HasWater(CellBox column) => null;

    /// <summary>How much water a one-column box holds, in cells; null when it can't be read (see <see cref="HasWater"/>).</summary>
    double? WaterIn(CellBox column) => null;
}

/// <summary>Who a water edit is for and what Kiln checks on every column it writes.</summary>
/// <param name="Actor">The player (history owner and the base/zone checks).</param>
/// <param name="Label">The history label ("Water: 412 columns").</param>
/// <param name="Temporary">No kept area (<c>BuildFlags.Transient</c>). Water inside bases and kept areas still saves.</param>
/// <param name="InBases">It may touch bases (<c>BuildFlags.InBases</c>); without it Kiln refuses any column in a base.</param>
/// <param name="RespectZones">Kiln checks protected zones for the actor (<c>BuildFlags.RespectZones</c>).</param>
/// <param name="MayEditBaseArea">Asked for every base a write touches, the pour's one-cell fringe included (Kiln's
/// <c>WaterOptions.BasePermission</c>); false refuses the column. Null: no extra check (admins).</param>
public sealed record WaterEditSettings(EntityId Actor, string Label, bool Temporary, bool InBases, bool RespectZones,
    Func<CellBox, bool>? MayEditBaseArea)
{
    /// <summary>Columns Kiln processes per server tick (<c>WaterOptions.ColumnsPerStep</c>): the player's group's
    /// <c>WaterColumnsPerStep</c>, 1 to 256. A drain in slabs passes <see cref="DrainPlan.Pace"/>: as many of its shorter
    /// columns as cost the same a tick.</summary>
    public int ColumnsPerStep { get; init; } = Server.ShaperGroupLimits.DefaultWaterColumnsPerStep;

    /// <summary>Join a terrain edit's transaction instead of opening another entry (replace-to-water). The caller owns
    /// it: it commits only after every water call and any canceled terrain restoration has finished.</summary>
    public BuildOptions? SharedOptions { get; init; }
}

/// <summary>One open water edit: every call joins the same undo entry until <see cref="Commit"/>.</summary>
public interface IShaperWaterEdit : IDisposable
{
    /// <summary>Kiln's <c>Water.Fill</c>: pours each column's empty-cell volume, less the water already there, at its lowest
    /// empty cell.</summary>
    Task<WaterCall> Fill(CellBox box);

    /// <summary>Kiln's <c>Water.Clear</c>: the game's own clear, column by column, each column over the box's own y range.</summary>
    Task<WaterCall> Clear(CellBox box);

    /// <summary>Closes the entry: its journal id, or 0 when nothing changed.</summary>
    long Commit();
}

/// <summary>What one water call did (Kiln's <c>WaterResult</c>).</summary>
/// <param name="Ok">Every column of the call was done.</param>
/// <param name="Reason">Kiln's reason when not (its words; <see cref="WaterWords.Plain"/> turns them into players' words).</param>
/// <param name="Added">Full cells of water added.</param>
/// <param name="Removed">Full cells of water removed.</param>
/// <param name="Columns">Columns processed.</param>
/// <param name="Refused">Columns refused or left incomplete.</param>
public sealed record WaterCall(bool Ok, string Reason, double Added, double Removed, int Columns, int Refused);

/// <summary>No water: a host without Kiln.Water (the default until the server sets <see cref="KilnWater"/>).</summary>
public sealed class UnavailableWater : IShaperWater
{
    /// <summary>The one instance.</summary>
    public static UnavailableWater Instance { get; } = new();

    /// <inheritdoc/>
    public bool Available => false;

    /// <inheritdoc/>
    public IShaperWaterEdit Begin(WaterEditSettings settings) =>
        throw new InvalidOperationException(Server.ShaperKilnVersion.WaterNeeds);
}
