using System.Globalization;
using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.Operations;

/// <summary>A base for operations: no extra node, no world footprint unless overridden. Abstract, so discovery skips it.</summary>
public abstract class ShaperOperation : IShaperOperation
{
    /// <inheritdoc/>
    public abstract string Id { get; }

    /// <inheritdoc/>
    public abstract string DisplayName { get; }

    /// <inheritdoc/>
    public abstract ShaperTabs Tab { get; }

    /// <inheritdoc/>
    public abstract OperationTraits Traits { get; }

    /// <inheritdoc/>
    public virtual string NameFor(ShaperRequest request, string? language) => OperationText.Name(this, language);

    /// <inheritdoc/>
    public virtual OperationTraits TraitsFor(ShaperRequest request) => Traits;

    /// <inheritdoc/>
    public virtual string? HandOff(ShaperRequest request) => null;

    /// <inheritdoc/>
    public virtual string? PermissionNode => null;

    /// <inheritdoc/>
    public abstract string Usage { get; }

    /// <inheritdoc/>
    public virtual bool SupportsPreview => false;

    /// <inheritdoc/>
    public virtual OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = null;
        return OperationFootprint.None;
    }

    /// <inheritdoc/>
    public abstract Task<OperationOutcome> RunAsync(OperationContext context);

    /// <summary>A finished outcome as a task.</summary>
    protected static Task<OperationOutcome> Done(string text, ShaperArgs? data = null) =>
        Task.FromResult(OperationOutcome.Done(text, data: data));

    /// <summary>A refusal as a task.</summary>
    protected static Task<OperationOutcome> No(RefusalCode code, string text) =>
        Task.FromResult(OperationOutcome.Refused(code, text));
}

/// <summary>Words players read about selections and cells, in a player's language (<c>ops.words.*</c> in locales/en.json). The
/// overloads without a language are English (callers not yet moved onto a player's language).</summary>
public static class ShaperText
{
    /// <summary>"4 × 3 × 2 cells (2 × 1.5 × 1 m), 24 cells".</summary>
    public static string Size(CellBox box, long cells, double cellSize = 0.5) => Size(ShaperLocale.English, box, cells, cellSize);

    /// <summary>"4 × 3 × 2 cells (2 × 1.5 × 1 m), 24 cells", in <paramref name="language"/>; "…, not counted yet" when
    /// <paramref name="cells"/> is null.</summary>
    public static string Size(string? language, CellBox box, long? cells, double cellSize = 0.5)
    {
        var (mx, my, mz) = box.Metres(cellSize);
        return cells is null ? ShaperLocale.In(language, "ops.words.size_uncounted", box.SizeX, box.SizeY, box.SizeZ, mx, my, mz)
            : cells == 1
            ? ShaperLocale.In(language, "ops.words.size_one", box.SizeX, box.SizeY, box.SizeZ, mx, my, mz, cells)
            : ShaperLocale.In(language, "ops.words.size_other", box.SizeX, box.SizeY, box.SizeZ, mx, my, mz, cells);
    }

    /// <summary>"Selection: box, 4 × 3 × 2 cells (...)" or "Nothing selected.".</summary>
    public static string Selection(ISelection? s, double cellSize = 0.5) => Selection(ShaperLocale.English, s, cellSize);

    /// <summary>"Selection: box, 4 × 3 × 2 cells (...)" or "Nothing selected.", in <paramref name="language"/>.</summary>
    public static string Selection(string? language, ISelection? s, double cellSize = 0.5) =>
        s is null ? ShaperLocale.In(language, "ops.words.nothing_selected")
            : ShaperLocale.In(language, "ops.words.selection", Shape(language, s.Shape), Size(language, s.Bounds, s.KnownCells(), cellSize));

    /// <summary>A selection shape as a word inside a sentence ("box", "sphere").</summary>
    public static string Shape(string? language, SelectionShape shape) =>
        ShaperLocale.In(language, "ops.words.shape." + ShapeKey(shape)); // text-keys: ops.words.shape.*

