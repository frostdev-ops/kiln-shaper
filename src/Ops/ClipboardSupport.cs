using System.Globalization;
using System.Numerics;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Clipboard;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Selections;
using SCellPos = KilnShaper.Core.CellPos;
using SCellBox = KilnShaper.Core.CellBox;
using SPasteMode = KilnShaper.Core.Clipboard.PasteMode;

namespace KilnShaper.Ops;

/// <summary>One player's session clipboard. Owned only by PlayerShaperState, so leaving drops all its references.</summary>
public sealed class ClipboardStore(long maxBytes = ClipboardStore.DefaultMaxBytes)
{
    public const long DefaultMaxBytes = 32L << 20;
    public const int MaxProps = 16_384;
    public CellClipboard? Value { get; private set; }
    public long Bytes { get; private set; }
    public long Revision { get; private set; }
    /// <summary>WorldEdit-style offset from the player's cell to the clipboard's low corner, kept from copy/cut; null for loaded buildings.</summary>
    public SCellPos? Offset { get; private set; }
    public static long Estimate(CellClipboard value) => checked(value.Bounds.Count * 5 + value.Props.Length * 128L);
    public bool TrySet(CellClipboard value, SCellPos? offset = null)
    {
        long bytes = Estimate(value);
        if (value.Bounds.Count > KernelOperation.ReadLimit || value.Props.Length > MaxProps || bytes > maxBytes) return false;
        Value = value; Offset = offset; Bytes = bytes; Revision++;
        return true;
    }
    internal static CellClipboard Get(OperationContext ctx) =>
        (ctx.State.Clipboard as ClipboardStore)?.Value ?? throw new ArgumentException("Copy a selection or load a saved blueprint first.");
    internal static SCellPos? OffsetOf(OperationContext ctx) => (ctx.State.Clipboard as ClipboardStore)?.Offset;
    internal static void Put(OperationContext ctx, CellClipboard value, SCellPos? offset = null)
    {
        var store = ctx.State.Clipboard as ClipboardStore ?? new ClipboardStore();
        if (!store.TrySet(value, offset)) throw new ClipboardLimitException();
        ctx.State.Clipboard = store;
    }
}

internal sealed class ClipboardLimitException : ArgumentException
{
    public ClipboardLimitException() : base("That copied blueprint is too large to keep. Select less or leave objects out.") { }
}

