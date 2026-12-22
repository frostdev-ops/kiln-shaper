using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Kiln;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.Operations;

/// <summary><c>kept</c>: the areas Shaper's kept edits hold in the save (each one shows as one extra Flame Altar in the
/// world list), for the Settings tab: <c>count</c>, then <c>area.N.box</c> (x,y,z,sx,sy,sz in cells), <c>area.N.chunks</c>,
/// <c>area.N.mine</c>. Admins see every area, others their own. A typed <c>/sh kept</c> also lists the numbers and where
/// each area is, since <c>release</c> asks for one.</summary>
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
        SeenAreas.Of(ctx.State).List(shown);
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
        // The panel draws the rows from the data; a typed command only has the text.
        if (ctx.Caller.FromCommand && shown.Count > 0)
        {
            text += " " + string.Join(", ", shown.Select(s => Row(s.Area, s.Index + 1, ctx))) + ".";
            int next = offset + shown.Count;
            if (next < visible.Count) text += " " + ShaperLocale.In(ctx.Language, "ops.kept.more", visible.Count - next, next);
        }
        return Done(text, data);
    }

    // "2: 5 parts (about 120 m north)": the area's number, its size and the way to its nearest part.
    private string Row(KeptArea a, int number, OperationContext ctx)
    {
        string row = a.Chunks == 1 ? ShaperLocale.In(ctx.Language, "ops.kept.row_one", number, a.Chunks)
            : ShaperLocale.In(ctx.Language, "ops.kept.row_other", number, a.Chunks);
        if (a.Parts.Count == 0 || !services.Players.TryGetPosition(ctx.Caller.Player, out var at)) return row;
        var (metres, x, y, z) = a.Parts.Select(p => Away(p, ctx.World, at)).MinBy(d => d.Metres);
        return metres < 2 ? ShaperLocale.In(ctx.Language, "errors.protected.here", row)
            : ShaperLocale.In(ctx.Language, "errors.protected.where", row, Math.Round(metres),
                ShaperLocale.In(ctx.Language, "errors.protected.dir." + RequestPipeline.Direction(x, y, z))); // text-keys: errors.protected.dir.*
    }

    // How far a part's nearest side is from the player, and which way (east, up, north).
    private static (double Metres, double X, double Y, double Z) Away(CellBox part, IShaperWorld world, WorldPosition at)
    {
        var lo = world.CornerOf(part.Min);
        var hi = world.CornerOf(part.End);
        double x = Math.Clamp(at.X, lo.X, hi.X) - at.X, y = Math.Clamp(at.Y, lo.Y, hi.Y) - at.Y, z = Math.Clamp(at.Z, lo.Z, hi.Z) - at.Z;
        return (Math.Sqrt(x * x + y * y + z * z), x, y, z);
    }

    internal static IEnumerable<(KeptArea Area, int Index)> Visible(IReadOnlyList<KeptArea> all, OperationContext ctx) =>
        all.Select((a, i) => (a, i)).Where(x => ctx.Grant.Admin || Mine(x.a, ctx.Caller));

    internal static bool Mine(KeptArea a, ShaperCaller caller) =>
        caller.SteamId != 0 && a.Owners.Count > 0 && a.Owners.All(o => o == caller.SteamId);
}

/// <summary>Which area each number meant when the player last saw it, in the list or in a release's preview. The numbers
/// follow the areas' sizes, so any edit can give an area's number to another one; a release goes by what the player saw.
/// Kept with the player's state for the session.</summary>
internal sealed class SeenAreas
{
    private const string StateKey = "kept.seen";
    private readonly Dictionary<int, KeptArea> byNumber = [];

    public static SeenAreas Of(PlayerShaperState state)
    {
        if (state.Extra.TryGetValue(StateKey, out var held) && held is SeenAreas seen) return seen;
        seen = new SeenAreas();
        state.Extra[StateKey] = seen;
        return seen;
    }

    /// <summary>The player was shown these in the list. A number from another page keeps its meaning.</summary>
    public void List(IEnumerable<(KeptArea Area, int Index)> shown)
    {
        foreach (var (area, index) in shown) Show(index + 1, area);
    }

    /// <summary>The player was shown this area under <paramref name="number"/>.</summary>
    public void Show(int number, KeptArea area) => byNumber[number] = area;

    /// <summary>Whether the player was ever shown an area under <paramref name="number"/>.</summary>
    public bool Knows(int number) => byNumber.ContainsKey(number);

