using System.Globalization;
using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Operations;

/// <summary><c>kept</c>: the areas Shaper's kept edits hold in the save (each one shows as one extra Flame Altar in the
/// world list), for the Settings tab: <c>count</c>, then <c>area.N.box</c> (x,y,z,sx,sy,sz in cells), <c>area.N.chunks</c>,
/// <c>area.N.mine</c>. Admins see every area, others their own.</summary>
public sealed class KeptOperation(ShaperServices services) : ShaperOperation
{
    /// <inheritdoc/>
    public override string Id => "kept";

    /// <inheritdoc/>
    public override string DisplayName => "Kept areas";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Settings;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Read;

    /// <inheritdoc/>
    public override string Usage => "kept [offset=<n>] [limit=<n>]";

    /// <summary>Areas per page: 6 header fields + 4 per area stays inside <see cref="ShaperProtocol.MaxArgs"/>.</summary>
    public const int PageRows = 12;

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        var all = services.Kept.Areas();
        var visible = Visible(all, ctx).ToList();
        var (offset, limit) = ResultPages.Read(ctx.Args, PageRows, visible.Count);
        var shown = visible.Skip(offset).Take(limit).ToList();
        var data = new ShaperArgs().Set("count", shown.Count).Set("total", all.Count).Set("visible", visible.Count);
        ResultPages.Mark(data, offset, shown.Count, visible.Count);
        for (int i = 0; i < shown.Count; i++)
        {
            var (a, index) = shown[i];
            var b = a.Bounds;
            data.Set($"area.{i}.index", index + 1)
                .Set($"area.{i}.box", string.Create(CultureInfo.InvariantCulture, $"{b.X},{b.Y},{b.Z},{b.SizeX},{b.SizeY},{b.SizeZ}"))
                .Set($"area.{i}.chunks", a.Chunks)
                .Set($"area.{i}.mine", Mine(a, ctx.Caller));
        }
        string text = all.Count == 0
            ? "Kiln Shaper's kept edits hold no areas outside bases."
            : $"Kiln Shaper's kept edits hold {all.Count} area{(all.Count == 1 ? "" : "s")} outside bases; each shows as one extra Flame Altar in the world list."
              + (ctx.Grant.Admin ? "" : $" {visible.Count} of them are yours.")
              + " Release an area you no longer need (/sh release <number>).";
        return Done(text, data);
    }

    internal static IEnumerable<(KeptArea Area, int Index)> Visible(IReadOnlyList<KeptArea> all, OperationContext ctx) =>
        all.Select((a, i) => (a, i)).Where(x => ctx.Grant.Admin || Mine(x.a, ctx.Caller));

    internal static bool Mine(KeptArea a, ShaperCaller caller) =>
        caller.SteamId != 0 && a.Owners.Count > 0 && a.Owners.All(o => o == caller.SteamId);
}

/// <summary><c>release &lt;number&gt;</c>: stops keeping one kept area in the save (Kiln.Build's <c>Release</c>): the
/// ground there goes back to how the game made it at the next restart, unless a base covers it. Players may release
/// areas only their own edits keep; admins any area, or the selection (<c>release selection</c>).</summary>
public sealed class ReleaseOperation(ShaperServices services) : ShaperOperation
{
    /// <inheritdoc/>
    public override string Id => "release";

    /// <inheritdoc/>
    public override string DisplayName => "Release area";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Settings;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.None;

    /// <inheritdoc/>
    public override string Usage => "release <area number|selection>";

    /// <summary>A preview resolves and checks the area exactly as the release would and answers it as a box marker; it never
    /// calls <see cref="IShaperWorld.Release"/>.</summary>
    public override bool SupportsPreview => true;

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (!ctx.World.Available) return No(RefusalCode.Unavailable, ctx.World.WhyUnavailable);
        string? what = ctx.Args.NamedOr("area", 0);
        if (what is null) return No(RefusalCode.BadArguments, "Say which area: its number from /sh kept.");
        CellBox box;
        if (what.Equals("selection", StringComparison.OrdinalIgnoreCase) || what.Equals("here", StringComparison.OrdinalIgnoreCase))
        {
            if (!ctx.Grant.Admin) return No(RefusalCode.NoPermission, "Only admins can release a selection. Pick one of your areas by number.");
            if (ctx.State.Selection is not { } sel) return No(RefusalCode.NoSelection, "Select an area first.");
            box = sel.Bounds;
        }
        else
        {
            if (!int.TryParse(what, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1)
                return No(RefusalCode.BadArguments, "Say which area: its number from /sh kept.");
            var all = services.Kept.Areas();
            if (n > all.Count) return No(RefusalCode.BadArguments, $"There is no area {n}. /sh kept lists them.");
            var area = all[n - 1];
            if (!ctx.Grant.Admin && !KeptOperation.Mine(area, ctx.Caller))
                return No(RefusalCode.NoPermission, "Someone else's edits keep that area. Ask an admin to release it.");
            box = area.Bounds;
        }
        if (ctx.PreviewOnly)
            return Done("Release this saved area? The ground there goes back to how the game made it at the next restart.",
                PreviewMarkers.Box(box, ctx.World, "Release saved area"));
        // review (s8-1218, no size limit): Build.Release takes a box Kiln.Build's calls take (4,194,304 cells, 4,096 a side);
        // a selection, or a kept area recorded from a big edit, goes in such parts.
        long chunks = 0;
        foreach (var part in KilnShaper.Ops.CellIo.KilnParts(box)) chunks += ctx.World.Release(part);
        services.Kept.Forget(box);
        services.Log($"Kiln Shaper: {ctx.Caller.Name} released kept area {box} ({chunks} chunks).");
        return Done("Released. The ground there goes back to how the game made it at the next restart, unless a base covers it. "
                    + "Digging and building there is no longer kept either.",
            new ShaperArgs().Set("chunks", chunks));
    }
}
