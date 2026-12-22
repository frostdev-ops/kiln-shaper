using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Selections;
using KilnShaper.Site;
using SCellPos = KilnShaper.Core.CellPos;
using SCellBox = KilnShaper.Core.CellBox;
using SPasteMode = KilnShaper.Core.Clipboard.PasteMode;

namespace KilnShaper.Ops;

/// <summary>One player's session clipboard. Owned only by PlayerShaperState, so leaving drops all its references.</summary>
public sealed class ClipboardStore(long maxBytes = long.MaxValue)
{
    public CellClipboard? Value { get; private set; }
    public long Bytes { get; private set; }
    public long Revision { get; private set; }
    /// <summary>WorldEdit-style offset from the player's cell to the clipboard's low corner, kept from copy/cut; null for loaded buildings.</summary>
    public SCellPos? Offset { get; private set; }
    public static long Estimate(CellClipboard value) => checked(value.Bounds.Count * 5 + value.Props.Length * 128L);
    public bool TrySet(CellClipboard value, SCellPos? offset = null)
    {
        long bytes = Estimate(value);
        // s8-1218: no size cap by default (the owner: copy memory may grow with the copy); a store made with a byte budget keeps it.
        if (bytes > maxBytes) return false;
        Value = value; Offset = offset; Bytes = bytes; Revision++;
        return true;
    }
    internal static CellClipboard Get(OperationContext ctx) =>
        (ctx.State.Clipboard as ClipboardStore)?.Value ?? throw new TextArgumentException(TextRef.Of("ops.clipboard.empty"));
    internal static SCellPos? OffsetOf(OperationContext ctx) => (ctx.State.Clipboard as ClipboardStore)?.Offset;
    internal static void Put(OperationContext ctx, CellClipboard value, SCellPos? offset = null)
    {
        var store = ctx.State.Clipboard as ClipboardStore ?? new ClipboardStore();
        if (!store.TrySet(value, offset)) throw new ClipboardLimitException();
        ctx.State.Clipboard = store;
    }
}

/// <summary>A bad argument whose words for the player are a key (<see cref="Text"/>), made words in the asking player's
/// language where the refusal is answered (<see cref="Words"/>); its <see cref="Exception.Message"/> is the English, for
/// logs.</summary>
internal class TextArgumentException(TextRef text) : ArgumentException(ShaperLocale.ResolveIn(ShaperLocale.English, text))
{
    /// <summary>The refusal's key and values.</summary>
    public TextRef Text { get; } = text;

    /// <summary>What a player reads for <paramref name="e"/>: its key's words in <paramref name="language"/>, else core's text
    /// on it (<see cref="Core.Texts.TextErrors"/>), else its message (another exception's words, as before).</summary>
    public static string Words(Exception e, string? language) =>
        e is TextArgumentException t ? ShaperLocale.ResolveIn(language, t.Text) : Operations.OperationText.Error(language, e);
}

/// <summary>More cells than fit, or than the player may use at once: refused as too large.</summary>
internal sealed class ClipboardLimitException(TextRef text) : TextArgumentException(text)
{
    public ClipboardLimitException() : this(TextRef.Of("ops.clipboard.too_big")) { }
}

internal static class ClipboardArgs
{
    /// <summary>s8-1218: the farthest a paste offset, a move or a repeat count reaches: as far as cell numbers go (half the
    /// grid's range, so adding it to a position can't overflow unnoticed). No size cap of its own.</summary>
    public const int MaxOffset = int.MaxValue / 2;