    /// <summary>A selection shape as a name that starts a sentence ("Box", "Sphere").</summary>
    public static string ShapeName(string? language, SelectionShape shape) =>
        ShaperLocale.In(language, "ops.words.shape_name." + ShapeKey(shape)); // text-keys: ops.words.shape_name.*

    private static string ShapeKey(SelectionShape shape) => shape switch
    {
        SelectionShape.Cuboid => "box",
        SelectionShape.Ellipsoid => "sphere",
        SelectionShape.Cylinder => "cylinder",
        SelectionShape.PolygonPrism => "outline",
        SelectionShape.Curve => "curve",
        _ => "unknown",
    };

    /// <summary>"x, y, z".</summary>
    public static string Cell(CellPos c) => string.Create(CultureInfo.InvariantCulture, $"{c.X}, {c.Y}, {c.Z}");

    /// <summary>A face's keyword, as players type it and the protocol carries it (<c>face=west</c>): not a text.</summary>
    public static string Face(ShaperFace f) => f switch
    {
        ShaperFace.West => "west",
        ShaperFace.East => "east",
        ShaperFace.Down => "down",
        ShaperFace.Up => "up",
        ShaperFace.North => "north",
        _ => "south",
    };

    /// <summary>A face's name for players inside a sentence, in <paramref name="language"/> ("west").</summary>
    public static string FaceWord(string? language, ShaperFace f) =>
        ShaperLocale.In(language, "ops.words.face." + Face(f)); // text-keys: ops.words.face.*

    /// <summary>A warning when <paramref name="s"/> is larger than the grant allows at once, else "".</summary>
    public static string OverLimit(ISelection? s, ShaperGrant grant) => OverLimit(ShaperLocale.English, s, grant);

    /// <summary>A warning when <paramref name="s"/> is larger than the grant allows at once, else "" (also while its cells aren't
    /// counted), in <paramref name="language"/>.</summary>
    public static string OverLimit(string? language, ISelection? s, ShaperGrant grant) =>
        s is not null && grant.MaxCells > 0 && s.KnownCells() > grant.MaxCells
            ? " " + ShaperLocale.In(language, "ops.words.over_limit", grant.MaxCells)
            : "";

    /// <summary>Where <paramref name="s"/> starts, as players type it for <c>//paste</c>, after another sentence of a typed command's
    /// answer; else "" (also past the edge of the world, where nothing can be pasted).</summary>
    public static string PasteSpot(OperationContext ctx, ISelection s) =>
        ctx.Caller.FromCommand && !ctx.PastTheEdge(s) ? " " + ShaperLocale.In(ctx.Language, "ops.words.paste_spot_typed", ShaperArgs.FormatCell(s.Bounds.Min)) : "";
}

/// <summary>An operation's name and usage for players, in their language: <c>ops.&lt;id&gt;.name</c> and
/// <c>ops.&lt;id&gt;.usage</c> in locales/en.json (an id's dashes and dots are underscores in the key). The key speaks for the
/// operation only while its English is the operation's own <see cref="IShaperOperation.DisplayName"/> /
/// <see cref="IShaperOperation.Usage"/>: an operation en.json doesn't know (or knows by older words) keeps its own English.</summary>
public static class OperationText
{
    /// <summary>The key part of an operation id (<c>prop-move</c>: <c>prop_move</c>).</summary>
    public static string KeyOf(string id) => id.Replace('-', '_').Replace('.', '_');

    /// <summary>The operation's name ("Fill", "Corner 1") in <paramref name="language"/>.</summary>
    public static string Name(IShaperOperation op, string? language)
    {
        string key = "ops." + KeyOf(op.Id) + ".name";
        return ShaperLocale.In(ShaperLocale.English, key) == op.DisplayName // text-keys: ops.*.name
            ? ShaperLocale.In(language, key) // text-keys: ops.*.name
            : op.DisplayName;
    }

