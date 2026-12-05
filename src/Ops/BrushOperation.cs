using System.Globalization;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Ids = KilnShaper.Panel.ShaperToolIds;
using SCellChange = KilnShaper.Core.CellChange;
using SCellVolume = KilnShaper.Core.CellVolume;

namespace KilnShaper.Ops;

/// <summary>Configures an armed brush, or plans one point-targeted sample. Dabs with the same stroke id share one
/// transaction until release; a typed dab without a stroke id remains one independent undo step.</summary>
public sealed class BrushOperation : ShaperOperation
{
    /// <inheritdoc/>
    public override string Id => "brush";
    /// <inheritdoc/>
    public override string DisplayName => "Brush stroke (one sample)";
    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Brush;
    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Edits | OperationTraits.Destructive | OperationTraits.Brush;
    /// <inheritdoc/>
    public override bool SupportsPreview => true;
    /// <inheritdoc/>
    public override string Usage => "brush [add|dig|smooth|paint|flatten|replace] [size] [strength 0-1] [material] [edge=firm|fading|soft] [mask=…] [from=material] [y=level] [at=x,y,z]";

    /// <summary>A request that sets the player's Shaper Brush up instead of dabbing: anything but a preview that names no spot
    /// (no view ray, <c>at</c> or <c>center</c>): a typed <c>//brush</c>, the panel's Start shaping, the game's quiet copy
    /// (<see cref="BrushPreset.SetKey"/>). It only keeps settings (and may give the item): no world, no change slot, no stroke
    /// budget (<see cref="TraitsFor"/>).</summary>
    private static bool IsSetUp(ShaperRequest request) =>
        (request.Flags & RequestFlags.Preview) == 0 && !request.Args.Has(BrushAim.RayKey) && !request.Args.Has("at") && !request.Args.Has("center");

    private static bool IsSetUp(OperationContext ctx) => !ctx.PreviewOnly && IsSetUp(ctx.Request);

    /// <inheritdoc/>
    public override OperationTraits TraitsFor(ShaperRequest request) => IsEnd(request) || IsSetUp(request) ? OperationTraits.Free : Traits;

    internal static bool IsEnd(ShaperRequest request) => request.Args.Get(BrushAim.EndKey) == "1";