    public static bool Bool(ShaperArgs args, string key, bool fallback)
    {
        string? word = args.Get(key);
        if (word is null) return fallback;
        return word.ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => throw new TextArgumentException(TextRef.Of("ops.clipboard.yes_or_no", key)),
        };
    }
    /// <summary>A whole number from <paramref name="word"/>; out of range, the refusal <c>ops.clipboard.int.&lt;label&gt;</c>
    /// (<paramref name="label"/>: turn, copies, distance, east_west, up_down, north_south).</summary>
    public static int Int(string? word, int fallback, int min, int max, string label)
    {
        if (word is null) return fallback;
        if (!int.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
            throw new TextArgumentException(TextRef.Of("ops.clipboard.int." + label, min, max)); // text-keys: ops.clipboard.int.*
        return value;
    }
    public static SPasteMode Mode(ShaperArgs args) =>
        Bool(args, "merge", args.Items.Any(p => p.Key.StartsWith('#') && p.Value.Equals("merge", StringComparison.OrdinalIgnoreCase)))
            ? SPasteMode.Merge : SPasteMode.Replace;
    public static bool Air(ShaperArgs args, bool fallback = false) =>
        !args.Items.Any(p => p.Key.StartsWith('#') && p.Value.Equals("noair", StringComparison.OrdinalIgnoreCase)) && Bool(args, "air", fallback);
    public static bool Props(OperationContext ctx, out string note)
    {
        bool wanted = Bool(ctx.Args, "props", true) &&
            !HasFlagWord(ctx.Args, "noprops", skipSchemSlots: IsSchematicOp(ctx.Request.Op));
        note = wanted && !ctx.Grant.Props ? " " + ShaperLocale.In(ctx.Language, "ops.objects.no_props_place") : "";
        return wanted && ctx.Grant.Props;
    }
    /// <summary>Whether terrain cells are kept when saving a blueprint: <c>terrain=yes</c> by default, false for
    /// <c>terrain=no</c> or an unconsumed <c>noterrain</c> word (never treating the blueprint's own name as a flag).</summary>
    public static bool Terrain(ShaperArgs args) =>
        Bool(args, "terrain", true) && !HasFlagWord(args, "noterrain", skipSchemSlots: true);

    internal static bool IsSchematicOp(string op) =>
        op.Equals("schem", StringComparison.OrdinalIgnoreCase) ||
        op.Equals("blueprint", StringComparison.OrdinalIgnoreCase) ||
        op.Equals("bp", StringComparison.OrdinalIgnoreCase);

    internal static bool HasFlagWord(ShaperArgs args, string word, bool skipSchemSlots = false) =>
        args.Items.Any(p => p.Key.StartsWith('#') &&
            (!skipSchemSlots || IsUnconsumedSchemWord(args, p)) &&
            p.Value.Equals(word, StringComparison.OrdinalIgnoreCase));

    private static bool IsUnconsumedSchemWord(ShaperArgs args, KeyValuePair<string, string> p) =>
        (p.Key != "#0" || (args.Get("action") is { } action && !p.Value.Equals(action, StringComparison.OrdinalIgnoreCase))) &&
        (p.Key != "#1" || (args.Get("name") is { } name && !p.Value.Equals(name, StringComparison.OrdinalIgnoreCase)));
    /// <summary>Paste point. Explicit at/pos (cells) or x/y/z (metres) place the low corner; a bare paste puts a copied
    /// clipboard back at its copy offset from the player's cell (WorldEdit), or its low corner at the player's cell.</summary>
    public static CellPos Target(OperationContext ctx, SCellPos? copyOffset = null)
    {
        CellPos result;
        if ((ctx.Args.Get("at") ?? ctx.Args.Get("pos")) is { } word)
        {
            // at/pos, used by the armed panel tool, are cell coordinates; x/y/z are world metres.
            if (!ShaperArgs.TryParseCell(word, out result)) throw new TextArgumentException(TextRef.Of("ops.clipboard.bad_point"));
        }
        else if (ctx.Args.Has("x") || ctx.Args.Has("y") || ctx.Args.Has("z"))
        {
            if (!ctx.Args.Has("x") || !ctx.Args.Has("y") || !ctx.Args.Has("z") ||
                !ctx.Args.TryGetDouble("x", out var x) || !ctx.Args.TryGetDouble("y", out var y) || !ctx.Args.TryGetDouble("z", out var z) ||
                !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) || Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) > 1e8)
                throw new TextArgumentException(TextRef.Of("ops.clipboard.bad_point"));
            result = ctx.World.CellOf(new(x, y, z));
        }
        else if (ctx.Services?.Players.TryGetPosition(ctx.Caller.Player, out var p) == true)
            result = (ctx.World.CellOf(p).ToCore() + (copyOffset ?? default)).ToKiln();
        else throw new TextArgumentException(TextRef.Of("ops.clipboard.no_point"));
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
        Int(args.Get("dx"), 0, -MaxOffset, MaxOffset, "east_west"),
        Int(args.Get("dy") ?? args.Get("offsetY"), 0, -MaxOffset, MaxOffset, "up_down"),
        Int(args.Get("dz"), 0, -MaxOffset, MaxOffset, "north_south"));
    public static SCellPos Direction(OperationContext ctx)
    {
        string? word = ctx.Args.Get("direction") ?? ctx.Args.Get("face") ?? AreaObjects.Word(ctx.Args.Positional(1));
        ShaperFace face;
        if (word is not null)
        {
            if (!ShaperFaces.TryParse(word, out face)) throw new TextArgumentException(TextRef.Of("ops.clipboard.bad_direction"));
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
    /// <summary>s8-1218: a box a copy, paste or Blueprint can hold: not empty, and no more cells than one array takes (a .NET
    /// limit, about 2.1 billion). No size cap of its own.</summary>
    public static void CheckBox(CellBox b)
    {
        if (b.IsEmpty || b.Count > Array.MaxLength) throw new ClipboardLimitException();
    }
}

internal static class ClipboardProps
{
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
        if (!float.IsFinite(rotation.LengthSquared()) || rotation.LengthSquared() < 1e-10) throw new TextArgumentException(TextRef.Of("ops.clipboard.bad_angle"));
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

/// <summary>The answer when the world throws while a paste, cut, move or repeat is being written (its journal is full, tiles
/// went away). What was written by then stays and is one undo entry, so the player is told what stands and gets back only
/// the materials that weren't used. "Nothing was changed" is said only when that is certain: a player who hears it pastes
/// again, and one undo then leaves the first paste's part standing.</summary>
internal static class StoppedWrite
{
    /// <summary>Whether <paramref name="e"/> is the world stopping a write (a cancel and a full memory go on as they are).</summary>
    public static bool Is(Exception e) => e is not (OperationCanceledException or OutOfMemoryException);

    /// <summary>The player's undo entries before the write, or null when they can't be read.</summary>
    public static HashSet<long>? Entries(OperationContext ctx)
    {
        try { return ctx.World.History(ctx.Edit.Owner).Select(e => e.JournalId).ToHashSet(); }
        catch (Exception e) when (Is(e)) { return null; }
    }

    /// <param name="before"><see cref="Entries"/> before the write.</param>
    /// <param name="tracker">What a paid write placed, or null when nobody counted.</param>
    /// <param name="objects">Objects placed or removed before it stopped.</param>
    public static async Task<OperationOutcome> OutcomeAsync(OperationContext ctx, Exception e, HashSet<long>? before,
        MaterialPayment payment, MaterialWriteTracker? tracker, int objects)
    {
        ctx.Services?.Log($"Kiln Shaper: {ctx.Edit.Label} from {ctx.Caller.Name} stopped partway: {e}");
        HistoryEntry? entry = null;
        if (before is not null)
        {
            try { entry = ctx.World.History(ctx.Edit.Owner).FirstOrDefault(h => !before.Contains(h.JournalId)); }
            catch (Exception again) when (Is(again)) { }
        }
        long placed = tracker?.Written.Values.Sum() ?? 0, cells = Math.Max(entry?.Cells ?? 0, placed);
        string refund = await MaterialCostGate.RefundUnusedAsync(ctx, payment, rolledBack: false, cells, tracker?.Written);
        if (entry is not null)
            return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.clipboard.stopped_partway", entry.Cells,
                AreaObjects.Objects(ctx.Language, objects)) + refund, entry.Cells, entry.JournalId);
        // A paid write counts each chunk as it is written: none counted and no object placed means nothing was.
        bool nothing = tracker is not null && placed == 0 && objects == 0;
        return OperationOutcome.Refused(RefusalCode.Unavailable,
            (nothing ? ShaperLocale.In(ctx.Language, "ops.cells.unreadable") : ShaperLocale.In(ctx.Language, "ops.clipboard.stopped_unsure")) + refund);
    }
}

