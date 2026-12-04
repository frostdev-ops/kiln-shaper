using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Clipboard;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using SCellPos = KilnShaper.Core.CellPos;
using SCellBox = KilnShaper.Core.CellBox;
using SPasteMode = KilnShaper.Core.Clipboard.PasteMode;
using CoreClipboardOps = KilnShaper.Core.Clipboard.ClipboardOperations;

namespace KilnShaper.Ops;

/// <summary>Server clipboard adapters. Footprints are resolved before policy checks; plans never escape those bounds.
/// The preview and apply use core's same immutable snapshot plan. A staged token freezes that plan for compare-and-write.</summary>
public abstract class ClipboardOperation(IPropWorld props) : ShaperOperation
{
    protected IPropWorld Props { get; } = props;
    private readonly ConditionalWeakTable<OperationContext, Work> work = new();
    private const string PreviewKey = "m11.clipboard.preview";
    public override ShaperTabs Tab => ShaperTabs.Clipboard;
    public override string Usage => Id switch
    {
        "rotate" => "rotate <90|180|270>", "flip" => "flip [east-west|north-south|up-down]",
        "stack" => "stack <count> [direction]", "move" => "move <cells> [direction]",
        "paste" => "paste [merge=yes] [air=yes] [props=no] [at=x,y,z] [dx=0 dy=0 dz=0]", _ => Id + " [props=no]",
    };
    public override bool SupportsPreview => true;
    public override OperationTraits Traits => Id is "copy" or "rotate" or "flip" ? OperationTraits.Read :
        OperationTraits.Edits | OperationTraits.Destructive | (Id == "paste" ? OperationTraits.None : OperationTraits.NeedsSelection);
    protected virtual string ActionFor(ShaperArgs args) => Id;
    protected virtual CellClipboard Source(OperationContext ctx) => ClipboardStore.Get(ctx);
    /// <summary>The source's WorldEdit copy offset from the player; loaded buildings have none.</summary>
    protected virtual SCellPos? SourceOffset(OperationContext ctx) => ClipboardStore.OffsetOf(ctx);
    protected virtual OperationOutcome Captured(OperationContext ctx, CellClipboard clipboard, string note)
    {
        ClipboardStore.Put(ctx, clipboard, ClipboardArgs.CopyOffset(ctx, ctx.Selection!.Bounds));
        return OperationOutcome.Done($"Copied {clipboard.Bounds.Count:N0} cells and {clipboard.Props.Length:N0} objects." + note);
    }

    public override OperationFootprint Footprint(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        try
        {
            Work prepared;
            if (!ctx.PreviewOnly && ctx.Args.Get("preview.token") is { } token)
            {
                if (ctx.State.Extra.GetValueOrDefault(PreviewKey) is not Saved saved || saved.Token != token || saved.Op != Id ||
                    saved.Expires < Environment.TickCount64 || saved.Seed != ctx.Request.Seed ||
                    saved.Flags != (ctx.Request.Flags & ~RequestFlags.Preview) || saved.Selection != SelectionKey(ctx) ||
                    !saved.Args.SequenceEqual(Arguments(ctx.Args)))
                    throw new ArgumentException("That preview expired or changed. Preview the blueprint again.");
                prepared = saved.Work;
                // Rights may have changed since preview. Never let a frozen plan bypass a revoked prop right.
                if (!ctx.Grant.Props && (prepared.Edit?.PropsToPlace.Count > 0 || prepared.Edit?.PropsToRemove.Count > 0))
                    prepared = Prepare(ctx);
            }
            else prepared = Prepare(ctx);
            work.Remove(ctx); work.Add(ctx, prepared);
            return prepared.Action is "rotate" or "flip" ? OperationFootprint.None : new(prepared.Footprint, prepared.ReadBox.Count);
        }
        catch (Exception e) when (e is ArgumentException or OverflowException or InvalidDataException or KilnUnavailableException or InvalidOperationException)
        {
            refusal = Refusal(e); return OperationFootprint.None;
        }
    }