    /// <inheritdoc/>
    public override OperationFootprint Footprint(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        if (IsEnd(ctx.Request) || IsSetUp(ctx)) return OperationFootprint.None;
        var settings = BrushSettings.Read(ctx, out refusal);
        if (settings is null) return OperationFootprint.None;
        if (!TryTarget(ctx, settings, out var box, out _, out refusal)) return OperationFootprint.None;
        return box is { } b ? new OperationFootprint(b, b.Count) : OperationFootprint.None;
    }

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (IsEnd(ctx.Request))
        {
            long stroke = BrushStrokeHistory.StrokeOf(ctx.Request);
            return Task.FromResult(ctx.PreviewOnly || stroke == 0
                ? OperationOutcome.Refused(RefusalCode.BadArguments, "A brush release needs its stroke.")
                : OperationOutcome.Done("Brush stroke finished.", journal: BrushStrokeHistory.Finish(ctx.State, stroke)));
        }
        if (IsSetUp(ctx)) return SetUp(ctx);
        var settings = BrushSettings.Read(ctx, out var refusal);
        if (settings is null) return Task.FromResult(refusal!);
        if (!TryTarget(ctx, settings, out var box, out int? flattenY, out refusal)) return Task.FromResult(refusal!);
        if (flattenY is { } level) settings = settings with { FlattenY = level };
        if (box is null) return Task.FromResult(OperationOutcome.Refused(RefusalCode.BadArguments, "Aim at a spot to brush."));
        var b = box.Value;
        var target = new OperationContext(ctx.Caller, ctx.Request, ctx.State, ctx.World, ctx.Grant, new CuboidSelection(b),
            p => ctx.Progress(p.State, p.Done, p.Total, p.Text), ctx.Preview, ctx.Cancel, ctx.Services, ctx.NextTick)
        { Edit = ctx.Edit with { Label = settings.Label } };
        var center = new CellPos(b.X + b.SizeX / 2, b.Y + b.SizeY / 2, b.Z + b.SizeZ / 2);
        return Landed(new BrushKernel(settings, center).RunAsync(target), center, settings.Radius);
    }

    // Says where a dab or preview landed (BrushAim.LandedKey/RadiusKey, in cells), so the game can place its outline past
    // the crosshair's reach.
    private static async Task<OperationOutcome> Landed(Task<OperationOutcome> run, CellPos center, double radius)
    {
        var outcome = await run;
        if (!outcome.Ok) return outcome;
        var data = new ShaperArgs();
        if (outcome.Data is { } known) foreach (var (k, v) in known.Items) data.Set(k, v);
        return outcome with { Data = data.Set(BrushAim.LandedKey, center).Set(BrushAim.RadiusKey, radius) };
    }

    /// <summary><c>//brush</c>: merges what was typed into the player's brush (only those values change), checks the result
    /// with the same caps as a dab and the group's cell limit, keeps it, gives a Shaper Brush when the bag has none, and hands
    /// the settings to the player's game, which applies them to the brush.</summary>
    private static async Task<OperationOutcome> SetUp(OperationContext ctx)
    {
        var current = ctx.State.Extra.TryGetValue(BrushPreset.StateKey, out var kept) && kept is BrushPreset p ? p : BrushPreset.Default;
        if (!BrushPreset.TryTyped(ctx.Args, out var typed, out string? error)) return OperationOutcome.Refused(RefusalCode.BadArguments, error!);
        var merged = current.Merge(typed);
        var check = new OperationContext(ctx.Caller, ctx.Request with { Args = merged }, ctx.State, ctx.World, ctx.Grant, null,
            null, null, ctx.Cancel, ctx.Services, ctx.NextTick);
        var settings = BrushSettings.Read(check, out var refusal);
        if (settings is null) return refusal!;
        long extent = (long)Math.Ceiling(settings.Radius);
        double cells = Math.Pow(2.0 * extent + 1, 3); // review: a long wraps past about size 1,000,000
        if (ctx.Grant.MaxCells > 0 && cells > ctx.Grant.MaxCells)
        {
            long largest = 0;
            while ((2 * largest + 3) * (2 * largest + 3) * (2 * largest + 3) <= ctx.Grant.MaxCells && largest < BrushPreset.MaxSize) largest++;
            return OperationOutcome.Refused(RefusalCode.TooLarge, $"Your group can use brushes up to size {largest}.");
        }
        string? mask = merged.Get(Ids.Mask);
        var preset = new BrushPreset(settings.Kind.ToString().ToLowerInvariant(), settings.Radius, settings.Strength, settings.Falloff,
            settings.PatternText, settings.From?.ToString(CultureInfo.InvariantCulture), string.IsNullOrWhiteSpace(mask) ? null : mask.Trim(),
            settings.FlattenY);
        ctx.State.Extra[BrushPreset.StateKey] = preset;
        string set = ctx.Args.Get(BrushPreset.SetKey) ?? "";
        if (set == BrushPreset.Sync) return OperationOutcome.Done("Brush settings kept.");
        bool panel = set.Length > 0 && !ctx.Caller.FromCommand;
        bool typedAny = typed.Count > 0 || panel;
        string text = (typedAny ? "Brush set: " : "Your brush: ") + preset.Describe() + ".";
        if (Tools.ShaperBrushItem.Id is not null && ctx.State.GivingItem) text += " A Shaper Brush is on its way to your bag.";
        else if (Tools.ShaperBrushItem.Id is not null && !Tools.ShaperBrushItem.Item.InBag(ctx.Caller.Player))
        {
            // Set-ups don't wait for each other (no change slot): the first one gives, a second one meanwhile doesn't.
            ctx.State.GivingItem = true;
            Tools.GiveResult given;
            try { given = await Tools.ShaperBrushItem.Item.Give(ctx.Caller.Player); }
            finally { ctx.State.GivingItem = false; }
            text += given.Outcome switch
            {
                Tools.GiveOutcome.Given => " A Shaper Brush is in your bag." + (panel ? " Hold it to shape." : ""),
                Tools.GiveOutcome.BagFull => " Your bag is full, so there's no brush to hold. Settings saved.",
                _ => " " + given.Text + " Settings saved.",
            };
        }
        else if (panel && Tools.ShaperBrushItem.Id is not null) text += " Hold your Shaper Brush to shape.";
        var data = preset.Write(new ShaperArgs());
        if (panel) data.Set(BrushPreset.SetKey, "1"); // the panel armed Shaper mode's brush itself
        data.Set(ClientCommand.Key, "brush");
        return OperationOutcome.Done(text, data: data);
    }

    // The pipeline asks for the footprint, then runs with the same context: the ray is cast once.
    private static readonly ConditionalWeakTable<OperationContext, Target> targets = [];
    private sealed record Target(CellBox? Box, int? FlattenY);
    private sealed record FlattenStroke(long Stroke, int Y);
    private const string FlattenKey = "brush.flatten";

    private static bool TryTarget(OperationContext ctx, BrushSettings settings, out CellBox? box, out int? flattenY, out OperationOutcome? refusal)
    {
        refusal = null;
        if (targets.TryGetValue(ctx, out var known))
        {
            (box, flattenY) = (known.Box, known.FlattenY);
            return true;
        }
        if (!TryCentre(ctx, settings, out var found, out bool aimed, out refusal))
        {
            (box, flattenY) = (null, null);
            return false;
        }
        (box, flattenY) = (null, null);
        if (found is { } center)
        {
            if (aimed && !WithinReach(ctx, ctx.World.CornerOf(center), settings.Radius * ctx.World.CellSize, out refusal))
                return false;
            // Flatten keeps the first landing's height for a whole stroke, unless the height was typed (y=). A preview reads a
            // stroke's height but never sets one.
            if (settings.Kind == BrushKind.Flatten && settings.FlattenY is null && ctx.Args.TryGetLong(BrushAim.StrokeKey, out long stroke) && stroke != 0)
            {
                if (ctx.State.Extra.TryGetValue(FlattenKey, out var o) && o is FlattenStroke f && f.Stroke == stroke) flattenY = f.Y;
                else
                {
                    flattenY = center.Y;
                    if (!ctx.PreviewOnly) ctx.State.Extra[FlattenKey] = new FlattenStroke(stroke, center.Y);
                }
            }
            int extent = (int)Math.Ceiling(settings.Radius);
            // review (s8-1218, no size cap): a dab reads its whole box and the read border at once, which one array must hold
            // (about 2.1 billion cells: size 640 or so). Bigger never works, and past about size 1,000,000 the box's cell count
            // wraps a long (a group's limit was waved through), so it is refused here, before any box math.
            if (Math.Pow(2.0 * extent + 3, 3) > Array.MaxLength)
            { refusal = OperationOutcome.Refused(RefusalCode.TooLarge, TooBigForOneDab); return false; }
            // Include the read border and exclusive end in this check, before the pipeline approves the footprint.
            if ((long)center.X - extent - 1 < int.MinValue || (long)center.Y - extent - 1 < int.MinValue || (long)center.Z - extent - 1 < int.MinValue ||
                (long)center.X + extent + 2 > int.MaxValue || (long)center.Y + extent + 2 > int.MaxValue || (long)center.Z + extent + 2 > int.MaxValue)
            { refusal = OperationOutcome.Refused(RefusalCode.BadArguments, "That brush spot is outside the world's cell range."); return false; }
            box = new CellBox(center.X - extent, center.Y - extent, center.Z - extent, extent * 2 + 1, extent * 2 + 1, extent * 2 + 1);
        }
        targets.AddOrUpdate(ctx, new Target(box, flattenY));
        return true;
    }

    /// <summary>The dab's centre: where the view ray lands (<see cref="BrushAim"/>), else a typed or crosshair cell, else the
    /// selection's middle; null for a typed command that sets the brush up.</summary>
    private static bool TryCentre(OperationContext ctx, BrushSettings settings, out CellPos? center, out bool aimed, out OperationOutcome? refusal)
    {
        center = null; refusal = null;
        aimed = ctx.Args.Has(BrushAim.RayKey) || ctx.Args.Has("at") || ctx.Args.Has("center");
        string? at = ctx.Args.Get("center") ?? ctx.Args.Get("at");
        if (ctx.Args.Get(BrushAim.RayKey) is { } rayText)
        {
            if (!BrushAim.TryParseRay(rayText, out var origin, out var direction))
            { refusal = OperationOutcome.Refused(RefusalCode.BadArguments, "The brush aim must be a point and a direction: ray=x,y,z,dx,dy,dz."); return false; }
            int lift = 0;
            if (ctx.Args.Get(BrushAim.LiftKey) is { } liftText &&
                (!int.TryParse(liftText, NumberStyles.Integer, CultureInfo.InvariantCulture, out lift) || Math.Abs(lift) > BrushAim.MaxLift))
            { refusal = OperationOutcome.Refused(RefusalCode.BadArguments, $"The brush height must be a whole number from -{BrushAim.MaxLift} to {BrushAim.MaxLift}."); return false; }
            // The view ray starts at the player's camera, a few metres from where the server has them.
            if (!WithinReach(ctx, origin, MaxRayOffsetMetres, out refusal, rayOrigin: true)) return false;
            double reach = BrushAim.ReachMetres;
            var answer = ctx.World.CastRay(origin, new WorldPosition(origin.X + direction.X * reach, origin.Y + direction.Y * reach, origin.Z + direction.Z * reach));
            if (answer.Known && answer.Hit is null)
            { refusal = OperationOutcome.Refused(RefusalCode.Nothing, BrushAim.NothingHit); return false; }
            if (answer.Hit is { } hit)
            {
                var (solid, outside) = BrushAim.Landing(ctx.World, origin, direction, hit);
                var c = BrushAim.Centre(settings.Kind, solid, outside);
                long y = (long)c.Y + lift;
                if (y < int.MinValue || y > int.MaxValue)
                { refusal = OperationOutcome.Refused(RefusalCode.BadArguments, "That brush spot is outside the world's cell range."); return false; }
                center = new CellPos(c.X, (int)y, c.Z);
                return true;
            }
            // The server can't follow the ray here now: the crosshair's own ground cell, when the client had one.
            if (at is null)
            { refusal = OperationOutcome.Refused(RefusalCode.Unavailable, "The server can't tell where you're aiming right now. Aim a little closer and try again."); return false; }
        }
        if (at is not null)
        {
            if (!ShaperArgs.TryParseCell(at, out var cell))
            { refusal = OperationOutcome.Refused(RefusalCode.BadArguments, "The brush spot must be three whole cell coordinates: at=x,y,z."); return false; }
            center = cell;
        }
        else if (ctx.Args.Positional(0) is not null) return true;
        else if (ctx.Selection is { } selection)
        {
            var b = selection.Bounds;
            center = new CellPos(checked(b.X + (b.SizeX - 1) / 2), checked(b.Y + (b.SizeY - 1) / 2), checked(b.Z + (b.SizeZ - 1) / 2));
        }
        else
        { refusal = OperationOutcome.Refused(RefusalCode.NoSelection, "Aim at a spot, or select an area to see the brush preview."); return false; }
        return true;
    }

    /// <summary>review (s8-1218): the answer for a size whose dab can't be worked on in one piece (one array's worth of cells).</summary>
    public const string TooBigForOneDab = "That brush is too big to shape in one piece. Use a smaller size.";

    /// <summary>How far a dab's view ray may start from where the server has the player (the camera behind or above them).</summary>
    public const double MaxRayOffsetMetres = 8;

    /// <summary>The answer for a spot past the group's brush reach.</summary>
    public const string TooFar = "That's too far away to brush.";

    /// <summary>Whether <paramref name="point"/> (a cell's low corner, or a ray's start) is within the caller's group's brush reach
    /// of where they stand, plus <paramref name="extra"/> metres (the brush's size; for a ray's start, the camera's offset
    /// alone). No limit for a group whose reach is 0 (admins by default), a caller with no player, or a player the server
    /// can't place.</summary>
    private static bool WithinReach(OperationContext ctx, WorldPosition point, double extra, out OperationOutcome? refusal, bool rayOrigin = false)
    {
        refusal = null;
        var player = ctx.Caller.Player;
        if (player.IsNone || ctx.Services is not { } services) return true;
        double reach = services.Settings.Find(ctx.Grant.Group)?.BrushReachMetres ?? 0;
        if (reach <= 0 || !services.Players.TryGetPosition(player, out var me)) return true;
        double limit = rayOrigin ? extra : reach + extra;
        double dx = point.X - me.X, dy = point.Y - me.Y, dz = point.Z - me.Z;
        if (!rayOrigin)
        {
            // From the cell's corner to its middle.
            double half = ctx.World.CellSize / 2;
            dx += half; dy += half; dz += half;
        }
        if (dx * dx + dy * dy + dz * dz <= limit * limit) return true;
        refusal = OperationOutcome.Refused(RefusalCode.BadArguments, TooFar);
        return false;
    }

    [ShaperDiscoveryIgnore]
    private sealed class BrushKernel(BrushSettings settings, CellPos center) : KernelOperation
    {
        public override string Id => "brush";
        public override string DisplayName => settings.Label;
        public override string Usage => "brush";
        protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
        {
            refusal = null;
            var stroke = new BrushStroke(settings.Kind, center.ToCore(), settings.Radius, settings.Strength,
                settings.From, settings.FlattenY ?? center.Y, unchecked((ulong)ctx.Request.Seed));
            return new KernelCall((volume, _) =>
            {
                if (settings.Strength == 0) return [];
                var pattern = settings.Pattern ?? (settings.Kind == BrushKind.Dig ? new SinglePattern(KilnShaper.Core.Cell.Air)
                    : GroundPattern.Dominant(volume) ?? throw new ArgumentException("This operation requires a terrain pattern."));
                return Stroke(volume, settings.Mask, pattern, stroke, settings.Falloff);
            }) { Slices = true };
        }
    }

    // Soft edges: each cell gets the kernel's own rule at its weighted strength, on the original immutable volume (Smooth
    // never blurs an already blurred neighbor; Flatten keeps the original sample's target height). perf-mod: one pass
    // (core's strength-per-cell Stroke), the same changes in the same order as asking the kernel again at every cell.
    private static List<SCellChange> Stroke(SCellVolume volume, CellMask mask, ICellPattern pattern, BrushStroke stroke, string falloff)
    {
        if (falloff == "none" || stroke.Radius == 0) return BrushOperations.Stroke(volume, mask, pattern, stroke);
        bool smooth = falloff == "smooth";
        return BrushOperations.Stroke(volume, mask, pattern, stroke, p =>
        {
            double dx = (double)p.X - stroke.Center.X, dy = (double)p.Y - stroke.Center.Y, dz = (double)p.Z - stroke.Center.Z;
            double t = Math.Clamp(1 - Math.Sqrt(dx * dx + dy * dy + dz * dz) / stroke.Radius, 0, 1);
            double weight = smooth ? t * t * (3 - 2 * t) : t;
            return weight <= 0 ? 0 : stroke.Strength * weight;
        });
    }
}