/// <summary>Copying a build and saving it as a Blueprint keep to the bases an edit there keeps to (a base's owner decides who
/// takes it along), so both answer as their own preview does. Admins copy anywhere.</summary>
internal static class CopyRule
{
    /// <summary>The refusal for copying <paramref name="footprint"/>, or null when the player may.</summary>
    public static OperationOutcome? WhyNot(OperationContext ctx, OperationFootprint footprint)
    {
        if (ctx.Grant.Admin || ctx.Services is not { } services || footprint.Box is not { IsEmpty: false } box) return null;
        var touched = services.Guard.BasesTouching(ctx.Caller.Player, box, ctx.Language);
        var reach = FootprintReach.For(footprint);
        foreach (var t in touched)
        {
            if (reach is not null && !reach.Reaches(t.Area)) continue;
            if (!ctx.Grant.Bases) return OperationOutcome.Refused(RefusalCode.Base, ShaperLocale.In(ctx.Language, "errors.bases.reaches_into", t.Name));
            if (!t.MayBuild)
                return OperationOutcome.Refused(RefusalCode.Base, string.IsNullOrWhiteSpace(t.Reason) ? ShaperLocale.In(ctx.Language, "errors.bases.cant_build_in", t.Name) : t.Reason);
        }
        var own = touched.Where(t => t.MayBuild).Select(t => t.Area).ToList();
        return ctx.Grant.OwnBasesOnly && !(reach?.Covered(own) ?? RequestPipeline.Covered(box, own))
            ? OperationOutcome.Refused(RefusalCode.OutsideOwnBases, ShaperLocale.In(ctx.Language, "errors.bases.keep_inside")) : null;
    }
}