internal static class ClipboardArgs
{
    public static bool Bool(ShaperArgs args, string key, bool fallback)
    {
        string? word = args.Get(key);
        if (word is null) return fallback;
        return word.ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => throw new ArgumentException($"Use yes or no for {key}."),
        };
    }
    public static int Int(string? word, int fallback, int min, int max, string label)
    {
        if (word is null) return fallback;
        if (!int.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
            throw new ArgumentException($"Choose {label} between {min} and {max} whole cells.");
        return value;
    }
    public static SPasteMode Mode(ShaperArgs args) =>
        Bool(args, "merge", args.Items.Any(p => p.Key.StartsWith('#') && p.Value.Equals("merge", StringComparison.OrdinalIgnoreCase)))
            ? SPasteMode.Merge : SPasteMode.Replace;
    public static bool Air(ShaperArgs args, bool fallback = false) =>
        !args.Items.Any(p => p.Key.StartsWith('#') && p.Value.Equals("noair", StringComparison.OrdinalIgnoreCase)) && Bool(args, "air", fallback);
    public static bool Props(OperationContext ctx, out string note)
    {
        bool wanted = !ctx.Args.Items.Any(p => p.Key.StartsWith('#') && p.Value.Equals("noprops", StringComparison.OrdinalIgnoreCase)) && Bool(ctx.Args, "props", true);
        note = wanted && !ctx.Grant.Props ? " Objects were left out: you can't place objects here." : "";
        return wanted && ctx.Grant.Props;
    }
    /// <summary>Paste point. Explicit at/pos (cells) or x/y/z (metres) place the low corner; a bare paste puts a copied
    /// clipboard back at its copy offset from the player's cell (WorldEdit), or its low corner at the player's cell.</summary>
    public static CellPos Target(OperationContext ctx, SCellPos? copyOffset = null)
    {
        CellPos result;
        if ((ctx.Args.Get("at") ?? ctx.Args.Get("pos")) is { } word)
        {
            // at/pos, used by the armed panel tool, are cell coordinates; x/y/z are world metres.
            if (!ShaperArgs.TryParseCell(word, out result)) throw new ArgumentException("Choose a valid paste point.");
        }
        else if (ctx.Args.Has("x") || ctx.Args.Has("y") || ctx.Args.Has("z"))
        {
            if (!ctx.Args.Has("x") || !ctx.Args.Has("y") || !ctx.Args.Has("z") ||
                !ctx.Args.TryGetDouble("x", out var x) || !ctx.Args.TryGetDouble("y", out var y) || !ctx.Args.TryGetDouble("z", out var z) ||
                !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) || Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) > 1e8)
                throw new ArgumentException("Choose a valid paste point.");
            result = ctx.World.CellOf(new(x, y, z));
        }
        else if (ctx.Services?.Players.TryGetPosition(ctx.Caller.Player, out var p) == true)
            result = (ctx.World.CellOf(p).ToCore() + (copyOffset ?? default)).ToKiln();
        else throw new ArgumentException("Choose a paste point in the world first.");
        return (result.ToCore() + Offset(ctx.Args)).ToKiln();
    }
    /// <summary>Low corner of <paramref name="box"/> from the player's cell, or null when the player can't be found.</summary>
    public static SCellPos? CopyOffset(OperationContext ctx, CellBox box) =>
        ctx.Services?.Players.TryGetPosition(ctx.Caller.Player, out var p) == true
            ? checked(new SCellPos(box.X, box.Y, box.Z) - ctx.World.CellOf(p).ToCore()) : null;
    /// <summary>The copy offset after a quarter turn about the player's cell centre, matching CellClipboard.Rotate: (x, z) to (z, -x).</summary>
    public static SCellPos? Turned(SCellPos? offset, SCellBox size, int degrees)
    {
        if (offset is not { } o) return null;
        int turns = (degrees % 360 + 360) % 360 / 90, sx = size.SizeX, sz = size.SizeZ;
        for (int i = 0; i < turns; i++) { o = new(o.Z, o.Y, checked(1 - sx - o.X)); (sx, sz) = (sz, sx); }
        return o;
    }
    /// <summary>The copy offset after a mirror about the player's cell centre, matching CellClipboard.Mirror.</summary>
    public static SCellPos? Mirrored(SCellPos? offset, SCellBox size, MirrorAxis axis) => offset is not { } o ? null : axis switch
    {
        MirrorAxis.EastWest => new(checked(1 - size.SizeX - o.X), o.Y, o.Z),
        MirrorAxis.NorthSouth => new(o.X, o.Y, checked(1 - size.SizeZ - o.Z)),
        _ => new(o.X, checked(1 - size.SizeY - o.Y), o.Z),
    };
    public static SCellPos Offset(ShaperArgs args) => new(
        Int(args.Get("dx"), 0, -4096, 4096, "an east-west offset"),
        Int(args.Get("dy") ?? args.Get("offsetY"), 0, -4096, 4096, "an up-down offset"),
        Int(args.Get("dz"), 0, -4096, 4096, "a north-south offset"));
    public static SCellPos Direction(OperationContext ctx)
    {
        string? word = ctx.Args.Get("direction") ?? ctx.Args.Get("face") ?? ctx.Args.Positional(1);
        ShaperFace face;
        if (word is not null)
        {
            if (!ShaperFaces.TryParse(word, out face)) throw new ArgumentException("Choose east, west, north, south, up or down.");
        }
        else if (ctx.Services?.Players.TryGetAim(ctx.Caller.Player, out _, out var d) == true) face = ShaperFaces.FromDirection(d.X, d.Y, d.Z);
        else face = ShaperFace.East;
        return KilnShaper.Core.Faces.Offset(CellMapping.ToCore(face));
    }
    public static CellBox Union(CellBox a, CellBox b)
    {
        int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y), z = Math.Min(a.Z, b.Z);
        return new(x, y, z, checked(Math.Max(a.End.X, b.End.X) - x), checked(Math.Max(a.End.Y, b.End.Y) - y), checked(Math.Max(a.End.Z, b.End.Z) - z));
    }
    public static CellBox At(CellClipboard clipboard, CellPos at) => new(at.X, at.Y, at.Z, clipboard.Bounds.SizeX, clipboard.Bounds.SizeY, clipboard.Bounds.SizeZ);
    public static void CheckBox(CellBox b)
    {
        if (b.IsEmpty || b.Count > KernelOperation.ReadLimit || b.SizeX > 4096 || b.SizeY > 4096 || b.SizeZ > 4096)
            throw new ClipboardLimitException();
    }
}