internal sealed record BrushSettings(BrushKind Kind, double Radius, double Strength, string Falloff, ICellPattern? Pattern,
    string? PatternText, CellMask Mask, byte? From, int? FlattenY)
{
    public string Label => Client.ShaperToolText.BrushName(Kind.ToString().ToLowerInvariant());

    public static BrushSettings? Read(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        string? error = null;
        string kindText = (ctx.Args.NamedOr(Ids.Kind, 0) ?? "").ToLowerInvariant();
        BrushKind? kind = kindText switch
        {
            "add" => BrushKind.Add, "dig" => BrushKind.Dig, "smooth" => BrushKind.Smooth,
            "paint" => BrushKind.Paint, "flatten" => BrushKind.Flatten, "replace" => BrushKind.Replace, _ => null,
        };
        string sizeKey = ctx.Args.Has(Ids.Radius) ? Ids.Radius : Ids.Size;
        double radius = 4, strength = 1;
        if (kind is null) error = "Pick Add, Dig, Smooth, Paint, Flatten or Replace for the brush.";
        else if (!KernelArgs.Number(ctx, sizeKey, 1, 4, 0, BrushPreset.MaxSize, out radius, out error)) { }
        else if (!KernelArgs.Number(ctx, Ids.Strength, 2, 1, 0, 1, out strength, out error)) { }
        // Players type edge=firm|fading|soft; falloff=none|linear|smooth is the request key (and a hidden alias).
        string falloff = (ctx.Args.Get("falloff") ?? BrushPreset.EdgeToFalloff(ctx.Args.Get("edge")) ?? "none").ToLowerInvariant();
        if (ctx.Args.Get("falloff") is null && ctx.Args.Get("edge") is { } edge && BrushPreset.EdgeToFalloff(edge) is null) falloff = edge;
        if (error is null && falloff is not ("none" or "linear" or "smooth")) error = "Pick a brush edge: firm, fading or soft.";
        ICellPattern? pattern = null;
        string? text = ctx.Args.Get(Ids.Pattern) ?? ctx.Args.Get(Ids.Material) ?? ctx.Args.Positional(3);
        if (error is null && text is not null)
        {
            pattern = KernelArgs.Pattern(ctx, 3, out error);
            if (pattern is SinglePattern) text = pattern.Sample(default).Material.ToString(CultureInfo.InvariantCulture);
        }
        CellMask? mask = error is null ? KernelArgs.Mask(ctx, out error) : null;
        byte? from = null;
        if (error is null && ctx.Args.Get(Ids.From) is { } fromText)
        {
            if (KernelArgs.TryMaterial(fromText, out byte m)) from = m;
            else error = "Pick a material the Replace brush should change.";
        }
        if (error is null && kind == BrushKind.Replace && from is null) error = "Pick the material to replace with from=material.";
        int? flattenY = null;
        if (error is null && ctx.Args.Has("y"))
        {
            if (KernelArgs.Int(ctx, "y", -1, 0, int.MinValue, int.MaxValue, out int y, out error)) flattenY = y;
        }
        if (error is not null)
        { refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error); return null; }
        return new BrushSettings(kind!.Value, radius, strength, falloff, pattern, text, mask!, from, flattenY);
    }

    public void Write(ShaperArgs args)
    {
        args.Set(Ids.Kind, Kind.ToString().ToLowerInvariant()).Set(Ids.Radius, Radius).Set(Ids.Size, Radius)
            .Set(Ids.Strength, Strength).Set("falloff", Falloff);
        if (PatternText is not null) args.Set(Ids.Pattern, PatternText);
        if (From is { } from) args.Set(Ids.From, from);
    }
}