/// <summary>What the clipboard tools of one server keep for a while and then let go: a preview's plan until it expires (a
/// 4-million-cell paste keeps about 33 MB) and what was worked out for a Blueprint or a site nobody uses any more. Swept from
/// the server's tick. Tick thread only.</summary>
internal sealed class ClipboardMemory
{
    /// <summary>How long a decoded Blueprint or a prepared site waits for its next use.</summary>
    internal const long IdleMs = 5 * 60_000;
    private static readonly ConditionalWeakTable<ShaperServices, ClipboardMemory> All = new();
    private readonly List<(PlayerShaperState State, string Key, object Value, long Expires)> held = [];

    public static ClipboardMemory For(ShaperServices services) => All.GetValue(services, _ => new());

    /// <summary>Puts <paramref name="value"/> in the player's <see cref="PlayerShaperState.Extra"/> until <paramref name="expires"/>
    /// (<see cref="Environment.TickCount64"/>).</summary>
    public void Keep(PlayerShaperState state, string key, object value, long expires)
    {
        state.Extra[key] = value;
        held.RemoveAll(h => ReferenceEquals(h.State, state) && h.Key == key);
        held.Add((state, key, value, expires));
    }

    public void Sweep(long now)
    {
        foreach (var (state, key, value, expires) in held)
            if (expires < now && ReferenceEquals(state.Extra.GetValueOrDefault(key), value)) state.Extra.Remove(key);
        held.RemoveAll(h => h.Expires < now);
        DecodeCache.ForgetIdle(now - IdleMs);
        SitePasteRunner.ForgetIdle(now - IdleMs);
    }
}