    /// <summary>The operation's one-line usage for <c>/sh help</c> ("set &lt;material&gt;") in <paramref name="language"/>.</summary>
    public static string Usage(IShaperOperation op, string? language)
    {
        string key = "ops." + KeyOf(op.Id) + ".usage";
        return ShaperLocale.In(ShaperLocale.English, key) == op.Usage // text-keys: ops.*.usage
            ? ShaperLocale.In(language, key) // text-keys: ops.*.usage
            : op.Usage;
    }

    /// <summary>An exception's words for a player in <paramref name="language"/>: the text core put on it
    /// (<see cref="Core.Texts.TextErrors"/>) in that language, any other exception's message as it is.</summary>
    public static string Error(string? language, Exception e) =>
        Core.Texts.TextErrors.TextOf(e) is { } text ? ShaperLocale.ResolveIn(language, text) : e.Message;
}

/// <summary>Reading cells, counts and directions from a request's arguments.</summary>
public static class OperationArgs
{
    /// <summary>Whether the request's cell is one the player clicked or aimed at (<c>pos=</c>, a sweep's <c>points=</c>), not one they
    /// typed or stand in. Only a click starts a new area when it is far from the rest (<see cref="Selections.AreaShapes.TooFar(CellPos, CellPos, double)"/>).</summary>
    public static bool Clicked(OperationContext ctx) =>
        !ctx.Caller.FromCommand && (ctx.Args.Has("pos") || ctx.Args.Has(Selections.CurveSelections.PointsKey));

    /// <summary>The cell a request names, in the words <c>paste</c> takes too: <c>pos=x,y,z</c> or <c>at=x,y,z</c> in cells,
    /// <c>x= y= z=</c> in world metres; or three whole numbers, or one <c>x,y,z</c> word, after the first
    /// <paramref name="start"/> words. Null when none is given; <paramref name="bad"/> when what is given is not a place: the
    /// caller must say so, never take the player's own cell instead.</summary>
    public static CellPos? Cell(OperationContext ctx, out bool bad, int start = 0)
    {
        var args = ctx.Args;
        bad = false;
        if ((args.Get("at") ?? args.Get("pos")) is { } pos)
        {
            if (ShaperArgs.TryParseCell(pos, out var c)) return c;
            bad = true;
            return null;
        }
        if (NamesMetres(args))
        {
            if (Metres(args, out var at)) return ctx.World.CellOf(at);
            bad = true;
            return null;
        }
        int n = args.PositionalCount - start;
        if (n <= 0) return null;
        if (n == 1 && ShaperArgs.TryParseCell(args.Positional(start)!, out var one)) return one;
        if (n == 3 && int.TryParse(args.Positional(start), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
            int.TryParse(args.Positional(start + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) &&
            int.TryParse(args.Positional(start + 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int z))
            return new CellPos(x, y, z);
        bad = true;
        return null;
    }

    /// <summary>Whether a request names a place by a key: <c>pos=</c>, <c>at=</c> or any of <c>x= y= z=</c>.</summary>
    public static bool NamesPlace(ShaperArgs args) => args.Has("pos") || args.Has("at") || NamesMetres(args);

    /// <summary>Whether a request has any of <c>x= y= z=</c>.</summary>
    public static bool NamesMetres(ShaperArgs args) => args.Has("x") || args.Has("y") || args.Has("z");

    /// <summary>The place in <c>x= y= z=</c>, in world metres; false unless all three are there and usable.</summary>
    public static bool Metres(ShaperArgs args, out WorldPosition at)
    {
        at = default;
        if (!args.Has("x") || !args.Has("y") || !args.Has("z") ||
            !args.TryGetDouble("x", out double x) || !args.TryGetDouble("y", out double y) || !args.TryGetDouble("z", out double z) ||
            !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) || Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) > 1e8)
            return false;
        at = new(x, y, z);
        return true;
    }

    /// <summary>A whole number from <c>key</c> or positional <paramref name="index"/>, else <paramref name="fallback"/>;
    /// false when it is given but not a whole number in range.</summary>
    public static bool Count(ShaperArgs args, string key, int index, int fallback, int min, int max, out int value)
    {
        value = fallback;
        var s = args.NamedOr(key, index);
        if (s is null) return true;
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
    }

    /// <summary>The direction a request names (<c>face=</c> or positional <paramref name="index"/>: up, down, north, south,
    /// east, west, or their letters), else where the player looks; null when neither is known.
    /// <paramref name="all"/> is set for "all".</summary>
    public static ShaperFace? Direction(OperationContext ctx, int index, out bool all, out bool bad)
    {
        all = bad = false;
        var word = ctx.Args.NamedOr("face", index);
        if (word is not null)
        {
            if (word.Equals("all", StringComparison.OrdinalIgnoreCase)) { all = true; return null; }
            if (word.Equals("me", StringComparison.OrdinalIgnoreCase) || word.Equals("look", StringComparison.OrdinalIgnoreCase))
                word = null;
            else if (ShaperFaces.TryParse(word, out var f)) return f;
            else { bad = true; return null; }
        }
        if (ctx.Services?.Players is { } players && players.TryGetAim(ctx.Caller.Player, out _, out var dir))
            return ShaperFaces.FromDirection(dir.X, dir.Y, dir.Z);
        return null;
    }
}

/// <summary>Paging for results that list things, so every reply fits <see cref="ShaperProtocol.MaxArgs"/>: the request may
/// carry <c>offset</c> and <c>limit</c>; the result carries <c>offset</c>, <c>next</c> (the next page's offset, or -1),
/// and <c>more</c> (1 while rows follow).</summary>
public static class ResultPages
{
    /// <summary>The page a request asks for: offset 0..<paramref name="total"/>, limit 1..<paramref name="maxRows"/>.</summary>
    public static (int Offset, int Limit) Read(ShaperArgs args, int maxRows, int total)
    {
        int offset = Math.Clamp(args.GetInt("offset"), 0, Math.Max(0, total));
        int limit = args.Has("limit") ? Math.Clamp(args.GetInt("limit"), 1, maxRows) : maxRows;
        return (offset, limit);
    }