    /// <summary>The area <paramref name="number"/> means to the player: the one they saw under it, wherever it is in
    /// <paramref name="all"/> now, or the one that has it now when they never saw that number (<see cref="Knows"/>). Null when
    /// what they saw changed (<paramref name="changed"/>) or there is no such number. A preview (<paramref name="preview"/>)
    /// shows the area again, so one that only grew or shrank is still found.</summary>
    public KeptArea? Find(int number, IReadOnlyList<KeptArea> all, bool preview, out bool changed)
    {
        changed = false;
        if (!byNumber.TryGetValue(number, out var was)) return number <= all.Count ? all[number - 1] : null;
        if (all.FirstOrDefault(a => Same(a, was)) is { } same) return same;
        if (preview && all.FirstOrDefault(a => a.Parts.Any(p => was.Parts.Any(w => BoxMath.Overlaps(p, w)))) is { } grown) return grown;
        changed = true;
        return null;
    }

    /// <summary>What a preview's answer calls the area it showed (<see cref="Panel.ShaperPreviewKeys.Token"/>), and what the
    /// panel's Enter sends back: exactly these chunks edited by exactly these players, whatever the list says meanwhile.</summary>
    public static string Token(KeptArea area)
    {
        var numbers = new List<long>(area.Parts.Count * 3 + area.Owners.Count);
        foreach (var p in area.Parts) numbers.AddRange([p.X, p.Y, p.Z]);
        foreach (ulong owner in area.Owners) numbers.Add(unchecked((long)owner));
        return Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(numbers))), 0, 16);
    }

    private static bool Same(KeptArea a, KeptArea b) =>
        ReferenceEquals(a, b) || a.Bounds == b.Bounds && a.Parts.SequenceEqual(b.Parts) && a.Owners.SequenceEqual(b.Owners);
}

/// <summary><c>release &lt;number&gt;</c>: stops keeping one kept area in the save (Kiln.Build's <c>Release</c>): the
/// ground there goes back to how the game made it at the next restart, unless a base covers it. Exactly the area's own
/// chunks go, never what else lies inside its bounds. Players may release areas only their own edits keep; admins any area,
/// or the selection (<c>release selection</c>: every kept chunk it touches). A protected zone, a Flame Altar or a chest with items there
/// stops it, as it stops an edit.</summary>
public sealed class ReleaseOperation(ShaperServices services) : ShaperOperation
{
    /// <inheritdoc/>
    public override string Id => "release";

    /// <inheritdoc/>
    public override string DisplayName => "Release a kept area";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Settings;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.None;

    /// <inheritdoc/>
    public override string Usage => "release <area number|selection>";

    /// <summary>A preview resolves and checks the area exactly as the release would and shows the chunks that would go; it
    /// never calls <see cref="IShaperWorld.Release"/>.</summary>
    public override bool SupportsPreview => true;

