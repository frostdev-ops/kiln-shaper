using System.Globalization;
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
public abstract class ClipboardOperation(IPropWorld props) : ShaperOperation, IShaperWarmUp
{
    protected IPropWorld Props { get; } = props;
    private readonly ConditionalWeakTable<OperationContext, Work> work = new();
    private readonly ConditionalWeakTable<OperationContext, AreaObjectPick> warmed = new();

    /// <summary>perf-mod: copy, cut, repeat, move and Blueprint save read the area's objects (each one's settings and
    /// contents) over ticks before the footprint (<see cref="AreaObjects.PickAsync"/>).</summary>
    public virtual Task? WarmUp(OperationContext ctx)
    {
        string action;
        try { action = ActionFor(ctx.Args); }
        catch (ArgumentException) { return null; }
        // A frozen preview (preview.token) runs what it showed: no new pick.
        if (action is not ("copy" or "cut" or "stack" or "move" or "save") || ctx.Selection is null || !AreaObjects.Wanted(ctx) || !ctx.Grant.Props ||
            ctx.Args.Has("preview.token"))
            return null;
        return Read(ctx, action is "cut" or "move" ? AreaObjectUse.Move : AreaObjectUse.Copy);

        async Task Read(OperationContext c, AreaObjectUse use) => warmed.AddOrUpdate(c, await AreaObjects.PickAsync(c, Props, use));
    }
    private const string PreviewKey = "m11.clipboard.preview";
    public override ShaperTabs Tab => ShaperTabs.Clipboard;
    public override string Usage => Id switch
    {
        "rotate" => "rotate <90|180|270>", "flip" => "flip [east-west|north-south|up-down]",
        "stack" => "stack <count> [direction] [props=no]", "move" => "move <cells> [direction] [props=no] [confirm]",
        "paste" => "paste [merge=yes] [air=yes] [props=no] [at=x,y,z] [dx=0 dy=0 dz=0]", "cut" => "cut [props=no] [confirm]", _ => Id + " [props=no]",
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
            // The group's object limit, checked again for a frozen preview (the server's setting may have changed).
            if (AreaObjects.OverLimit(ctx, ObjectChanges(prepared)) is { } tooMany) { refusal = tooMany; return OperationFootprint.None; }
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
        // Copy, cut, repeat, move and Blueprint save take objects by the one area rule (AreaObjects), which says itself
        // what it leaves out; paste, turn and mirror place the copied ones.
        bool capture = action is "copy" or "cut" or "stack" or "move" or "save";
        string note = "";
        bool includeProps = capture ? AreaObjects.Wanted(ctx) && ctx.Grant.Props : ClipboardArgs.Props(ctx, out note);
        bool air = ClipboardArgs.Air(ctx.Args, action == "move");
        SPasteMode mode = ClipboardArgs.Mode(ctx.Args);
        CellClipboard? clipboard = null;
        PlacedProp[] originals = [];
        CellBox readBox;
        SCellPos step = default;
        SCellPos? offset = null;
        SCellBox size = default;
        Func<CellClipboard, CellClipboard>? transform = null;
        int count = 1;
        PropRecord[] sourceProps = [];
        Func<CellClipboard>? deferred = null;
        if (action == "paste" && Pending(ctx) is { } pending)
        {
            // perf-mod: a blueprint's size, props and offset now; its cells are made off the tick when the request runs.
            offset = pending.Offset;
            size = pending.Bounds;
            sourceProps = includeProps ? pending.Props : [];
            var cells = pending.Cells;
            deferred = includeProps ? cells : () => cells().WithoutProps();
            var at = ClipboardArgs.Target(ctx, offset);
            readBox = new CellBox(at.X, at.Y, at.Z, size.SizeX, size.SizeY, size.SizeZ);
            step = at.ToCore();
        }
        else if (action is "paste" or "rotate" or "flip")
        {
            clipboard = Source(ctx);
            offset = SourceOffset(ctx);
            if (!includeProps) clipboard = clipboard.WithoutProps();
            size = clipboard.Bounds;
            sourceProps = clipboard.Props.ToArray();
            if (action == "rotate")
            {
                int degrees = ClipboardArgs.Int(ctx.Args.NamedOr("degrees", 0), 90, -3600, 3600, "a turn");
                if (degrees % 90 != 0) throw new ArgumentException("Turn by 90, 180 or 270 degrees.");
                offset = ClipboardArgs.Turned(offset, clipboard.Bounds, degrees);
                // perf-mod: the cells turn off the tick in RunAsync; here only the turned size matters.
                transform = c => c.Rotate(degrees);
                if ((degrees % 360 + 360) % 360 / 90 % 2 == 1) size = new(0, 0, 0, size.SizeZ, size.SizeY, size.SizeX);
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
                transform = c => c.Mirror(mirror);
            }
            var at = action == "paste" ? ClipboardArgs.Target(ctx, offset) : ctx.Selection?.Bounds.Min ?? default;
            readBox = new CellBox(at.X, at.Y, at.Z, size.SizeX, size.SizeY, size.SizeZ);
            step = at.ToCore();
        }
        else if (action is "copy" or "cut" or "stack" or "move" or "save")
        {
            if (ctx.Selection is not { } selection) throw new ArgumentException("Select an area first.");
            readBox = selection.Bounds;
            ClipboardArgs.CheckBox(readBox);
            if (action == "save" && readBox.Count > SchemOperation.KilnSchematicCells) throw new ArgumentException(SchemOperation.TooBigForKiln);
            var pick = warmed.TryGetValue(ctx, out var read) ? read : AreaObjects.Pick(ctx, Props, action is "cut" or "move" ? AreaObjectUse.Move : AreaObjectUse.Copy);
            originals = pick.Taken;
            note += pick.Note;
            if (action is "stack" or "move")
            {
                count = ClipboardArgs.Int(AreaObjects.Word(ctx.Args.NamedOr(action == "stack" ? "count" : "cells", 0)), 1, 1, ClipboardArgs.MaxOffset, action == "stack" ? "copies" : "a distance");
                var d = ClipboardArgs.Direction(ctx); var b = readBox;
                step = action == "stack" ? new(d.X * b.SizeX, d.Y * b.SizeY, d.Z * b.SizeZ) : d * count + ClipboardArgs.Offset(ctx.Args);
                var last = b.ToCore().Offset(action == "stack" ? step * count : step).ToKiln();
                readBox = ClipboardArgs.Union(readBox, last);
            }
        }
        else throw new ArgumentException("Choose copy, cut, paste, turn, mirror, stack or move.");
        ClipboardArgs.CheckBox(readBox);
        CellBox footprint = readBox;
        if (sourceProps.Length > 0 && includeProps)
        {
            var positions = sourceProps.Select(p => ClipboardProps.Position(ctx, p with { Position = p.Position + new System.Numerics.Vector3(step.X, step.Y, step.Z) })).ToArray();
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
        if ((ctx.Request.Flags & RequestFlags.Temporary) != 0 && (originals.Length > 0 || sourceProps.Length > 0) && action is not ("copy" or "save" or "rotate" or "flip"))
            throw new ArgumentException("Objects are kept in the world. Turn off Temporary or leave objects out.");
        ClipboardArgs.CheckBox(readBox);
        if (action is "cut") offset = ClipboardArgs.CopyOffset(ctx, readBox);
        return new(action, readBox, footprint, clipboard, originals, step, count, air, mode, note, offset) { Transform = transform, Deferred = deferred, SourceProps = sourceProps.Length };
    }

    /// <summary>perf-mod: a paste source whose cells can wait: its size, props and copy offset now (for the footprint),
    /// the cells when the request runs, off the tick.</summary>
    /// <param name="Bounds">The source's size.</param>
    /// <param name="Props">Its props (local cell coordinates).</param>
    /// <param name="Offset">Its copy offset, if any.</param>
    /// <param name="Cells">Makes the whole clipboard (thread-safe, once).</param>
    protected sealed record PendingSource(SCellBox Bounds, PropRecord[] Props, SCellPos? Offset, Func<CellClipboard> Cells);

    /// <summary>A paste source whose cells can wait (a blueprint not decoded yet), or null to use <see cref="Source"/>.</summary>
    protected virtual PendingSource? Pending(OperationContext ctx) => null;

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
                var source = w.Clipboard!;
                var turned = w.Transform is { } t ? await ctx.OffTick("shaper.turn", _ => t(source)) : source;
                ClipboardStore.Put(ctx, turned, w.Offset);
                if (w.Action == "flip" && ctx.Args.NamedOr("axis", 0) is null)
                    ctx.State.Extra["m11.mirror.next"] = !(ctx.State.Extra.GetValueOrDefault("m11.mirror.next") is true);
                return OperationOutcome.Done($"{DisplayName}: the copied blueprint is ready." + w.Note + MirrorNote(turned));
            }
            if (w.Edit is null)
            {
                var raw = await CellIo.ReadAsync(ctx, w.ReadBox);
                ctx.Cancel.ThrowIfCancellationRequested();
                if (raw.LongLength != w.ReadBox.Count) return OperationOutcome.Refused(RefusalCode.Unavailable, "That part of the world couldn't be read. Nothing was changed.");
                // Tick: occupancy asks (when the world needs them), prop records and the selection; off the tick (perf-mod):
                // the volume, core's plan and the dense plan.
                KilnShaper.Core.CellVolume? asked = null;
                if (KernelOperation.Asks(ctx.World) is { } asks)
                {
                    await ctx.NextTick();
                    ctx.Cancel.ThrowIfCancellationRequested();
                    asked = KernelOperation.Volume(w.ReadBox, raw, asks);
                }
                var records = w.Originals.Select(p => ClipboardProps.Record(ctx, p)).ToArray();
                var selection = ctx.Selection is { } held ? KernelOperation.CoreOf(held) : null;
                var readBox = w.ReadBox;
                var (captured, edit, planned, source) = await ctx.OffTick("shaper.clipboard", cancel =>
                {
                    var src = w.Clipboard ?? w.Deferred?.Invoke();
                    var volume = asked ?? KernelOperation.Volume(readBox, raw);
                    cancel.ThrowIfCancellationRequested();
                    CellClipboard? c = null;
                    ClipboardEdit? e = null;
                    switch (w.Action)
                    {
                        case "copy" or "save": c = CoreClipboardOps.Copy(volume, selection!, records); break;
                        case "cut":
                            var cut = CoreClipboardOps.Cut(volume, selection!, records);
                            c = cut.Clipboard; e = cut.Edit; break;
                        case "paste": e = CoreClipboardOps.Paste(volume, src!, w.Step, w.Mode, w.Air); break;
                        case "stack": e = CoreClipboardOps.Stack(volume, selection!, w.Step, w.Count, records, w.Air); break;
                        case "move": e = CoreClipboardOps.Move(volume, selection!, w.Step, records, w.Air); break;
                    }
                    cancel.ThrowIfCancellationRequested();
                    return (c, e, e is null ? null : KernelPlan.From(e.Cells, readBox), src);
                });
                w.Captured = captured; w.Edit = edit; w.Plan = planned; w.Clipboard = source;
            }
            ctx.Cancel.ThrowIfCancellationRequested();
            if (w.Action is "copy" or "save")
                return ctx.PreviewOnly ? OperationOutcome.Done("Ready to copy this selection.", data: PreviewMarkers.Box(w.ReadBox, ctx.World, DisplayName)) : Captured(ctx, w.Captured!, w.Note);
            if (await ValidateProps(ctx, w) is { } denied) return OperationOutcome.Refused(RefusalCode.WorldRefused, denied);
            var plan = w.Plan!;
            var data = plan.Data().Set("props", w.Edit!.PropsToPlace.Count + w.Edit.PropsToRemove.Count);
            if (ctx.PreviewOnly)
            {
                // Objects that go (cut, move) show as red posts: they have no cells of their own.
                var markers = ProposedSurface.ObjectMarkers(w.Edit.PropsToRemove.Select(p => ctx.World.CellOf(ClipboardProps.Position(ctx, p))));
                int sent = await KernelOperation.SendPreview(ctx, plan, touched: w.Action == "paste", removedObjects: markers);
                string token = Guid.NewGuid().ToString("N");
                ctx.State.Extra[PreviewKey] = new Saved(token, Id, Arguments(ctx.Args), ctx.Request.Flags & ~RequestFlags.Preview,
                    ctx.Request.Seed, SelectionKey(ctx), Environment.TickCount64 + 30_000, w);
                data.Set("faces", sent).Set("preview.token", token);
                // M3 binds preview.token from marker results, including cell-only surface previews.
                PreviewMarkers.Box(w.Footprint, ctx.World, DisplayName, data);
                return OperationOutcome.Done($"{DisplayName} would change {plan.Count:N0} cells and {data.GetInt("props"):N0} objects." + w.Note + MirrorNote(w.Clipboard), data: data);
            }
            if (ctx.Args.Has("preview.token")) ctx.State.Extra.Remove(PreviewKey);
            if (plan.Count == 0 && data.GetInt("props") == 0)
            {
                if (w.Action == "cut") ClipboardStore.Put(ctx, w.Captured!, w.Offset);
                return OperationOutcome.Done("Nothing needed changing." + w.Note, data: data);
            }
            // perf-mod: without props, each changed game chunk is written once in one transaction, paced per tick. A cut or
            // move canceled halfway, or refused in part, is put back (review): half of it would leave the area half moved.
            if (data.GetInt("props") == 0)
            {
                var whole = w.Action is "cut" or "move" ? new EditObjects([]) { PutBackOnCancel = true, AllOrNothing = true } : null;
                var written = await CellIo.WriteAsync(ctx, plan, DisplayName, whole);
                if (whole?.Failure is { } refusedPart)
                    return OperationOutcome.Refused(RefusalCode.WorldRefused,
                        refusedPart + (whole.PutBack ? " Everything was put back." : " Some changes remain; use Undo to put them back."));
                var done = OperationOutcome.FromJob(written, $"{DisplayName}: changed {written.CellsChanged:N0} cells and 0 objects." + w.Note + MirrorNote(w.Clipboard));
                if (done.Ok && written.Succeeded && w.Action == "cut") ClipboardStore.Put(ctx, w.Captured!, w.Offset);
                return done.Ok ? done with { Data = data } : done;
            }
            // perf-mod: on a world with transactions, objects and cells go on one transaction, paced.
            if (ctx.World.DirectCells) return await WithObjectsPaced(ctx, w, plan, data);
            // Start once, then join prop calls through that job's explicit transaction before yielding to the tick.
            // perf-mod: the job covers the changed cells' box, not the whole read box (a 4.19M-cell paste read box was 512 ticks).
            var job = ctx.World.StartJob(plan.Count > 0 ? plan.Box : new CellBox(w.ReadBox.X, w.ReadBox.Y, w.ReadBox.Z, 1, 1, 1), plan.Edit, ctx.Edit);
            using var cancel = ctx.Cancel.Register(job.Cancel);
            string? propFailure = null, goAhead = "";
            try
            {
                if (data.GetInt("props") > 0)
                {
                    bool keepFilled = !AreaObjects.Confirmed(ctx);
                    var options = job.Options;
                    foreach (var p in w.Edit.PropsToPlace)
                    {
                        ctx.Cancel.ThrowIfCancellationRequested();
                        var template = Props.Catalogue.ResolveObject(p.Template)!;
                        if (Props.Place(template, ClipboardProps.Position(ctx, p), ClipboardProps.Rotation(p), uint.MaxValue, options, PropScales.ToPlace(p.Scale)).IsNone)
                        { propFailure = "An object couldn't be placed."; break; }
                    }
                    if (propFailure is null)
                        foreach (var p in w.Edit.PropsToRemove)
                        {
                            // s8-1218: without confirm, Kiln 32.18 checks for items right at the removal and keeps a filled
                            // object; a cut or move goes whole, so that stops it.
                            var r = Props.TryRemove(new(checked((uint)p.SourceId)), options, keepFilled);
                            if (r == PropRemoval.Removed) continue;
                            propFailure = r is PropRemoval.HoldsItems or PropRemoval.ItemsUnreadable ? AreaObjects.KeptFailure(r) : "An object couldn't be removed.";
                            if (r is PropRemoval.HoldsItems or PropRemoval.ItemsUnreadable) goAhead = AreaObjects.GoAheadLine(ctx);
                            break;
                        }
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { propFailure = e is OperationCanceledException ? "Canceled." : "The objects couldn't be changed."; }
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
            if (propFailure is not null) return outcome with { Ok = false, Code = RefusalCode.WorldRefused, Text = propFailure == "Canceled." && result.RollbackComplete ? "Canceled. Nothing was changed."
                : propFailure + (result.RollbackComplete ? " Everything was put back." : " Some changes remain; use Undo to put them back.") + goAhead };
            if (outcome.Ok && w.Action == "cut") ClipboardStore.Put(ctx, w.Captured!, w.Offset);
            return outcome with { Data = data };
        }
        catch (Exception e) when (e is ArgumentException or OverflowException or InvalidDataException or KilnUnavailableException or NotSupportedException or TimeoutException or BuildException)
        { return Refusal(e); }
    }

