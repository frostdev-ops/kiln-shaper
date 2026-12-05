#if KILN_3218
using Kiln;

namespace KilnShaper.Server;

/// <summary>s8-1218, KILN_3218 ADAPTER (needs the Kiln 0.2.0-dev.32.18 SDK): prepared block writes and reads into Shaper's
/// buffer (<c>Build.PatchesAvailable</c>, <c>BuildPatchSet</c>, <c>Build.ApplyPatches</c>, <c>Build.ReadInto</c>). Everything
/// that decides what to write is in <see cref="Ops.CellIo"/>, behind <see cref="IShaperWorld"/>; this file only passes the calls
/// through.</summary>
internal sealed partial class KilnBuildWorld
{
    // BuildPatchSet takes a commit block of 1 to 128 cells per edge (Enshrouded's is 8).
    public bool PatchCells => Build.Available && Build.TransactionsAvailable && Build.PatchesAvailable && Build.Grid is { BlockEdge: > 0 and <= 128 };

    public IShaperPatchSet NewPatchSet() =>
        Build.Available && Build.Grid is { } grid ? new KilnPatchSet(new BuildPatchSet(grid)) : throw Off();

    /// <summary><c>Build.ReadInto</c> reads into the caller's span and allocates nothing.</summary>
    public bool ReadsInPlace => Build.Available && Build.PatchesAvailable;

    public bool ReadInto(CellBox box, Span<Voxel> cells)
    {
        if (!Build.Available) throw Off();
        // PatchesAvailable guards build.read (KILN121). Without it, read a copy the 32.17 way instead of failing the edit.
        if (Build.PatchesAvailable) return Build.ReadInto(box, cells);
        var read = Read(box);
        if (read.LongLength != box.Count) throw new BuildException("The world read the wrong number of cells.");
        read.CopyTo(cells);
        return true;
    }

    private sealed class KilnPatchSet(BuildPatchSet set) : IShaperPatchSet
    {
        public int BlockEdge => set.BlockEdge;

        public int Blocks => set.Blocks;

        public long Cells => set.Cells;

        public void Add(CellBox box, ReadOnlySpan<Voxel> after, ReadOnlySpan<Voxel> expected, ReadOnlySpan<bool> mask) =>
            set.Add(box, after, expected, mask);

        // review: the PatchesAvailable test in reach of the call is what Kiln's KILN121 rule (capability not checked) looks for;
        // without it the Release build (TreatWarningsAsErrors) fails on the 32.18 SDK. Off now: Kiln.Build's own exception.
        public ShaperPatchProgress Apply(int maxBlocks, BuildOptions options)
        {
            if (!Build.PatchesAvailable) throw new KilnUnavailableException("build.patches", "Prepared block writes aren't available on this server right now.");
            var p = Build.ApplyPatches(set, maxBlocks, options);
            return new(p.BlocksApplied, p.BlocksLeft, p.CellsChanged, p.CellsKept, p.Waiting, p.Refused, p.Reason);
        }
    }
}
#endif
