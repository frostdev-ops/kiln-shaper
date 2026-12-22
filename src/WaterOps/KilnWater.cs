using System.Runtime.CompilerServices;
using Kiln;

namespace KilnShaper.WaterOps;

/// <summary><see cref="IShaperWater"/> on Kiln.Water (Kiln 32.17): one Kiln.Build transaction per edit, so a whole
/// <c>//set water</c> is one undo entry in the player's history, and Kiln's K2 journal undoes it (best effort: water that
/// flowed or drained away since is reported, not invented).</summary>
[ServerOnly]
internal sealed class KilnWater : IShaperWater
{
    public bool Available
    {
        get
        {
            // A Kiln without Kiln.Water has no such type: that is "not available", never a crash.
            try { return Probe(); }
            catch (Exception e) when (e is TypeLoadException or MissingMethodException or MissingFieldException) { return false; }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Probe() => global::Kiln.Water.Available && Build.TransactionsAvailable;

    public bool? HasWater(CellBox column) => Column(column) is { } read ? Wet(read) : null; // unknown: the drain clears it anyway

    public double? WaterIn(CellBox column) => Column(column) is { } read ? Amount(read) : null;

    private static WaterColumn? Column(CellBox column)
    {
        try
        {
            return global::Kiln.Water.Column(column.X, column.Z, column.Y, column.Y + column.SizeY);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or KilnUnavailableException or BuildException
                                      or TypeLoadException or MissingMethodException)
        {
            return null;
        }
    }

    public IShaperWaterEdit Begin(WaterEditSettings settings)
    {
        bool owns = settings.SharedOptions is null;
        BuildTransaction tx;
        try { tx = owns ? Build.BeginTransaction(new BuildOptions { Actor = settings.Actor, Flags = FlagsOf(settings), Journal = true, Label = settings.Label })
            : settings.SharedOptions!.Transaction ?? throw new InvalidOperationException("The shared terrain edit has no transaction."); }
        catch (KilnUnavailableException e) { throw new InvalidOperationException(e.Message, e); }
        return new Edit(tx, OptionsOf(settings, tx), owns);
    }

    // What Kiln is told and what its answers mean, apart from the calls, so tests can hold them (KILN-5).

    /// <summary>The transaction's flags: not kept, and into bases only when this edit may.</summary>
    internal static BuildFlags FlagsOf(WaterEditSettings settings) =>
        (settings.Temporary ? BuildFlags.Transient : BuildFlags.None) | (settings.InBases ? BuildFlags.InBases : BuildFlags.None);

    /// <summary>What each water call carries: the player it is checked and kept for, protected zones, their own bases.</summary>
    internal static WaterOptions OptionsOf(WaterEditSettings settings, BuildTransaction? tx) => new()
    {
        Actor = settings.Actor,
        Flags = FlagsOf(settings) | (settings.RespectZones ? BuildFlags.RespectZones : BuildFlags.None),
        Transaction = tx,
        Journal = true,
        Label = settings.Label,
        ColumnsPerStep = settings.ColumnsPerStep, // the group's pace (WaterColumnsPerStep)
        BasePermission = settings.MayEditBaseArea is { } may ? b => may(AreaOf(b)) : null,
    };

    /// <summary>Whether a sampled column holds water; null when Kiln couldn't read it.</summary>
    internal static bool? Wet(WaterColumn column) => column.Ok ? column.Units.Any(units => units > 0) : null;

    /// <summary>The water in a sampled column, in cells; null when Kiln couldn't read it.</summary>
    internal static double? Amount(WaterColumn column) =>
        column.Ok ? column.Units.Sum(units => (long)units) / (double)global::Kiln.Water.UnitsPerCell : null;

    /// <summary>A finished call's result, its refused columns included.</summary>
    internal static WaterCall Of(WaterResult r) => new(r.Ok, r.Reason ?? "", r.CellsAdded, r.CellsRemoved, r.Columns, r.ColumnsRefused);

    /// <summary>A call that threw: never done, and never silent.</summary>
    internal static WaterCall Failed(Exception e) => new(false, e.Message, 0, 0, 0, 1);

    /// <summary>A base's area in cells; an empty box when the grid can't be read (no base matches it: the column is refused).</summary>
    private static CellBox AreaOf(PlayerBase b)
    {
        var min = new WorldPosition(b.Center.X - b.Half.X, b.Center.Y - b.Half.Y, b.Center.Z - b.Half.Z);
        var max = new WorldPosition(b.Center.X + b.Half.X, b.Center.Y + b.Half.Y, b.Center.Z + b.Half.Z);
        try { return CellBox.FromCorners(Build.CellOf(min), Build.CellOf(max)); }
        catch (KilnUnavailableException) { return default; }
    }

    private sealed class Edit(BuildTransaction tx, WaterOptions options, bool owns) : IShaperWaterEdit
    {
        public async Task<WaterCall> Fill(CellBox box)
        {
            try { return Of(await global::Kiln.Water.Fill(box, options)); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or KilnUnavailableException or BuildException)
            {
                return Failed(e);
            }
        }

        public async Task<WaterCall> Clear(CellBox box)
        {
            try { return Of(await global::Kiln.Water.Clear(box, options)); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or KilnUnavailableException or BuildException)
            {
                return Failed(e);
            }
        }

        public long Commit()
        {
            if (!owns) return 0;
            try { return tx.Commit(); }
            catch (InvalidOperationException) { return 0; }
        }

        public void Dispose()
        {
            if (!owns) return;
            try { tx.Dispose(); }
            catch (InvalidOperationException) { }
        }
    }
}