    /// <summary>perf-mod: objects placed, then objects removed, then the cells, on one transaction (one undo entry), at
    /// most <see cref="ShaperServerSettings.EditObjectsPerTick"/> objects a tick. An object removed is checked again just
    /// before (it was checked before the first write, a few ticks earlier). A failed call, or a cancel while the objects
    /// go, puts everything back, as the job path did; a cancel during the cells keeps what was written, except for a cut or
    /// move, which goes back whole.</summary>
    private async Task<OperationOutcome> WithObjectsPaced(OperationContext ctx, Work w, KernelPlan plan, ShaperArgs data)
    {
        bool confirmed = AreaObjects.Confirmed(ctx);
        var originals = w.Originals.ToDictionary(p => (ulong)p.Entity.Value);
        var calls = new List<Func<BuildOptions, ObjectCall>>(w.Edit!.PropsToPlace.Count + w.Edit.PropsToRemove.Count);
        foreach (var p in w.Edit.PropsToPlace)
        {
            var template = Props.Catalogue.ResolveObject(p.Template)!;
            var at = ClipboardProps.Position(ctx, p);
            var turn = ClipboardProps.Rotation(p);
            var size = PropScales.ToPlace(p.Scale);
            calls.Add(options => Props.Place(template, at, turn, uint.MaxValue, options, size).IsNone ? ObjectCall.Fail("An object couldn't be placed.") : ObjectCall.Ok);
        }
        string goAhead = "";
        foreach (var p in w.Edit.PropsToRemove)
        {
            var entity = new EntityId(checked((uint)p.SourceId));
            var was = originals.GetValueOrDefault(p.SourceId);
            calls.Add(options =>
            {
                if (was is not null && (Props.Get(entity) != was || !confirmed && Props.ItemsInside(entity) is not 0))
                    return ObjectCall.Fail("An object changed. Select it again.");
                // s8-1218: without confirm, Kiln 32.18 checks for items right at the removal and keeps a filled object; a
                // cut or move goes whole, so that stops it.
                var r = Props.TryRemove(entity, options, keepFilled: !confirmed);
                if (r == PropRemoval.Removed) return ObjectCall.Ok;
                if (r is not (PropRemoval.HoldsItems or PropRemoval.ItemsUnreadable)) return ObjectCall.Fail("An object couldn't be removed.");
                goAhead = AreaObjects.GoAheadLine(ctx);
                return ObjectCall.Fail(AreaObjects.KeptFailure(r));
            });
        }
        var edit = new EditObjects(calls) { PutBackOnCancel = true, AllOrNothing = w.Action is "cut" or "move" };
        var result = await CellIo.WriteAsync(ctx, plan, DisplayName, edit);
        if (edit.Failure is { } failure)
            return OperationOutcome.Refused(RefusalCode.WorldRefused,
                failure + (edit.PutBack ? " Everything was put back." : " Some changes remain; use Undo to put them back.") + goAhead);
        // review: objects placed before the cancel came count too, even with no cell written yet.
        var outcome = result.Partial && (result.CellsChanged > 0 || edit.Done > 0)
            ? OperationOutcome.Done(string.Create(CultureInfo.InvariantCulture,
                $"Stopped partway{(result.Canceled || string.IsNullOrWhiteSpace(result.Reason) ? "" : " (" + result.Reason.TrimEnd('.') + ")")}: {result.CellsChanged:N0} cells changed and {AreaObjects.Objects(edit.Done)} moved or placed. Undo takes them back."),
                result.CellsChanged, result.JournalId)
            : OperationOutcome.FromJob(result, $"{DisplayName}: changed {result.CellsChanged:N0} cells and {edit.Done:N0} objects." + w.Note + MirrorNote(w.Clipboard));
        if (outcome.Ok && result.Succeeded && w.Action == "cut") ClipboardStore.Put(ctx, w.Captured!, w.Offset);
        return outcome.Ok ? outcome with { Data = data } : outcome;
    }

