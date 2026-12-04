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

/// <summary>Words players read about selections and cells.</summary>
public static class ShaperText
{
    /// <summary>"4 × 3 × 2 cells (2 × 1.5 × 1 m), 24 cells".</summary>
    public static string Size(CellBox box, long cells, double cellSize = 0.5)
    {
        var (mx, my, mz) = box.Metres(cellSize);
        return string.Create(CultureInfo.InvariantCulture,
            $"{box.SizeX} × {box.SizeY} × {box.SizeZ} cells ({M(mx)} × {M(my)} × {M(mz)} m), {cells:N0} cell{(cells == 1 ? "" : "s")}");
    }

    /// <summary>"Selection: box, 4 × 3 × 2 cells (...)" or "Nothing selected.".</summary>
    public static string Selection(ISelection? s, double cellSize = 0.5) =>
        s is null ? "Nothing selected." : $"Selection: {SelectionFactory.Describe(s.Shape).ToLowerInvariant()}, {Size(s.Bounds, s.CellCount, cellSize)}.";

    /// <summary>"x, y, z".</summary>
    public static string Cell(CellPos c) => string.Create(CultureInfo.InvariantCulture, $"{c.X}, {c.Y}, {c.Z}");

    /// <summary>A face's name for players.</summary>
    public static string Face(ShaperFace f) => f switch
    {
        ShaperFace.West => "west",
        ShaperFace.East => "east",
        ShaperFace.Down => "down",
        ShaperFace.Up => "up",
        ShaperFace.North => "north",
        _ => "south",
    };

    /// <summary>A warning when <paramref name="s"/> is larger than the grant allows at once, else "".</summary>
    public static string OverLimit(ISelection? s, ShaperGrant grant) =>
        s is not null && grant.MaxCells > 0 && s.CellCount > grant.MaxCells
            ? string.Create(CultureInfo.InvariantCulture, $" That's more than you can change at once ({grant.MaxCells:N0} cells).")
            : "";

    private static string M(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>Reading cells, counts and directions from a request's arguments.</summary>
public static class OperationArgs
{
    /// <summary>The cell a request names: <c>pos=x,y,z</c>, or three whole numbers, or one <c>x,y,z</c> word; null when
    /// none is given; <paramref name="bad"/> when what is given is not a cell.</summary>
    public static CellPos? Cell(ShaperArgs args, out bool bad)
    {
        bad = false;
        if (args.Get("pos") is { } pos)
        {
            if (ShaperArgs.TryParseCell(pos, out var c)) return c;
            bad = true;
            return null;
        }
        int n = args.PositionalCount;
        if (n == 0) return null;
        if (n == 1 && ShaperArgs.TryParseCell(args.Positional(0)!, out var one)) return one;
        if (n == 3 && int.TryParse(args.Positional(0), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
            int.TryParse(args.Positional(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) &&
            int.TryParse(args.Positional(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int z))
            return new CellPos(x, y, z);
        bad = true;
        return null;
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
