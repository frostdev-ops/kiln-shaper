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
            ? ShaperLocale.In(ctx.Language, "ops.kept.none")
            : (all.Count == 1 ? ShaperLocale.In(ctx.Language, "ops.kept.areas_one", all.Count) : ShaperLocale.In(ctx.Language, "ops.kept.areas_other", all.Count))
              + (ctx.Grant.Admin ? "" : " " + ShaperLocale.In(ctx.Language, "ops.kept.yours", visible.Count))
              + " " + ShaperLocale.In(ctx.Language, "ops.kept.release_hint");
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
        if (!ctx.World.Available) return No(RefusalCode.Unavailable, ctx.World.WhyUnavailableIn(ctx.Language));
        string? what = ctx.Args.NamedOr("area", 0);
        if (what is null) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.release.which"));
        CellBox box;
        if (what.Equals("selection", StringComparison.OrdinalIgnoreCase) || what.Equals("here", StringComparison.OrdinalIgnoreCase))
        {
            if (!ctx.Grant.Admin) return No(RefusalCode.NoPermission, ShaperLocale.In(ctx.Language, "ops.release.selection_admins_only"));
            if (ctx.State.Selection is not { } sel) return No(RefusalCode.NoSelection, ShaperLocale.In(ctx.Language, "errors.select_first"));
            box = sel.Bounds;
        }
        else
        {
            if (!int.TryParse(what, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1)
                return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.release.which"));
            var all = services.Kept.Areas();
            if (n > all.Count) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.release.no_such_area", n));
            var area = all[n - 1];
            if (!ctx.Grant.Admin && !KeptOperation.Mine(area, ctx.Caller))
                return No(RefusalCode.NoPermission, ShaperLocale.In(ctx.Language, "ops.release.not_yours"));
            box = area.Bounds;
        }
        if (ctx.PreviewOnly)
            return Done(ShaperLocale.In(ctx.Language, "ops.release.confirm"),
                PreviewMarkers.Box(box, ctx.World, ShaperLocale.In(ctx.Language, "ops.release.marker")));
        // review (s8-1218, no size limit): Build.Release takes a box Kiln.Build's calls take (4,194,304 cells, 4,096 a side);
        // a selection, or a kept area recorded from a big edit, goes in such parts.
        long chunks = 0;
        foreach (var part in KilnShaper.Ops.CellIo.KilnParts(box)) chunks += ctx.World.Release(part);
        services.Kept.Forget(box);
        services.Log($"Kiln Shaper: {ctx.Caller.Name} released kept area {box} ({chunks} chunks).");
        return Done(ShaperLocale.In(ctx.Language, "ops.release.done"),
            new ShaperArgs().Set("chunks", chunks));
    }
}
