using System.Globalization;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Ids = KilnShaper.Panel.ShaperToolIds;
using SCellChange = KilnShaper.Core.CellChange;
using SCellVolume = KilnShaper.Core.CellVolume;

namespace KilnShaper.Ops;

/// <summary>Configures an armed brush, or plans one point-targeted sample. Every sample is one compare-and-write job;
/// Kiln cannot yet join the undo entries of successive samples in a held stroke.</summary>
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
    public override string Usage => "brush <add|dig|smooth|paint|flatten|replace> <size 0-64> [strength 0-1] [material] [from=material] [falloff=none|linear|smooth]";

    /// <inheritdoc/>
    public override OperationFootprint Footprint(OperationContext ctx, out OperationOutcome? refusal)
    {
        var settings = BrushSettings.Read(ctx, out refusal);
        if (settings is null) return OperationFootprint.None;
        if (!TryTarget(ctx, settings, out var box, out refusal)) return OperationFootprint.None;
        return box is { } b ? new OperationFootprint(b, b.Count) : OperationFootprint.None;
    }

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        var settings = BrushSettings.Read(ctx, out var refusal);
        if (settings is null) return Task.FromResult(refusal!);
        if (!TryTarget(ctx, settings, out var box, out refusal)) return Task.FromResult(refusal!);
        if (box is null)
        {
            // A typed command configures the wand/mode, even when a selection is already held. A preview must not arm it.
            if (ctx.PreviewOnly) return No(RefusalCode.BadArguments, "Aim at a spot to preview a brush sample.");
            // The validated settings go first, then the other named arguments (masks, flatten height) while they fit the
            // reply limit; positional words and the aim point are never forwarded.
            var data = new ShaperArgs();
            settings.Write(data);
            foreach (var (k, v) in ctx.Args.Items)
            {
                if (data.Count >= ShaperProtocol.MaxArgs - 1) break;
                if (k.StartsWith('#') || k is "center" or "at" or ClientCommand.Key || data.Has(k)) continue;
                data.Set(k, v);
            }
            data.Set(ClientCommand.Key, ctx.Request.Op);
            return Task.FromResult(OperationOutcome.Done(
                $"Brush: {settings.Label}, size {settings.Radius.ToString("0.##", CultureInfo.InvariantCulture)}, strength {settings.Strength.ToString("0%", CultureInfo.InvariantCulture)}. Hold left click to shape. Each dab has its own undo entry.",
                data: data));
        }
        var b = box.Value;
        var target = new OperationContext(ctx.Caller, ctx.Request, ctx.State, ctx.World, ctx.Grant, new CuboidSelection(b),
            p => ctx.Progress(p.State, p.Done, p.Total, p.Text), ctx.Preview, ctx.Cancel, ctx.Services, ctx.NextTick)
        { Edit = ctx.Edit with { Label = $"Brush: {settings.Label} (one sample)" } };
        var center = new CellPos(b.X + b.SizeX / 2, b.Y + b.SizeY / 2, b.Z + b.SizeZ / 2);
        return new BrushKernel(settings, center).RunAsync(target);
    }

    private static bool TryTarget(OperationContext ctx, BrushSettings settings, out CellBox? box, out OperationOutcome? refusal)
    {
        box = null; refusal = null;
        CellPos center;
        string? at = ctx.Args.Get("center") ?? ctx.Args.Get("at");
        if (at is not null)
        {
            if (!ShaperArgs.TryParseCell(at, out center))
            { refusal = OperationOutcome.Refused(RefusalCode.BadArguments, "The brush spot must be three whole cell coordinates: at=x,y,z."); return false; }
        }
        else if (ctx.Args.Positional(0) is not null) return true;
        else if (ctx.Selection is { } selection)
        {
            var b = selection.Bounds;
            center = new CellPos(checked(b.X + (b.SizeX - 1) / 2), checked(b.Y + (b.SizeY - 1) / 2), checked(b.Z + (b.SizeZ - 1) / 2));
        }
        else
        { refusal = OperationOutcome.Refused(RefusalCode.NoSelection, "Aim at a spot, or select an area to see the brush preview."); return false; }
        int extent = (int)Math.Ceiling(settings.Radius);
        // Include the read border and exclusive end in this check, before the pipeline approves the footprint.
        if ((long)center.X - extent - 1 < int.MinValue || (long)center.Y - extent - 1 < int.MinValue || (long)center.Z - extent - 1 < int.MinValue ||
            (long)center.X + extent + 2 > int.MaxValue || (long)center.Y + extent + 2 > int.MaxValue || (long)center.Z + extent + 2 > int.MaxValue)
        { refusal = OperationOutcome.Refused(RefusalCode.BadArguments, "That brush spot is outside the world's cell range."); return false; }
        box = new CellBox(center.X - extent, center.Y - extent, center.Z - extent, extent * 2 + 1, extent * 2 + 1, extent * 2 + 1);
        return true;
    }

    [ShaperDiscoveryIgnore]
    private sealed class BrushKernel(BrushSettings settings, CellPos center) : KernelOperation
    {
        public override string Id => "brush";
        public override string DisplayName => $"Brush: {settings.Label}";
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
            });
        }
    }

    // For soft edges, ask the same kernel at each proposed cell using the original immutable volume. In particular,
    // Smooth must never blur an already blurred neighbor, and Flatten must keep the original sample's target height.
    private static List<SCellChange> Stroke(SCellVolume volume, CellMask mask, ICellPattern pattern, BrushStroke stroke, string falloff)
    {
        if (falloff == "none" || stroke.Radius == 0) return BrushOperations.Stroke(volume, mask, pattern, stroke);
        var candidates = BrushOperations.Stroke(volume, mask, pattern, stroke with { Strength = 1 });
        var changes = new List<SCellChange>(candidates.Count);
        foreach (var c in candidates)
        {
            double dx = (double)c.Position.X - stroke.Center.X, dy = (double)c.Position.Y - stroke.Center.Y, dz = (double)c.Position.Z - stroke.Center.Z;
            double t = Math.Clamp(1 - Math.Sqrt(dx * dx + dy * dy + dz * dz) / stroke.Radius, 0, 1);
            double weight = falloff == "smooth" ? t * t * (3 - 2 * t) : t;
            if (weight <= 0) continue;
            changes.AddRange(BrushOperations.Stroke(volume, mask, pattern, stroke with
            { Center = c.Position, Radius = 0, Strength = stroke.Strength * weight }));
        }
        return changes;
    }
}

internal sealed record BrushSettings(BrushKind Kind, double Radius, double Strength, string Falloff, ICellPattern? Pattern,
    string? PatternText, CellMask Mask, byte? From, int? FlattenY)
{
    public string Label => Kind.ToString();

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
        else if (!KernelArgs.Number(ctx, sizeKey, 1, 4, 0, 64, out radius, out error)) { }
        else if (!KernelArgs.Number(ctx, Ids.Strength, 2, 1, 0, 1, out strength, out error)) { }
        string falloff = (ctx.Args.Get("falloff") ?? "none").ToLowerInvariant();
        if (error is null && falloff is not ("none" or "linear" or "smooth")) error = "Pick a brush edge: none, linear or smooth.";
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