    /// <inheritdoc/>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        string language = ctx.Language;
        if (!ctx.World.Available) return OperationOutcome.Refused(RefusalCode.Unavailable, ctx.World.WhyUnavailableIn(language));
        string? what = ctx.Args.NamedOr("area", 0);
        if (what is null) return Which(language);
        CellBox bounds;
        IEnumerable<CellBox> boxes; // what Kiln is given
        IReadOnlyList<CellBox> chunkBoxes; // the whole chunks that go
        bool selection = what.Equals("selection", StringComparison.OrdinalIgnoreCase) || what.Equals("here", StringComparison.OrdinalIgnoreCase);
        if (selection)
        {
            if (!ctx.Grant.Admin) return OperationOutcome.Refused(RefusalCode.NoPermission, ShaperLocale.In(language, "ops.release.selection_admins_only"));
            if (ctx.State.Selection is not { } sel) return OperationOutcome.Refused(RefusalCode.NoSelection, ShaperLocale.In(language, "errors.select_first"));
            bounds = sel.Bounds;
            boxes = CellIo.KilnParts(bounds);
            chunkBoxes = Merged([.. services.Kept.Areas().SelectMany(a => a.Parts).Where(p => BoxMath.Overlaps(p, sel.Bounds))]);
            if (await SomethingInTheWay() is { } no) return no;
            if (ctx.PreviewOnly)
                return OperationOutcome.Done(ShaperLocale.In(language, "ops.release.confirm"),
                    data: PreviewMarkers.Box(bounds, ctx.World, ShaperLocale.In(language, "ops.release.marker")));
        }
        else
        {
            if (!int.TryParse(what, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1) return Which(language);
            var seen = SeenAreas.Of(ctx.State);
            var all = services.Kept.Areas();
            // Enter on a preview releases what that preview showed; a typed number what the player saw under it.
            string? token = ctx.PreviewOnly ? null : ctx.Args.Get(Panel.ShaperPreviewKeys.Token);
            bool changed = token is not null;
            var area = token is not null ? all.FirstOrDefault(a => SeenAreas.Token(a) == token) : seen.Find(n, all, ctx.PreviewOnly, out changed);
            if (area is null)
                return changed ? OperationOutcome.Refused(RefusalCode.Nothing, ShaperLocale.In(language, "ops.release.changed"))
                    : OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(language, "ops.release.no_such_area", n));
            if (!ctx.Grant.Admin && !KeptOperation.Mine(area, ctx.Caller))
                return OperationOutcome.Refused(RefusalCode.NoPermission, ShaperLocale.In(language, "ops.release.not_yours"));
            boxes = chunkBoxes = Merged(area.Parts);
            if (await SomethingInTheWay() is { } no) return no;
            if (ctx.PreviewOnly)
            {
                seen.Show(n, area);
                return OperationOutcome.Done(ShaperLocale.In(language, "ops.release.confirm"),
                    data: Shown(ctx, area).Set(Panel.ShaperPreviewKeys.Token, SeenAreas.Token(area)));
            }
            // The numbers move with every edit and there is no undo, so a number means nothing before the player saw it.
            if (token is null && !seen.Knows(n))
                return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(language, "ops.release.look_first"));
            bounds = area.Bounds;
        }
        // Kiln.Build looks through every kept chunk for each box, so a big area goes over several ticks. What was released
        // is forgotten in the same tick: an edit there in between is kept anew. An area is finished even when the player leaves;
        // a selection can be any size, so a cancel stops it.
        long chunks = 0;
        bool whole = false;
        var pacer = new CellIo.Pacer(ctx, int.MaxValue, throwOnCancel: false);
        try
        {
            foreach (var box in boxes)
            {
                await pacer.Step();
                if (selection && ctx.Cancel.IsCancellationRequested)
                    return OperationOutcome.Refused(RefusalCode.Failed, chunks == 0 ? ShaperLocale.In(language, "errors.canceled_nothing_changed") : Partly());
                if (!ctx.World.Available)
                    return OperationOutcome.Refused(RefusalCode.Unavailable, (chunks == 0 ? "" : Partly() + " ") + ctx.World.WhyUnavailableIn(language));
                chunks += ctx.World.Release(box);
                services.Kept.Forget(box);
            }
            whole = true;
        }
        finally
        {
            // There is no undo: the log always has what went, also when it stopped partway.
            if (whole || chunks > 0)
                services.Log($"Kiln Shaper: {ctx.Caller.Name} released {(whole ? "" : "part of ")}kept area {bounds} ({chunks} chunks).");
        }
        return OperationOutcome.Done(ShaperLocale.In(language, "ops.release.done"), data: new ShaperArgs().Set("chunks", chunks));

        string Partly() => ShaperLocale.In(language, "ops.release.stopped");

        // Released ground changes at the next restart, so a zone stops it like an edit there; Kiln's Release asks no zone. So does a
        // full chest or a Flame Altar in a part that goes, or right on top of it (Kiln's own boxes are no objects). The card has no
        // "include protected" switch: an admin types -p, or takes the card's second step after this refusal.
        async Task<OperationOutcome?> SomethingInTheWay()
        {
            if (chunkBoxes.Count == 0 || ctx.Grant.Admin && (ctx.Request.Flags & RequestFlags.IncludeProtected) != 0) return null;
            var pace = new CellIo.Pacer(ctx, int.MaxValue);
            // One search around them all: Kiln goes through every loaded object each time.
            var near = services.Guard.ProtectedIn(OnTop.WithTop(chunkBoxes.Aggregate(BoxMath.Union)), language);
            var there = new HashSet<GuardedObject>();
            foreach (var box in chunkBoxes)
            {
                await pace.Step();
                if (services.Guard.ZoneDenying(ctx.Caller.Player, box, null, language) is { } name)
                    return RequestPipeline.InTheWay(ctx.Grant, typed: true, language, name);
                there.UnionWith(near.Where(o => o.Entity.IsNone || OnTop.InOrOn(o, box, ctx.World)));
            }
            return there.Count == 0 ? null : RequestPipeline.ObjectsInTheWay(services, ctx.Caller.Player, ctx.Grant, typed: true, language, [.. there]);
        }
    }

    private static OperationOutcome Which(string language) =>
        OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(language, "ops.release.which"));

    // The chunks as red faces, and the label: around the area when it fills its bounds, else on its middle chunk, so no frame
    // goes around ground that stays.
    private ShaperArgs Shown(OperationContext ctx, KeptArea area)
    {
        int budget = Math.Clamp(services.Settings.PreviewFaces, 100, Preview.SurfacePreview.FaceLimit);
        ProposedSurface.Send(ctx, ProposedSurface.Build(ProposedSurface.Thin(new() { [PreviewKind.Removed] = Faces(area.Parts) }, budget),
            ctx.Request.Id, ctx.World.CellSize * services.Kept.ChunkCells, ctx.World.Origin));
        string name = ShaperLocale.In(ctx.Language, "ops.release.marker");
        if (area.Parts.Sum(p => p.Count) == area.Bounds.Count) return PreviewMarkers.Box(area.Bounds, ctx.World, name);
        var b = area.Bounds;
        var middle = area.Parts.MinBy(p => Off(p.X, p.SizeX, b.X, b.SizeX) + Off(p.Y, p.SizeY, b.Y, b.SizeY) + Off(p.Z, p.SizeZ, b.Z, b.SizeZ));
        return PreviewMarkers.Box(middle, ctx.World, name);

        // Twice the distance between two middles along one axis.
        static long Off(int at, int size, int from, int length) => Math.Abs(2L * at + size - (2L * from + length));
    }

    // A chunk's neighbours in BuildFaceDirection's order.
    private static readonly CellPos[] Around = [new(-1, 0, 0), new(1, 0, 0), new(0, -1, 0), new(0, 1, 0), new(0, 0, -1), new(0, 0, 1)];

    // The outside of the chunks, one face per chunk side: the page's cells are chunks (its cell size says so).
    private List<BuildSurfaceFace> Faces(IReadOnlyList<CellBox> parts)
    {
        int n = services.Kept.ChunkCells;
        var chunks = new HashSet<CellPos>();
        foreach (var p in parts)
            for (int z = p.Z / n; z < p.End.Z / n; z++)
            for (int y = p.Y / n; y < p.End.Y / n; y++)
            for (int x = p.X / n; x < p.End.X / n; x++)
                chunks.Add(new CellPos(x, y, z));
        var faces = new List<BuildSurfaceFace>();
        foreach (var c in chunks.OrderBy(c => c.Z).ThenBy(c => c.Y).ThenBy(c => c.X))
            for (int d = 0; d < Around.Length; d++)
                if (!chunks.Contains(c + Around[d]))
                    faces.Add(new BuildSurfaceFace(c, (BuildFaceDirection)d, 1, BuildBlockKind.Terrain));
        return faces;
    }

    /// <summary>The same cells in fewer boxes, each one Kiln.Build's <c>Release</c> takes (at most
    /// <see cref="CellIo.KilnBoxCells"/> cells and <see cref="CellIo.KilnAxisCells"/> a side): neighbours joined along x, then
    /// y, then z.</summary>
    internal static IReadOnlyList<CellBox> Merged(IReadOnlyList<CellBox> parts)
    {
        var boxes = Join(parts.OrderBy(p => (p.Z, p.SizeZ, p.Y, p.SizeY, p.X)), (a, b) =>
            (a.Y, a.Z, a.SizeY, a.SizeZ, a.End.X) == (b.Y, b.Z, b.SizeY, b.SizeZ, b.X) ? a with { SizeX = a.SizeX + b.SizeX } : null);
        boxes = Join(boxes.OrderBy(p => (p.Z, p.SizeZ, p.X, p.SizeX, p.Y)), (a, b) =>
            (a.X, a.Z, a.SizeX, a.SizeZ, a.End.Y) == (b.X, b.Z, b.SizeX, b.SizeZ, b.Y) ? a with { SizeY = a.SizeY + b.SizeY } : null);
        return Join(boxes.OrderBy(p => (p.X, p.SizeX, p.Y, p.SizeY, p.Z)), (a, b) =>
            (a.X, a.Y, a.SizeX, a.SizeY, a.End.Z) == (b.X, b.Y, b.SizeX, b.SizeY, b.Z) ? a with { SizeZ = a.SizeZ + b.SizeZ } : null);
    }

    private static List<CellBox> Join(IEnumerable<CellBox> sorted, Func<CellBox, CellBox, CellBox?> joined)
    {
        var result = new List<CellBox>();
        foreach (var box in sorted)
        {
            if (result.Count > 0 && joined(result[^1], box) is { } both && both.Count <= CellIo.KilnBoxCells &&
                Math.Max(both.SizeX, Math.Max(both.SizeY, both.SizeZ)) <= CellIo.KilnAxisCells) result[^1] = both;
            else result.Add(box);
        }
        return result;
    }
}