internal static class ClipboardProps
{
    public static PlacedProp[] Capture(OperationContext ctx, IPropWorld world, bool enabled)
    {
        if (!enabled || ctx.Selection is not { } selection) return [];
        var result = world.Query(selection.Bounds).Where(p => selection.Contains(ctx.World.CellOf(p.Position)) &&
            (p.Flags & PropFlags.Altar) == 0 && world.Catalogue.Resolve(p.Template.ToString()) is not null).ToArray();
        if (result.Length > ClipboardStore.MaxProps) throw new ClipboardLimitException();
        foreach (var p in result)
            PropScales.Keep(p.Scale, world.ScaleAvailable, "An object stretched unevenly can't be copied or moved. Leave objects out for this selection.",
                "This server can't place objects at a different size, so scaled objects can't be copied or moved. Leave objects out for this selection.");
        return result;
    }
    public static PropRecord Record(OperationContext ctx, PlacedProp p)
    {
        var origin = ctx.World.Origin; double s = ctx.World.CellSize;
        var angles = Angles(p.Rotation);
        return new(p.Template, new((float)((p.Position.X - origin.X) / s), (float)((p.Position.Y - origin.Y) / s), (float)((p.Position.Z - origin.Z) / s)),
            angles.Yaw, angles.Pitch, angles.Roll, IsAsymmetric: true, ItemId: p.ItemId, SourceId: p.Entity.Value,
            Scale: PropScales.Uniform(p.Scale) is { } size && !PropScales.IsNormal(size) ? size : 1);
    }
    public static WorldPosition Position(OperationContext ctx, PropRecord p) => new(
        ctx.World.Origin.X + p.Position.X * ctx.World.CellSize,
        ctx.World.Origin.Y + p.Position.Y * ctx.World.CellSize,
        ctx.World.Origin.Z + p.Position.Z * ctx.World.CellSize);
    public static Quaternion Rotation(PropRecord p) => Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll((float)p.Yaw, (float)p.Pitch, (float)p.Roll));
    internal static (double Yaw, double Pitch, double Roll) Angles(Quaternion rotation)
    {
        if (!float.IsFinite(rotation.LengthSquared()) || rotation.LengthSquared() < 1e-10) throw new ArgumentException("An object has an invalid turn angle.");
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation));
        double pitch = Math.Asin(Math.Clamp(-m.M32, -1, 1));
        return Math.Abs(Math.Cos(pitch)) > 1e-6
            ? (Math.Atan2(m.M31, m.M33), pitch, Math.Atan2(m.M12, m.M22))
            : (Math.Atan2(-m.M13, m.M11), pitch, 0);
    }
    public static CellBox Envelope(OperationContext ctx, CellBox box, IEnumerable<WorldPosition> positions)
    {
        foreach (var p in positions)
        {
            var lo = ctx.World.CellOf(new(p.X - .5, p.Y - .5, p.Z - .5));
            var hi = ctx.World.CellOf(new(p.X + .5, p.Y + .5, p.Z + .5));
            box = ClipboardArgs.Union(box, new(lo.X, lo.Y, lo.Z, checked(hi.X - lo.X + 1), checked(hi.Y - lo.Y + 1), checked(hi.Z - lo.Z + 1)));
        }
        return box;
    }
}
