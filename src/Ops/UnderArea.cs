using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Client;
using KilnShaper.Core.Masks;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using CoreSel = KilnShaper.Core.Selections.Selection;
using CoreKind = KilnShaper.Core.Selections.SelectionKind;

namespace KilnShaper.Ops;

/// <summary>What lies right under an area. A click on flat ground marks the empty cell above it, so an area marked flat stands on
/// the ground and holds none of it: a change that found nothing to do looks here, and says how to reach what was meant. A sample of
/// the area's own columns, so a huge area costs no more than a small one, and nothing at all when the change finds something.</summary>
internal static class UnderArea
{
    /// <summary>How far under the area's bottom still counts as right under it.</summary>
    public const int Deep = 4;

    /// <summary>The most columns looked at, spread over the area.</summary>
    public const int MostColumns = 1024;

    /// <summary>The most cells read; with a mask that looks at a cell's neighbours, those round them too.</summary>
    public const long MostCells = (long)MostColumns * Deep;

    // Columns a tick, and how far up a curve's column is searched for its lowest cell.
    private const int PerTick = 256, CurveRise = 256;

    /// <summary>The columns to look at, spread evenly: every column of a small area, at most <see cref="MostColumns"/>.</summary>
    public static IEnumerable<(int X, int Z)> Columns(CellBox box)
    {
        int nx = Math.Min(box.SizeX, 32), nz = Math.Min(box.SizeZ, 32);
        // What one side leaves of the budget goes to the other.
        if (nx < 32) nz = Math.Min(box.SizeZ, MostColumns / Math.Max(1, nx));
        if (nz < 32) nx = Math.Min(box.SizeX, MostColumns / Math.Max(1, nz));
        for (int i = 0; i < nz; i++)
        for (int k = 0; k < nx; k++)
            yield return (box.X + (int)((2L * k + 1) * box.SizeX / (2 * nx)), box.Z + (int)((2L * i + 1) * box.SizeZ / (2 * nz)));
    }

    // The lowest cell of the area in a column, or null when the area has none there.
    private static int? Bottom(CoreSel area, int x, int z)
    {
        var b = area.Bounds;
        if (area.Kind == CoreKind.Cuboid) return b.Y;
        if (area.Kind != CoreKind.Curve) return area.Column(x, z)?.Low;
        for (int y = b.Y; y < b.Y + Math.Min(b.SizeY, CurveRise); y++)
            if (area.Contains(new(x, y, z))) return y;
        return null;
    }

    /// <summary><paramref name="nothing"/> (a change that found nothing in the area) with what was looked for said to lie right
    /// under it, and how to lower the area; as it is when it doesn't. <paramref name="wanted"/>: the cells the change works on.</summary>
    public static async Task<OperationOutcome> Explain(OperationContext ctx, OperationOutcome nothing, CoreSel area, CellMask wanted)
    {
        if (await Find(ctx, area, wanted) is not { } under) return nothing;
        // A typed command has its own way, and no keys to name.
        bool typed = ctx.Caller.FromCommand;
        string how = typed ? ShaperLocale.In(ctx.Language, "ops.replace.lower_typed", under.Depth)
            : ShaperLocale.In(ctx.Language, "ops.replace.lower_keys", "Q");
        var said = nothing with { Text = nothing.Text + " " + ShaperLocale.In(ctx.Language, "ops.replace.under", ctx.MaterialName(under.Material)) + " " + how };
        return typed ? said : said with { Data = new ShaperArgs().Set(ShaperProtocol.UnderHowKey, how).Set(ShaperProtocol.UnderDepthKey, under.Depth) };
    }

    /// <summary>The nearest depth, 1 to <see cref="Deep"/> cells, at which a sampled column of the area has a cell
    /// <paramref name="wanted"/> right below it, with that cell's material; null: none, or the world can't be read there.</summary>
    public static async Task<(int Depth, byte Material)?> Find(OperationContext ctx, CoreSel area, CellMask wanted)
    {
        (int Depth, byte Material)? best = null;
        int halo = KernelArgs.MaskReadsNeighbours(ctx) ? 1 : 0, side = 1 + 2 * halo; // "surface" takes what isn't read for air
        var cells = new Voxel[side * (Deep + 2 * halo) * side];
        int looked = 0;
        try
        {
            foreach (var (x, z) in Columns(area.Bounds.ToKiln()))
            {
                if (best is { Depth: 1 }) break; // nothing is nearer
                if (Bottom(area, x, z) is not { } bottom) continue;
                if (++looked % PerTick == 0) { await ctx.NextTick(); ctx.Cancel.ThrowIfCancellationRequested(); }
                var box = new CellBox(x - halo, bottom - Deep - halo, z - halo, side, Deep + 2 * halo, side);
                if (ctx.World.Extent is { } world && Server.SafeCells.PastTheEdge(box, world)) continue;
                if (!await ctx.World.LoadAsync(box).WaitAsync(ctx.Cancel) || !ctx.World.ReadInto(box, cells)) continue;
                var volume = KernelOperation.Volume(box, cells, KernelOperation.Asks(ctx.World));
                for (int depth = 1; depth <= Deep && !(best is { } found && found.Depth <= depth); depth++)
                {
                    var at = new Core.CellPos(x, bottom - depth, z);
                    var cell = volume.GetOrAir(at, default);
                    if (!cell.IsAir && wanted.Matches(volume, at, cell)) best = (depth, cell.Material);
                }
            }
        }
        // It only adds a word to an answer: a part of the world that can't be read leaves the answer as it was.
        catch (Exception e) when (e is KilnUnavailableException or NotSupportedException or TimeoutException or BuildException or ArgumentException) { }
        return best;
    }

    /// <summary>The sentence that says how to lower the area, as this player can do it now: with their own keys (the server's
    /// sentence has the default ones, <see cref="ShaperProtocol.UnderHowKey"/>), which reach the area only in Shaper mode
    /// (<paramref name="modeOn"/>) and once the card is closed (<paramref name="cardOpen"/>).</summary>
    public static ShaperRefusal Local(ShaperRefusal refusal, bool modeOn, bool cardOpen)
    {
        if (refusal.Data?.Get(ShaperProtocol.UnderHowKey) is not { Length: > 0 } theirs || !refusal.Text.Contains(theirs, StringComparison.Ordinal))
            return refusal;
        var keys = ShaperShortcuts.Display;
        string own = !modeOn || keys["down"].IsNone || keys.Named("height") is not { } height
            ? ShaperLocale.Get("ops.replace.lower_typed", refusal.Data.GetInt(ShaperProtocol.UnderDepthKey, 1))
            : (keys.Changed("down"), cardOpen) switch
            {
                (false, false) => ShaperLocale.Get("ops.replace.lower_keys", height),
                (false, true) => ShaperLocale.Get("ops.replace.lower_keys_card", height),
                (true, false) => ShaperLocale.Get("ops.replace.lower_press", height, keys.Label("down")),
                (true, true) => ShaperLocale.Get("ops.replace.lower_press_card", height, keys.Label("down")),
            };
        return refusal with { Text = refusal.Text.Replace(theirs, own, StringComparison.Ordinal) };
    }
}