    /// <summary>Writes where this page ends.</summary>
    public static ShaperArgs Mark(ShaperArgs data, int offset, int shown, int total)
    {
        bool more = offset + shown < total;
        return data.Set("offset", offset).Set("next", more ? offset + shown : -1).Set("more", more ? 1 : 0);
    }
}

/// <summary>Marker-only preview results (M3's <see cref="Panel.ShaperPreviewKeys"/>): server world metres, the centre for
/// a box.</summary>
public static class PreviewMarkers
{
    /// <summary><c>preview=box</c> around <paramref name="box"/>, with an optional label.</summary>
    public static ShaperArgs Box(CellBox box, IShaperWorld world, string name = "", ShaperArgs? into = null)
    {
        double s = world.CellSize > 0 ? world.CellSize : 0.5;
        var o = world.Origin;
        var d = into ?? new ShaperArgs();
        d.Set(Panel.ShaperPreviewKeys.Marker, "box")
            .Set(Panel.ShaperPreviewKeys.X, o.X + (box.X + box.SizeX / 2.0) * s)
            .Set(Panel.ShaperPreviewKeys.Y, o.Y + (box.Y + box.SizeY / 2.0) * s)
            .Set(Panel.ShaperPreviewKeys.Z, o.Z + (box.Z + box.SizeZ / 2.0) * s)
            .Set(Panel.ShaperPreviewKeys.SizeX, box.SizeX * s)
            .Set(Panel.ShaperPreviewKeys.SizeY, box.SizeY * s)
            .Set(Panel.ShaperPreviewKeys.SizeZ, box.SizeZ * s);
        if (name.Length > 0) d.Set(Panel.ShaperPreviewKeys.Name, name);
        return d;
    }
}