    /// <summary>The objects are still as checked and may change, a few hundred a tick (perf-mod: an edit near the object
    /// limit no longer reads thousands of containers in one tick). Null when fine, else the words.</summary>
    private async Task<string?> ValidateProps(OperationContext ctx, Work w)
    {
        if (w.Edit is null) return null;
        var pace = new CellIo.Pacer(ctx, 4 * CellIo.ObjectsPerTick(ctx));
        foreach (var p in w.Edit.PropsToPlace)
        {
            await pace.Step();
            if (Props.Catalogue.ResolveObject(p.Template) is null) return "One of the objects can't be placed on this server. Leave objects out with props=no.";
            if (!PropScales.IsNormal(p.Scale) && !Props.ScaleAvailable)
                return "This server can't place objects at a different size. Leave objects out.";
            if (!w.Footprint.Contains(ctx.World.CellOf(ClipboardProps.Position(ctx, p)))) return "An object reaches outside the checked area. Preview again.";
            if (Props.MayChange(ctx.Caller.Player, ClipboardProps.Position(ctx, p), false) is { Ok: false } denied) return denied.Text;
        }
        bool confirmed = AreaObjects.Confirmed(ctx);
        var removed = w.Edit.PropsToRemove.Select(r => r.SourceId).ToHashSet();
        foreach (var p in w.Originals)
        {
            if (!removed.Contains(p.Entity.Value)) continue;
            await pace.Step();
            if (Props.Get(p.Entity) != p) return "An object changed. Select it again.";
            if (Props.IdentityState(p.Entity) != PropIdentityState.None) return "An object has special settings. Clear them first, or leave objects out.";
            // Items put in a container after the preview (or while the area was read) would be destroyed with it.
            if (!confirmed && Props.ItemsInside(p.Entity) is not 0) return "A container changed since the preview. Preview again.";
            if (Props.MayChange(ctx.Caller.Player, p.Position, true) is { Ok: false } denied) return denied.Text;
        }
        return null;
    }
    /// <summary>The objects the edit places or removes (a move counts once), for the group's <c>MaxPropsPerEdit</c>.</summary>
    private static int ObjectChanges(Work w) => w.Action switch
    {
        "cut" or "move" => w.Originals.Length,
        "stack" => (int)Math.Min(int.MaxValue, (long)w.Originals.Length * w.Count),
        "paste" => w.Clipboard?.Props.Length ?? w.SourceProps,
        _ => 0,
    };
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
        public CellClipboard? Clipboard { get; set; } = clipboard;
        /// <summary>perf-mod: makes <see cref="Clipboard"/> off the tick (a blueprint's cells), when it is still null.</summary>
        public Func<CellClipboard>? Deferred { get; init; }
        /// <summary>The objects the source places (a deferred blueprint's, before its cells are made).</summary>
        public int SourceProps { get; init; }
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
        /// <summary>perf-mod: a turn or mirror of <see cref="Clipboard"/>, done off the tick when the request runs.</summary>
        public Func<CellClipboard, CellClipboard>? Transform { get; init; }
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