    private Work Prepare(OperationContext ctx)
    {
        string action = ActionFor(ctx.Args);
        bool includeProps = ClipboardArgs.Props(ctx, out string note);
        bool air = ClipboardArgs.Air(ctx.Args, action == "move");
        SPasteMode mode = ClipboardArgs.Mode(ctx.Args);
        CellClipboard? clipboard = null;
        PlacedProp[] originals = [];
        CellBox readBox;
        SCellPos step = default;
        SCellPos? offset = null;
        int count = 1;
        if (action is "paste" or "rotate" or "flip")
        {
            clipboard = Source(ctx);
            offset = SourceOffset(ctx);
            if (!includeProps) clipboard = WithoutProps(clipboard);
            if (action == "rotate")
            {
                int degrees = ClipboardArgs.Int(ctx.Args.NamedOr("degrees", 0), 90, -3600, 3600, "a turn");
                if (degrees % 90 != 0) throw new ArgumentException("Turn by 90, 180 or 270 degrees.");
                offset = ClipboardArgs.Turned(offset, clipboard.Bounds, degrees);
                clipboard = clipboard.Rotate(degrees);
            }
            if (action == "flip")
            {
                string axis = ctx.Args.NamedOr("axis", 0)?.ToLowerInvariant() ?? "east-west";
                // M alternates horizontal mirrors; explicit axis requests are repeatable.
                if (ctx.Args.NamedOr("axis", 0) is null && ctx.State.Extra.GetValueOrDefault("m11.mirror.next") is true) axis = "north-south";
                var mirror = axis switch
                {
                    "east-west" or "x" => MirrorAxis.EastWest, "north-south" or "z" => MirrorAxis.NorthSouth,
                    "up-down" or "y" => MirrorAxis.UpDown, _ => throw new ArgumentException("Choose east-west, north-south or up-down to mirror."),
                };
                offset = ClipboardArgs.Mirrored(offset, clipboard.Bounds, mirror);
                clipboard = clipboard.Mirror(mirror);
            }
            var at = action == "paste" ? ClipboardArgs.Target(ctx, offset) : ctx.Selection?.Bounds.Min ?? default;
            readBox = ClipboardArgs.At(clipboard, at);
            step = at.ToCore();
        }
        else if (action is "copy" or "cut" or "stack" or "move" or "save")
        {
            if (ctx.Selection is not { } selection) throw new ArgumentException("Select an area first.");
            readBox = selection.Bounds;
            ClipboardArgs.CheckBox(readBox);
            originals = ClipboardProps.Capture(ctx, Props, includeProps);
            if (action == "cut" && includeProps)
            {
                int left = Props.Query(selection.Bounds).Count(p => selection.Contains(ctx.World.CellOf(p.Position)) &&
                    ((p.Flags & PropFlags.Altar) != 0 || Props.Catalogue.Resolve(p.Template.ToString()) is null));
                if (left > 0) note += left == 1 ? " 1 altar or unsafe object was left in place." : $" {left:N0} altars or unsafe objects were left in place.";
            }
            if (action is "cut" or "move")
                foreach (var p in originals)
                    if (Props.IdentityState(p.Entity) != PropIdentityState.None)
                        throw new ArgumentException("An object has special settings. Clear them first, or leave objects out.");
            if (action is "stack" or "move")
            {
                count = ClipboardArgs.Int(ctx.Args.NamedOr(action == "stack" ? "count" : "cells", 0), 1, 1, 4096, action == "stack" ? "copies" : "a distance");
                var d = ClipboardArgs.Direction(ctx); var b = readBox;
                step = action == "stack" ? new(d.X * b.SizeX, d.Y * b.SizeY, d.Z * b.SizeZ) : d * count + ClipboardArgs.Offset(ctx.Args);
                var last = b.ToCore().Offset(action == "stack" ? step * count : step).ToKiln();
                readBox = ClipboardArgs.Union(readBox, last);
            }
        }
        else throw new ArgumentException("Choose copy, cut, paste, turn, mirror, stack or move.");
        ClipboardArgs.CheckBox(readBox);
        CellBox footprint = readBox;
        if (clipboard is not null && includeProps)
        {
            var positions = clipboard.Props.ToArray().Select(p => ClipboardProps.Position(ctx, p with { Position = p.Position + new System.Numerics.Vector3(step.X, step.Y, step.Z) })).ToArray();
            footprint = ClipboardProps.Envelope(ctx, footprint, positions);
            if (action == "paste")
                foreach (var position in positions)
                {
                    var anchor = ctx.World.CellOf(position);
                    readBox = ClipboardArgs.Union(readBox, new(anchor.X, anchor.Y, anchor.Z, 1, 1, 1));
                }
        }
        if (originals.Length > 0)
        {
            footprint = ClipboardProps.Envelope(ctx, footprint, originals.Select(p => p.Position));
            if (action is "move" or "stack")
            {
                // Intermediate repeats lie inside the endpoints' combined envelope.
                var deltas = action == "stack" ? new[] { step, step * count } : new[] { step };
                foreach (var d in deltas) footprint = ClipboardProps.Envelope(ctx, footprint, originals.Select(p => new WorldPosition(
                    p.Position.X + d.X * ctx.World.CellSize, p.Position.Y + d.Y * ctx.World.CellSize, p.Position.Z + d.Z * ctx.World.CellSize)));
            }
        }
        if ((ctx.Request.Flags & RequestFlags.Temporary) != 0 && (originals.Length > 0 || clipboard?.Props.Length > 0) && action is not ("copy" or "save" or "rotate" or "flip"))
            throw new ArgumentException("Objects are kept in the world. Turn off Temporary or leave objects out.");
        ClipboardArgs.CheckBox(readBox);
        if (action is "cut") offset = ClipboardArgs.CopyOffset(ctx, readBox);
        return new(action, readBox, footprint, clipboard, originals, step, count, air, mode, note, offset);
    }

    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (!work.TryGetValue(ctx, out var w))
        {
            Footprint(ctx, out var refused);
            if (refused is not null) return refused;
            w = work.GetValue(ctx, _ => throw new InvalidOperationException());
        }
        work.Remove(ctx);
        try
        {
            if (w.Action is "rotate" or "flip")
            {
                if (ctx.PreviewOnly) return OperationOutcome.Done("Ready to turn the copied blueprint.", data: PreviewMarkers.Box(w.ReadBox, ctx.World, DisplayName));
                ClipboardStore.Put(ctx, w.Clipboard!, w.Offset);
                if (w.Action == "flip" && ctx.Args.NamedOr("axis", 0) is null)
                    ctx.State.Extra["m11.mirror.next"] = !(ctx.State.Extra.GetValueOrDefault("m11.mirror.next") is true);
                return OperationOutcome.Done($"{DisplayName}: the copied blueprint is ready." + w.Note + MirrorNote(w.Clipboard!));
            }
            if (w.Edit is null)
            {
                var raw = await ctx.World.ReadAsync(w.ReadBox);
                await ctx.NextTick();
                ctx.Cancel.ThrowIfCancellationRequested();
                if (raw.LongLength != w.ReadBox.Count) return OperationOutcome.Refused(RefusalCode.Unavailable, "That part of the world couldn't be read. Nothing was changed.");
                var volume = KernelOperation.Volume(w.ReadBox, raw, ctx.World.BlockOccupied);
                var records = w.Originals.Select(p => ClipboardProps.Record(ctx, p)).ToArray();
                switch (w.Action)
                {
                    case "copy" or "save": w.Captured = CoreClipboardOps.Copy(volume, KernelOperation.CoreOf(ctx.Selection!), records); break;
                    case "cut":
                        var cut = CoreClipboardOps.Cut(volume, KernelOperation.CoreOf(ctx.Selection!), records);
                        w.Captured = cut.Clipboard; w.Edit = cut.Edit; break;
                    case "paste": w.Edit = CoreClipboardOps.Paste(volume, w.Clipboard!, w.Step, w.Mode, w.Air); break;
                    case "stack": w.Edit = CoreClipboardOps.Stack(volume, KernelOperation.CoreOf(ctx.Selection!), w.Step, w.Count, records, w.Air); break;
                    case "move": w.Edit = CoreClipboardOps.Move(volume, KernelOperation.CoreOf(ctx.Selection!), w.Step, records, w.Air); break;
                }
                if (w.Captured is { } capture && (ClipboardStore.Estimate(capture) > ClipboardStore.DefaultMaxBytes || capture.Props.Length > ClipboardStore.MaxProps)) throw new ClipboardLimitException();
                if (w.Edit?.PropsToPlace.Count > ClipboardStore.MaxProps) throw new ClipboardLimitException();
                w.Plan = w.Edit is null ? null : KernelPlan.From(w.Edit.Cells, w.ReadBox);
            }
            ctx.Cancel.ThrowIfCancellationRequested();
            if (w.Action is "copy" or "save")
                return ctx.PreviewOnly ? OperationOutcome.Done("Ready to copy this selection.", data: PreviewMarkers.Box(w.ReadBox, ctx.World, DisplayName)) : Captured(ctx, w.Captured!, w.Note);
            if (ValidateProps(ctx, w) is { } denied) return OperationOutcome.Refused(RefusalCode.WorldRefused, denied);
            var plan = w.Plan!;
            var data = plan.Data().Set("props", w.Edit!.PropsToPlace.Count + w.Edit.PropsToRemove.Count);
            if (ctx.PreviewOnly)
            {
                int budget = Math.Clamp(ctx.Services?.Settings.PreviewFaces ?? 50_000, 100, 50_000);
                var faces = ProposedSurface.Faces(plan.Changes);
                if (w.Action == "paste" && faces.Remove(PreviewKind.Repainted, out var overlap)) faces[PreviewKind.Touched] = overlap;
                int sent = 0;
                foreach (var (kind, (shown, total)) in ProposedSurface.Thin(faces, budget))
                {
                    foreach (var page in PreviewPages.Split(ctx.Request.Id, ProposedSurface.Pages(shown, total), kind, ctx.World.CellSize, ctx.World.Origin)) ctx.Preview(page);
                    sent += shown.Count;
                }
                string token = Guid.NewGuid().ToString("N");
                ctx.State.Extra[PreviewKey] = new Saved(token, Id, Arguments(ctx.Args), ctx.Request.Flags & ~RequestFlags.Preview,
                    ctx.Request.Seed, SelectionKey(ctx), Environment.TickCount64 + 30_000, w);
                data.Set("faces", sent).Set("preview.token", token);
                // M3 binds preview.token from marker results, including cell-only surface previews.
                PreviewMarkers.Box(w.Footprint, ctx.World, DisplayName, data);
                return OperationOutcome.Done($"{DisplayName} would change {plan.Changes.Count:N0} cells and {data.GetInt("props"):N0} objects." + w.Note + MirrorNote(w.Clipboard), data: data);
            }
            if (ctx.Args.Has("preview.token")) ctx.State.Extra.Remove(PreviewKey);
            if (plan.Changes.Count == 0 && data.GetInt("props") == 0)
            {
                if (w.Action == "cut") ClipboardStore.Put(ctx, w.Captured!, w.Offset);
                return OperationOutcome.Done("Nothing needed changing." + w.Note, data: data);
            }
            // Start once, then join prop calls through that job's explicit transaction before yielding to the tick.
            var job = ctx.World.StartJob(w.ReadBox, (p, v) => plan.Changes.TryGetValue(p, out var c) && v.Raw == c.Before.Raw ? c.After.ToKiln() : v, ctx.Edit);
            using var cancel = ctx.Cancel.Register(job.Cancel);
            string? propFailure = null;
            try
            {
                if (data.GetInt("props") > 0)
                {
                    var options = job.Options;
                    foreach (var p in w.Edit.PropsToPlace)
                    {
                        ctx.Cancel.ThrowIfCancellationRequested();
                        var template = Props.Catalogue.Resolve(p.Template.ToString())!;
                        if (Props.Place(template, ClipboardProps.Position(ctx, p), ClipboardProps.Rotation(p), uint.MaxValue, options, PropScales.ToPlace(p.Scale)).IsNone)
                        { propFailure = "An object couldn't be placed."; break; }
                    }
                    if (propFailure is null)
                        foreach (var p in w.Edit.PropsToRemove)
                            if (!Props.Remove(new(checked((uint)p.SourceId)), options)) { propFailure = "An object couldn't be removed."; break; }
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { propFailure = "The objects couldn't be changed."; }
            if (propFailure is not null) job.Cancel();
            int tick = 0;
            while (!job.Completed.IsCompleted)
            {
                if (tick++ % OperationContext.ProgressEveryTicks == 0) ctx.Progress(job.RollingBack ? ShaperJobState.RollingBack : ShaperJobState.Running, job.Processed, job.Total, DisplayName);
                await ctx.NextTick();
            }
            var result = await job.Completed;
            await ctx.NextTick();
            ctx.Progress(ShaperJobState.Done, job.Processed, job.Total, DisplayName);
            var outcome = OperationOutcome.FromJob(result, $"{DisplayName}: changed {result.CellsChanged:N0} cells and {data.GetInt("props"):N0} objects." + w.Note + MirrorNote(w.Clipboard));
            if (propFailure is not null) return outcome with { Ok = false, Code = RefusalCode.WorldRefused, Text = propFailure + (result.RollbackComplete ? " Everything was put back." : " Some changes remain; use Undo to put them back.") };
            if (outcome.Ok && w.Action == "cut") ClipboardStore.Put(ctx, w.Captured!, w.Offset);
            return outcome with { Data = data };
        }
        catch (Exception e) when (e is ArgumentException or OverflowException or InvalidDataException or KilnUnavailableException or NotSupportedException or TimeoutException or BuildException)
        { return Refusal(e); }
    }

    private string? ValidateProps(OperationContext ctx, Work w)
    {
        if (w.Edit is null) return null;
        foreach (var p in w.Edit.PropsToPlace)
        {
            if (Props.Catalogue.Resolve(p.Template.ToString()) is null) return "One of the objects isn't safe to place. Leave objects out.";
            if (!PropScales.IsNormal(p.Scale) && !Props.ScaleAvailable)
                return "This server can't place objects at a different size. Leave objects out.";
            if (!w.Footprint.Contains(ctx.World.CellOf(ClipboardProps.Position(ctx, p)))) return "An object reaches outside the checked area. Preview again.";
            if (Props.MayChange(ctx.Caller.Player, ClipboardProps.Position(ctx, p), false) is { Ok: false } denied) return denied.Text;
        }
        foreach (var p in w.Originals)
        {
            if (!w.Edit.PropsToRemove.Any(r => r.SourceId == p.Entity.Value)) continue;
            if (Props.Get(p.Entity) != p) return "An object changed. Select it again.";
            if (Props.IdentityState(p.Entity) != PropIdentityState.None) return "An object has special settings. Clear them first, or leave objects out.";
            if (Props.MayChange(ctx.Caller.Player, p.Position, true) is { Ok: false } denied) return denied.Text;
        }
        return null;
    }
    private static CellClipboard WithoutProps(CellClipboard c) => new(c.Bounds.SizeX, c.Bounds.SizeY, c.Bounds.SizeZ, c.Cells, included: c.Included);
    private static string MirrorNote(CellClipboard? c) => c?.HasMirroredAsymmetricProps == true ? " Uneven objects turn to face the other way; their shape can't be mirrored." : "";
    protected static OperationOutcome Refusal(Exception e) => e switch
    {
        ClipboardLimitException => OperationOutcome.Refused(RefusalCode.TooLarge, e.Message),
        ArgumentException => OperationOutcome.Refused(RefusalCode.BadArguments, e.Message),
        OverflowException => OperationOutcome.Refused(RefusalCode.BadArguments, "That reaches too far. Choose a closer point or a smaller area."),
        InvalidDataException => OperationOutcome.Refused(RefusalCode.BadArguments, "That saved blueprint couldn't be read. Choose another."),
        _ => OperationOutcome.Refused(RefusalCode.Unavailable, "That part of the world couldn't be read. Nothing was changed."),
    };
    private static KeyValuePair<string, string>[] Arguments(ShaperArgs args) => args.Items.Where(p => p.Key != "preview.token").OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
    private static string SelectionKey(OperationContext ctx) => ctx.Request.Selection?.ToString() ?? $"held:{ctx.State.Revision}";
    private sealed record Saved(string Token, string Op, KeyValuePair<string, string>[] Args, RequestFlags Flags, long Seed, string Selection, long Expires, Work Work);
    private sealed class Work(string action, CellBox readBox, CellBox footprint, CellClipboard? clipboard, PlacedProp[] originals,
        SCellPos step, int count, bool air, SPasteMode mode, string note, SCellPos? offset)
    {
        public string Action { get; } = action;
        public CellBox ReadBox { get; } = readBox;
        public CellBox Footprint { get; } = footprint;
        public CellClipboard? Clipboard { get; } = clipboard;
        public PlacedProp[] Originals { get; } = originals;
        public SCellPos Step { get; } = step;
        public int Count { get; } = count;
        public bool Air { get; } = air;
        public SPasteMode Mode { get; } = mode;
        public string Note { get; } = note;
        /// <summary>Copy offset to keep: after a turn/mirror, or a cut's own.</summary>
        public SCellPos? Offset { get; } = offset;
        public CellClipboard? Captured { get; set; }
        public ClipboardEdit? Edit { get; set; }
        public KernelPlan? Plan { get; set; }
    }
}

public sealed class CopyOperation(IPropWorld props) : ClipboardOperation(props)
{
    public CopyOperation(ShaperServices s) : this(new KilnPropWorld(() => s.Settings.UnsafeProps)) { }
    public override string Id => "copy";
    public override string DisplayName => "Copy";
    public override OperationTraits Traits => OperationTraits.Read | OperationTraits.NeedsSelection;
}
public sealed class CutOperation(IPropWorld props) : ClipboardOperation(props)
{
    public CutOperation(ShaperServices s) : this(new KilnPropWorld(() => s.Settings.UnsafeProps)) { }
    public override string Id => "cut";
    public override string DisplayName => "Cut";
}
public sealed class PasteOperation(IPropWorld props) : ClipboardOperation(props)
{
    public PasteOperation(ShaperServices s) : this(new KilnPropWorld(() => s.Settings.UnsafeProps)) { }
    public override string Id => "paste";
    public override string DisplayName => "Paste";
}
public sealed class RotateClipboardOperation(IPropWorld props) : ClipboardOperation(props)
{
    public RotateClipboardOperation(ShaperServices s) : this(new KilnPropWorld(() => s.Settings.UnsafeProps)) { }
    public override string Id => "rotate";
    public override string DisplayName => "Turn";
}
public sealed class FlipClipboardOperation(IPropWorld props) : ClipboardOperation(props)
{
    public FlipClipboardOperation(ShaperServices s) : this(new KilnPropWorld(() => s.Settings.UnsafeProps)) { }
    public override string Id => "flip";
    public override string DisplayName => "Mirror";
}
public sealed class StackOperation(IPropWorld props) : ClipboardOperation(props)
{
    public StackOperation(ShaperServices s) : this(new KilnPropWorld(() => s.Settings.UnsafeProps)) { }
    public override string Id => "stack";
    public override string DisplayName => "Repeat";
}
public sealed class MoveOperation(IPropWorld props) : ClipboardOperation(props)
{
    public MoveOperation(ShaperServices s) : this(new KilnPropWorld(() => s.Settings.UnsafeProps)) { }
    public override string Id => "move";
    public override string DisplayName => "Move";
}
