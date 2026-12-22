using System.Globalization;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Site;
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
        try
        {
            action = ActionFor(ctx.Args);
            // A frozen preview (preview.token) runs what it showed: no new pick.
            if (action is not ("copy" or "cut" or "stack" or "move" or "save") || ctx.Selection is null || !AreaObjects.Wanted(ctx) || !ctx.Grant.Props ||
                ctx.Args.Has("preview.token"))
                return null;
        }
        catch (ArgumentException) { return null; }
        return Read(ctx, action is "cut" or "move" ? AreaObjectUse.Move : AreaObjectUse.Copy);

        async Task Read(OperationContext c, AreaObjectUse use) => warmed.AddOrUpdate(c, await AreaObjects.PickAsync(c, Props, use));
    }
    private const string PreviewKey = "m11.clipboard.preview";

    /// <summary>1.5.1: in the answer to a turn or mirror (R, M, the panel's chips, <c>//rotate</c> and <c>//flip</c> typed in
    /// chat): the clipboard changed, so a paste preview on the player's screen is built again (a chat command's answer goes
    /// to the client for it, <c>ShaperServer.ToClient</c>).</summary>
    public const string TurnedKey = "clipboard.turned";

    // The paste's source revision a preview was made from (a paste only; other operations don't read the clipboard).
    private long ClipboardRevision(OperationContext ctx) => Id == "paste" ? (ctx.State.Clipboard as ClipboardStore)?.Revision ?? 0 : 0;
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
    protected virtual Task<OperationOutcome> Captured(OperationContext ctx, CellClipboard clipboard, string note)
    {
        ClipboardStore.Put(ctx, clipboard, ClipboardArgs.CopyOffset(ctx, ctx.Selection!.Bounds));
        return Task.FromResult(OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.clipboard.copied", clipboard.Bounds.Count, clipboard.Props.Length) + note));
    }

    public override OperationFootprint Footprint(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        try
        {
            if (ActionFor(ctx.Args) == "paste")
            {
                var pending = Pending(ctx);
                CellClipboard? clip = pending is null ? Source(ctx) : null;
                bool isSite = pending is not null
                    ? (ctx.Args.Has(SiteArgs.Site) ? ClipboardArgs.Bool(ctx.Args, SiteArgs.Site, false) : pending.HasSite || SiteArgs.IsSiteMode(ctx.Args, null))
                    : SiteArgs.IsSiteMode(ctx.Args, clip);
                if (isSite)
                {
                    var size = pending?.Bounds ?? clip!.Bounds;
                    var offset = pending is not null ? pending.Offset : SourceOffset(ctx);
                    int propCount = pending?.Props.Length ?? clip!.Props.Length;
                    return SitePasteRunner.Footprint(ctx, Id, clip, size, offset, propCount, ClipboardRevision(ctx), out refusal);
                }
            }
            Work prepared;
            if (!ctx.PreviewOnly && ctx.Args.Get("preview.token") is { } token)
            {
                if (ctx.State.Extra.GetValueOrDefault(PreviewKey) is not Saved saved || saved.Token != token || saved.Op != Id ||
                    saved.Expires < Environment.TickCount64 || saved.Seed != ctx.Request.Seed ||
                    saved.Flags != (ctx.Request.Flags & ~RequestFlags.Preview) || saved.Selection != SelectionKey(ctx) ||
                    !saved.Args.SequenceEqual(Arguments(ctx.Args)))
                    throw new TextArgumentException(TextRef.Of("ops.clipboard.preview_expired"));
                // 1.5.1: the clipboard turned (//rotate, //flip typed in chat, the panel's chips) or changed after the paste was
                // previewed: the frozen plan would place the old one.
                if (saved.Work.SourceRevision != ClipboardRevision(ctx))
                    throw new TextArgumentException(TextRef.Of("ops.clipboard.preview_clipboard_changed"));
                prepared = saved.Work;
                // Rights may have changed since preview. Never let a frozen plan bypass a revoked prop right.
                if (!ctx.Grant.Props && (prepared.Edit?.PropsToPlace.Count > 0 || prepared.Edit?.PropsToRemove.Count > 0))
                    prepared = Prepare(ctx);
            }
            else prepared = Prepare(ctx);
            // The group's object limit, checked again for a frozen preview (the server's setting may have changed).
            if (AreaObjects.OverLimit(ctx, ObjectChanges(prepared)) is { } tooMany) { refusal = tooMany; return OperationFootprint.None; }
            work.Remove(ctx); work.Add(ctx, prepared);
            if (prepared.Action is "rotate" or "flip") return OperationFootprint.None;
            var footprint = new OperationFootprint(prepared.Footprint, prepared.ReadBox.Count);
            // Copying a build and saving it as a Blueprint keep to the bases an edit there keeps to (a base's owner decides who
            // takes it along). An edit and a preview are checked by the request itself.
            if (prepared.Action is "copy" or "save" && !ctx.PreviewOnly &&
                ctx.AreaCheck?.Invoke(footprint, OperationTraits.Read, RequestFlags.None) is { } inBase) { refusal = inBase; return OperationFootprint.None; }
            return footprint;
        }
        catch (Exception e) when (e is ArgumentException or OverflowException or InvalidDataException or KilnUnavailableException or InvalidOperationException)
        {
            refusal = Refusal(e, ctx.Language); return OperationFootprint.None;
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
        int count = 1, keptItems = 0;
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
                int degrees = ClipboardArgs.Int(ctx.Args.NamedOr("degrees", 0), 90, -3600, 3600, "turn");
                if (degrees % 90 != 0) throw new TextArgumentException(TextRef.Of("ops.rotate.bad_turn"));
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
                    "up-down" or "y" => MirrorAxis.UpDown, _ => throw new TextArgumentException(TextRef.Of("ops.flip.bad_axis")),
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
            if (ctx.Selection is not { } selection) throw new TextArgumentException(TextRef.Of("ops.kernel.select_first"));
            readBox = selection.Bounds;
            ClipboardArgs.CheckBox(readBox);
            var pick = warmed.TryGetValue(ctx, out var read) ? read : AreaObjects.Pick(ctx, Props, action is "cut" or "move" ? AreaObjectUse.Move : AreaObjectUse.Copy);
            originals = pick.Taken;
            keptItems = pick.KeptItems;
            note += pick.Note;
            if (action is "stack" or "move")
            {
                count = ClipboardArgs.Int(AreaObjects.Word(ctx.Args.NamedOr(action == "stack" ? "count" : "cells", 0)), 1, 1, ClipboardArgs.MaxOffset, action == "stack" ? "copies" : "distance");
                var d = ClipboardArgs.Direction(ctx); var b = readBox;
                step = action == "stack" ? new(d.X * b.SizeX, d.Y * b.SizeY, d.Z * b.SizeZ) : d * count + ClipboardArgs.Offset(ctx.Args);
                var last = b.ToCore().Offset(action == "stack" ? step * count : step).ToKiln();
                readBox = ClipboardArgs.Union(readBox, last);
            }
        }
        else throw new TextArgumentException(TextRef.Of("ops.clipboard.bad_action"));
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
            throw new TextArgumentException(TextRef.Of("ops.clipboard.temporary_objects"));
        ClipboardArgs.CheckBox(readBox);
        if (action is "cut") offset = ClipboardArgs.CopyOffset(ctx, readBox);
        return new(action, readBox, footprint, clipboard, originals, step, count, air, mode, note, offset)
        { Transform = transform, Deferred = deferred, SourceProps = sourceProps.Length, SourceRevision = ClipboardRevision(ctx), KeptItems = keptItems };
    }

    /// <summary>perf-mod: a paste source whose cells can wait: its size, props and copy offset now (for the footprint),
    /// the cells when the request runs, off the tick.</summary>
    /// <param name="Bounds">The source's size.</param>
    /// <param name="Props">Its props (local cell coordinates).</param>
    /// <param name="Offset">Its copy offset, if any.</param>
    /// <param name="Cells">Makes the whole clipboard (thread-safe, once).</param>
    protected sealed record PendingSource(SCellBox Bounds, PropRecord[] Props, SCellPos? Offset, Func<CellClipboard> Cells, bool HasSite = false);

    /// <summary>A paste source whose cells can wait (a blueprint not decoded yet), or null to use <see cref="Source"/>.</summary>
    protected virtual PendingSource? Pending(OperationContext ctx) => null;

    /// <summary>brush-stutter-review: every object's collider box by entity, or null when one can't be measured (a clipboard keeps
    /// bounds for all its objects or none). Measuring one object reads every loaded entity, so the area is asked once for all
    /// of them; only an object whose body lies wholly outside the area it stands in is measured on its own.</summary>
    private Dictionary<ulong, WorldAabb>? MeasureColliders(OperationContext ctx, ISitePropBoundsProvider provider, CellBox area, PlacedProp[] objects)
    {
        var found = new Dictionary<ulong, WorldAabb>(objects.Length);
        foreach (var hit in provider.OverlapsCollider(ctx.World.CornerOf(area.Min), ctx.World.CornerOf(area.End)).Matches)
            if (hit.Collider is { } body) found[hit.Prop.Entity.Value] = body;
        var measured = new Dictionary<ulong, WorldAabb>(objects.Length);
        foreach (var o in objects)
        {
            if (Props.Get(o.Entity) != o) return null;
            if (!found.TryGetValue(o.Entity.Value, out var body))
            {
                if (provider.MeasureCollider(o.Entity) is not { } alone) return null;
                body = alone;
            }
            measured[o.Entity.Value] = body;
        }
        return measured;
    }

    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (ActionFor(ctx.Args) == "paste")
        {
            var pending = Pending(ctx);
            CellClipboard? clip = pending is null ? Source(ctx) : null;
            bool isSite = pending is not null
                ? (ctx.Args.Has(SiteArgs.Site) ? ClipboardArgs.Bool(ctx.Args, SiteArgs.Site, false) : pending.HasSite || SiteArgs.IsSiteMode(ctx.Args, null))
                : SiteArgs.IsSiteMode(ctx.Args, clip);
            if (isSite)
            {
                var sourceClip = clip ?? await ctx.OffTick("shaper.site.decode", _ => pending!.Cells());
                var offset = pending is not null ? pending.Offset : SourceOffset(ctx);
                try { return await SitePasteRunner.RunAsync(ctx, Id, sourceClip, offset, Props, ClipboardRevision(ctx)); }
                catch (Exception e) when (e is ArgumentException or OverflowException or InvalidDataException or KilnUnavailableException or NotSupportedException or TimeoutException or BuildException)
                { return Refusal(e, ctx.Language); }
            }
        }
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
                if (ctx.PreviewOnly) return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.clipboard.ready_to_turn"), data: PreviewMarkers.Box(w.ReadBox, ctx.World, OperationText.Name(this, ctx.Language)));
                var source = w.Clipboard!;
                var turned = w.Transform is { } t ? await ctx.OffTick("shaper.turn", _ => t(source)) : source;
                ClipboardStore.Put(ctx, turned, w.Offset);
                if (w.Action == "flip" && ctx.Args.NamedOr("axis", 0) is null)
                    ctx.State.Extra["m11.mirror.next"] = !(ctx.State.Extra.GetValueOrDefault("m11.mirror.next") is true);
                return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.clipboard.turned", OperationText.Name(this, ctx.Language)) + w.Note + MirrorNote(turned, ctx.Language),
                    data: new ShaperArgs().Set(TurnedKey, 1));
            }
            if (w.Edit is null)
            {
                var raw = await CellIo.ReadAsync(ctx, w.ReadBox);
                ctx.Cancel.ThrowIfCancellationRequested();
                if (raw.LongLength != w.ReadBox.Count) return OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.cells.unreadable"));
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
                Dictionary<ulong, WorldAabb>? measuredColliders = null;
                if (w.Action is "copy" or "cut" or "save" && w.Originals.Length > 0 && Props is ISitePropBoundsProvider boundsProvider)
                    measuredColliders = MeasureColliders(ctx, boundsProvider, w.ReadBox, w.Originals);
                double cellSize = ctx.World.CellSize;
                var selectionLowCorner = ctx.Selection is { } selBox ? ctx.World.CornerOf(selBox.Bounds.Min) : default;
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
                    if (c is not null && c.Props.Length > 0 && measuredColliders is not null)
                    {
                        var propBounds = new SitePropBounds[c.Props.Length];
                        bool allMeasured = true;
                        for (int i = 0; i < c.Props.Length; i++)
                        {
                            var pr = c.Props[i];
                            if (!measuredColliders.TryGetValue(pr.SourceId, out var worldBox)) { allMeasured = false; break; }
                            var local = new SitePropBounds(
                                worldBox.Min.X - selectionLowCorner.X,
                                worldBox.Min.Y - selectionLowCorner.Y,
                                worldBox.Min.Z - selectionLowCorner.Z,
                                worldBox.Max.X - selectionLowCorner.X,
                                worldBox.Max.Y - selectionLowCorner.Y,
                                worldBox.Max.Z - selectionLowCorner.Z)
                                .ExpandedToInclude(pr.Position.X * cellSize, pr.Position.Y * cellSize, pr.Position.Z * cellSize);
                            if (!local.Valid) { allMeasured = false; break; }
                            propBounds[i] = local;
                        }
                        if (allMeasured) c = c.WithPropBounds(propBounds);
                    }
                    cancel.ThrowIfCancellationRequested();
                    return (c, e, e is null ? null : KernelPlan.From(e.Cells, readBox), src);
                });
                w.Captured = captured; w.Edit = edit; w.Plan = planned; w.Clipboard = source;
            }
            ctx.Cancel.ThrowIfCancellationRequested();
            if (w.Action is "copy" or "save")
                return ctx.PreviewOnly ? OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.clipboard.ready_to_copy"), data: PreviewMarkers.Box(w.ReadBox, ctx.World, OperationText.Name(this, ctx.Language))) : await Captured(ctx, w.Captured!, w.Note);
            // Asked at each run, a frozen preview's too: what stands there may have changed since.
            w.Placing = w.Action is "paste" or "stack" ? await NotYetThere(ctx, w.Edit!.PropsToPlace) : w.Edit!.PropsToPlace;
            if (await ValidateProps(ctx, w) is { } denied) return OperationOutcome.Refused(RefusalCode.WorldRefused, denied);
            var plan = w.Plan!;
            var data = plan.Data().Set("props", w.Placing.Count + w.Edit.PropsToRemove.Count);
            int standing = w.Edit.PropsToPlace.Count - w.Placing.Count;
            string note = w.Note + (standing > 0 ? " " + ShaperLocale.In(ctx.Language, "ops.clipboard.already_there", AreaObjects.Objects(ctx.Language, standing)) : "") +
                OutsideBases.Note(ctx, w.Placing.Select(p => ClipboardProps.Position(ctx, p)).ToArray());
            if (ctx.PreviewOnly)
            {
                string costNote = MaterialCostGate.IsActive(ctx)
                    ? MaterialCostGate.PreviewNote(ctx, MaterialCostGate.Evaluate(ctx, await Costs(ctx, plan, w), w.Footprint), data)
                    : "";
                // Objects that go (cut, move) show as red posts: they have no cells of their own.
                var markers = ProposedSurface.ObjectMarkers(w.Edit.PropsToRemove.Select(p => ctx.World.CellOf(ClipboardProps.Position(ctx, p))));
                int sent = await KernelOperation.SendPreview(ctx, plan, touched: w.Action == "paste", removedObjects: markers);
                string token = Guid.NewGuid().ToString("N");
                long expires = Environment.TickCount64 + 30_000;
                var saved = new Saved(token, Id, Arguments(ctx.Args), ctx.Request.Flags & ~RequestFlags.Preview, ctx.Request.Seed, SelectionKey(ctx), expires, w);
                if (ctx.Services is { } services) ClipboardMemory.For(services).Keep(ctx.State, PreviewKey, saved, expires);
                else ctx.State.Extra[PreviewKey] = saved;
                data.Set("faces", sent).Set("preview.token", token);
                if (w.KeptItems > 0) data.Set(AreaObjects.KeptItemsKey, w.KeptItems);
                // M3 binds preview.token from marker results, including cell-only surface previews.
                PreviewMarkers.Box(w.Footprint, ctx.World, OperationText.Name(this, ctx.Language), data);
                return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.clipboard.would", OperationText.Name(this, ctx.Language), plan.Count, data.GetInt("props")) + note + MirrorNote(w.Clipboard, ctx.Language) + costNote, data: data);
            }
            if (ctx.Args.Has("preview.token")) ctx.State.Extra.Remove(PreviewKey);
            if (plan.Count == 0 && data.GetInt("props") == 0)
            {
                if (w.Action == "cut") ClipboardStore.Put(ctx, w.Captured!, w.Offset);
                return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.clipboard.nothing_needed") + note, data: data);
            }
            var (payment, costRefusal) = await MaterialCostGate.ChargeAsync(ctx, await Costs(ctx, plan, w), w.Footprint);
            if (costRefusal is not null) return costRefusal;
            // perf-mod: without props, each changed game chunk is written once in one transaction, paced per tick. A cut or
            // move canceled halfway, or refused in part, is put back (review): half of it would leave the area half moved.
            if (data.GetInt("props") == 0)
            {
                var whole = w.Action is "cut" or "move" ? new EditObjects([]) { PutBackOnCancel = true, AllOrNothing = true, MovedBy = Moved(w) } : null;
                var tracker = MaterialWriteTracker.For(payment!, ctx.World, plan);
                JobOutcome written;
                var before = StoppedWrite.Entries(ctx);
                try { written = await CellIo.WriteAsync(ctx, plan, OperationText.Name(this, ctx.Language), whole, onWritten: tracker?.Handler); }
                catch (Exception e) when (StoppedWrite.Is(e)) { return await StoppedWrite.OutcomeAsync(ctx, e, before, payment!, tracker, objects: 0); }
                catch
                {
                    await payment!.RefundAsync();
                    throw;
                }
                if (whole?.Failure is { } refusedPart)
                {
                    string failRefund = await MaterialCostGate.RefundUnusedAsync(ctx, payment!, whole.PutBack, written.CellsChanged, tracker?.Written);
                    return OperationOutcome.Refused(RefusalCode.WorldRefused, refusedPart + " " + KernelOperation.PutBackWords(ctx, whole.PutBack) + failRefund);
                }
                string cellRefund = await MaterialCostGate.RefundUnusedAsync(ctx, payment!, written.RollbackComplete, written.CellsChanged, tracker?.Written);
                var done = OperationOutcome.FromJob(written, ShaperLocale.In(ctx.Language, "ops.clipboard.did", OperationText.Name(this, ctx.Language), written.CellsChanged, 0)
                    + note + MirrorNote(w.Clipboard, ctx.Language), ctx.Language);
                if (cellRefund.Length > 0) done = done with { Text = done.Text + cellRefund };
                if (done.Ok && written.Succeeded && w.Action == "cut") ClipboardStore.Put(ctx, w.Captured!, w.Offset);
                return done.Ok ? done with { Data = data } : done;
            }
            // perf-mod: on a world with transactions, objects and cells go on one transaction, paced.
            if (ctx.World.DirectCells) return await WithObjectsPaced(ctx, w, plan, data, payment!, note);
            // Start once, then join prop calls through that job's explicit transaction before yielding to the tick.
            // perf-mod: the job covers the changed cells' box, not the whole read box (a 4.19M-cell paste read box was 512 ticks).
            IShaperJob job;
            try { job = ctx.World.StartJob(plan.Count > 0 ? plan.Box : new CellBox(w.ReadBox.X, w.ReadBox.Y, w.ReadBox.Z, 1, 1, 1), plan.Edit, ctx.Edit); }
            catch
            {
                await payment!.RefundAsync();
                throw;
            }
            using var cancel = ctx.Cancel.Register(job.Cancel);
            string? propFailure = null, goAhead = "";
            bool canceled = false;
            List<(Task<bool> Guard, Func<BuildOptions, bool, bool>? Undo)>? guards = null;
            try
            {
                if (data.GetInt("props") > 0)
                {
                    bool keepFilled = !AreaObjects.Confirmed(ctx);
                    var options = job.Options;
                    foreach (var p in w.Placing)
                    {
                        ctx.Cancel.ThrowIfCancellationRequested();
                        var template = Props.Catalogue.ResolveObject(p.Template)!;
                        var placed = PlaceCopy(ctx, w, template, ClipboardProps.Position(ctx, p), ClipboardProps.Rotation(p), options, PropScales.ToPlace(p.Scale));
                        if (placed.Failure is not null) { propFailure = placed.Failure; break; }
                        if (placed.Confirmation is { } guard) (guards ??= []).Add((guard, placed.UndoUnconfirmed));
                    }
                    if (propFailure is null)
                        foreach (var p in w.Edit.PropsToRemove)
                        {
                            // s8-1218: without confirm, Kiln 32.18 checks for items right at the removal and keeps a filled
                            // object; a cut or move goes whole, so that stops it.
                            var r = Props.TryRemove(new(checked((uint)p.SourceId)), options, keepFilled);
                            if (r == PropRemoval.Removed) continue;
                            propFailure = r is PropRemoval.HoldsItems or PropRemoval.ItemsUnreadable ? AreaObjects.KeptFailure(r, ctx.Language) : ShaperLocale.In(ctx.Language, "ops.objects.remove_failed");
                            if (r is PropRemoval.HoldsItems or PropRemoval.ItemsUnreadable) goAhead = AreaObjects.GoAheadLine(ctx);
                            break;
                        }
                    // Join all of the job's prop calls before yielding. A refused guard cancels the entire job.
                    if (guards is not null && propFailure is null && (await Task.WhenAll(guards.Select(g => g.Guard))).Contains(false))
                        propFailure = ShaperLocale.In(ctx.Language, "props.failed.empty_copy");
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                canceled = e is OperationCanceledException;
                propFailure = canceled ? ShaperLocale.In(ctx.Language, "ops.kernel.canceled") : ShaperLocale.In(ctx.Language, "ops.cells.objects_unchanged");
            }
            if (propFailure is not null) job.Cancel();
            int tick = 0;
            while (!job.Completed.IsCompleted)
            {
                if (tick++ % OperationContext.ProgressEveryTicks == 0) ctx.Progress(job.RollingBack ? ShaperJobState.RollingBack : ShaperJobState.Running, job.Processed, job.Total, OperationText.Name(this, ctx.Language));
                await ctx.NextTick();
            }
            var result = await job.Completed;
            bool putBack = result.RollbackComplete;
            if (propFailure is not null && !putBack)
            {
                // Awaiting async chest guards can let the job commit before Cancel() arrives; undo that entry.
                if (result.JournalId != 0)
                {
                    try
                    {
                        var undo = await ctx.World.UndoEntry(result.JournalId);
                        putBack = undo is { Complete: true };
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        ctx.Services?.Log($"Kiln Shaper: a refused edit couldn't be put back ({e.Message}).");
                    }
                }
                else if (guards is not null && !canceled)
                {
                    var undoOpts = new BuildOptions { Actor = ctx.Edit.Actor, Flags = KilnBuildWorld.Flags(ctx.Edit), Journal = false };
                    foreach (var (guard, undoUnconfirmed) in guards)
                        if (undoUnconfirmed is not null && (!guard.IsCompletedSuccessfully || !guard.Result))
                            undoUnconfirmed(undoOpts, true);
                }
            }
            await ctx.NextTick();
            ctx.Progress(ShaperJobState.Done, job.Processed, job.Total, OperationText.Name(this, ctx.Language));
            string jobRefund = await MaterialCostGate.RefundUnusedAsync(ctx, payment!, putBack, result.CellsChanged);
            var outcome = OperationOutcome.FromJob(result, ShaperLocale.In(ctx.Language, "ops.clipboard.did", OperationText.Name(this, ctx.Language), result.CellsChanged, data.GetInt("props"))
                + note + MirrorNote(w.Clipboard, ctx.Language), ctx.Language);
            if (propFailure is not null) return outcome with { Ok = false, Code = RefusalCode.WorldRefused, Text = (canceled && putBack
                ? ShaperLocale.In(ctx.Language, "errors.canceled_nothing_changed") : propFailure + " " + KernelOperation.PutBackWords(ctx, putBack) + goAhead) + jobRefund };
            if (jobRefund.Length > 0) outcome = outcome with { Text = outcome.Text + jobRefund };
            if (outcome.Ok && w.Action == "cut") ClipboardStore.Put(ctx, w.Captured!, w.Offset);
            return outcome with { Data = data };
        }
        catch (Exception e) when (e is ArgumentException or OverflowException or InvalidDataException or KilnUnavailableException or NotSupportedException or TimeoutException or BuildException)
        { return Refusal(e, ctx.Language); }
    }

    /// <summary>perf-mod: objects placed, then objects removed, then the cells, on one transaction (one undo entry), at
    /// most <see cref="ShaperServerSettings.EditObjectsPerTick"/> objects a tick. An object removed is checked again just
    /// before (it was checked before the first write, a few ticks earlier). A failed call, or a cancel while the objects
    /// go, puts everything back, as the job path did; a cancel during the cells keeps what was written, except for a cut or
    /// move, which goes back whole.</summary>
    private async Task<OperationOutcome> WithObjectsPaced(OperationContext ctx, Work w, KernelPlan plan, ShaperArgs data, MaterialPayment payment, string note)
    {
        bool confirmed = AreaObjects.Confirmed(ctx);
        var originals = w.Originals.ToDictionary(p => (ulong)p.Entity.Value);
        var calls = new List<Func<BuildOptions, ObjectCall>>(w.Placing.Count + w.Edit!.PropsToRemove.Count);
        foreach (var p in w.Placing)
        {
            var template = Props.Catalogue.ResolveObject(p.Template)!;
            var at = ClipboardProps.Position(ctx, p);
            var turn = ClipboardProps.Rotation(p);
            var size = PropScales.ToPlace(p.Scale);
            calls.Add(options => PlaceCopy(ctx, w, template, at, turn, options, size));
        }
        string goAhead = "";
        foreach (var p in w.Edit.PropsToRemove)
        {
            var entity = new EntityId(checked((uint)p.SourceId));
            var was = originals.GetValueOrDefault(p.SourceId);
            calls.Add(options =>
            {
                if (was is not null && (Props.Get(entity) != was || !confirmed && Props.ItemsInside(entity) is not 0))
                    return ObjectCall.Fail(ShaperLocale.In(ctx.Language, "ops.clipboard.object_changed"));
                // s8-1218: without confirm, Kiln 32.18 checks for items right at the removal and keeps a filled object; a
                // cut or move goes whole, so that stops it.
                var r = Props.TryRemove(entity, options, keepFilled: !confirmed);
                if (r == PropRemoval.Removed) return ObjectCall.Ok;
                if (r is not (PropRemoval.HoldsItems or PropRemoval.ItemsUnreadable)) return ObjectCall.Fail(ShaperLocale.In(ctx.Language, "ops.objects.remove_failed"));
                goAhead = AreaObjects.GoAheadLine(ctx);
                return ObjectCall.Fail(AreaObjects.KeptFailure(r, ctx.Language));
            });
        }
        var edit = new EditObjects(calls) { PutBackOnCancel = true, AllOrNothing = w.Action is "cut" or "move", MovedBy = Moved(w) };
        string name = OperationText.Name(this, ctx.Language);
        var tracker = MaterialWriteTracker.For(payment, ctx.World, plan);
        JobOutcome result;
        var before = StoppedWrite.Entries(ctx);
        try { result = await CellIo.WriteAsync(ctx, plan, name, edit, onWritten: tracker?.Handler); }
        catch (Exception e) when (StoppedWrite.Is(e)) { return await StoppedWrite.OutcomeAsync(ctx, e, before, payment, tracker, edit.Done); }
        catch
        {
            await payment.RefundAsync();
            throw;
        }
        if (edit.Failure is { } failure)
        {
            string failRefund = await MaterialCostGate.RefundUnusedAsync(ctx, payment, edit.PutBack, result.CellsChanged, tracker?.Written);
            return OperationOutcome.Refused(RefusalCode.WorldRefused, failure + " " + KernelOperation.PutBackWords(ctx, edit.PutBack) + goAhead + failRefund);
        }
        string refundNote = await MaterialCostGate.RefundUnusedAsync(ctx, payment, result.RollbackComplete, result.CellsChanged, tracker?.Written);
        // review: objects placed before the cancel came count too, even with no cell written yet.
        var outcome = result.Partial && (result.CellsChanged > 0 || edit.Done > 0)
            ? OperationOutcome.Done(StoppedPartway(ctx.Language, result, AreaObjects.Objects(ctx.Language, edit.Done)), result.CellsChanged, result.JournalId)
            : OperationOutcome.FromJob(result, ShaperLocale.In(ctx.Language, "ops.clipboard.did", name, result.CellsChanged, edit.Done) + note + MirrorNote(w.Clipboard, ctx.Language), ctx.Language);
        if (refundNote.Length > 0) outcome = outcome with { Text = outcome.Text + refundNote };
        if (outcome.Ok && result.Succeeded && w.Action == "cut") ClipboardStore.Put(ctx, w.Captured!, w.Offset);
        return outcome.Ok ? outcome with { Data = data } : outcome;
    }

    /// <summary>What the edit's cells cost, per material; empty while building is free (counting visits every changed cell).</summary>
    private static async Task<Dictionary<byte, long>> Costs(OperationContext ctx, KernelPlan plan, Work w) =>
        MaterialCostGate.IsActive(ctx) ? await ctx.OffTick("shaper.costs", _ => plan.MaterialCounts(netDelta: w.Action == "move")) : [];

    /// <summary>The objects to place without those that stand there already (the same kind at the same place, turn and size):
    /// a paste right where it was copied would put every object on top of itself, and nobody sees the second one.</summary>
    private async Task<IReadOnlyList<PropRecord>> NotYetThere(OperationContext ctx, IReadOnlyList<PropRecord> objects)
    {
        if (objects.Count == 0) return objects;
        var places = objects.Select(p => ClipboardProps.Position(ctx, p)).ToArray();
        var first = ctx.World.CellOf(places[0]);
        var there = Props.Query(ClipboardProps.Envelope(ctx, new(first.X, first.Y, first.Z, 1, 1, 1), places));
        if (there.Count == 0) return objects;
        return await ctx.OffTick("shaper.objects.standing", _ =>
        {
            const double near = 0.02; // metres: a place that went through a file and back is a millimetre off
            static (long, long, long) Spot(double x, double y, double z) => ((long)Math.Floor(x), (long)Math.Floor(y), (long)Math.Floor(z));
            var known = there.ToLookup(p => (p.Template, Spot(p.Position.X, p.Position.Y, p.Position.Z)));
            bool Stands(PropRecord o, WorldPosition at)
            {
                var turn = ClipboardProps.Rotation(o);
                var seen = new HashSet<(long, long, long)>(1);
                for (int i = 0; i < 8; i++)
                {
                    var spot = Spot(at.X + ((i & 1) == 0 ? -near : near), at.Y + ((i & 2) == 0 ? -near : near), at.Z + ((i & 4) == 0 ? -near : near));
                    if (!seen.Add(spot)) continue;
                    foreach (var p in known[(o.Template, spot)])
                        if (p.Position.DistanceTo(at) <= near && Math.Abs(System.Numerics.Quaternion.Dot(System.Numerics.Quaternion.Normalize(p.Rotation), turn)) > .99999f &&
                            PropScales.Uniform(p.Scale) is { } size && Math.Abs(size - o.Scale) <= .01f * o.Scale) return true;
                }
                return false;
            }
            var left = objects.Where((o, i) => !Stands(o, places[i])).ToArray();
            return left.Length == objects.Count ? objects : left;
        });
    }

    /// <summary>The objects are still as checked and may change, a few hundred a tick (perf-mod: an edit near the object
    /// limit no longer reads thousands of containers in one tick). Null when fine, else the words.</summary>
    private async Task<string?> ValidateProps(OperationContext ctx, Work w)
    {
        if (w.Edit is null) return null;
        var pace = new CellIo.Pacer(ctx, 4 * CellIo.ObjectsPerTick(ctx));
        foreach (var p in w.Placing)
        {
            await pace.Step();
            if (Props.Catalogue.ResolveObject(p.Template) is null) return ShaperLocale.In(ctx.Language, "ops.clipboard.unplaceable");
            if (!PropScales.IsNormal(p.Scale) && !Props.ScaleAvailable)
                return ShaperLocale.In(ctx.Language, "ops.clipboard.no_sizes");
            if (!w.Footprint.Contains(ctx.World.CellOf(ClipboardProps.Position(ctx, p)))) return ShaperLocale.In(ctx.Language, "ops.clipboard.outside_checked");
            if (Props.MayChange(ctx.Caller.Player, ClipboardProps.Position(ctx, p), false) is { Ok: false } denied) return denied.Text;
        }
        bool confirmed = AreaObjects.Confirmed(ctx);
        var removed = w.Edit.PropsToRemove.Select(r => r.SourceId).ToHashSet();
        foreach (var p in w.Originals)
        {
            if (!removed.Contains(p.Entity.Value)) continue;
            await pace.Step();
            if (Props.Get(p.Entity) != p) return ShaperLocale.In(ctx.Language, "ops.clipboard.object_changed");
            if (Props.IdentityState(p.Entity) != PropIdentityState.None) return ShaperLocale.In(ctx.Language, "ops.clipboard.special_settings");
            // Items put in a container after the preview (or while the area was read) would be destroyed with it.
            if (!confirmed && Props.ItemsInside(p.Entity) is not 0) return ShaperLocale.In(ctx.Language, "ops.clipboard.container_changed");
            if (Props.MayChange(ctx.Caller.Player, p.Position, true) is { Ok: false } denied) return denied.Text;
        }
        return null;
    }
    /// <summary>The objects the edit places or removes (a move counts once), for the group's <c>MaxPropsPerEdit</c>.</summary>
    private ObjectCall PlaceCopy(OperationContext ctx, Work w, PropTemplate template, WorldPosition at,
        System.Numerics.Quaternion turn, BuildOptions options, float? size)
    {
        var id = Props.Place(template, at, turn, uint.MaxValue, options, size);
        if (id.IsNone) return ObjectCall.Fail(ShaperLocale.In(ctx.Language, "ops.clipboard.place_failed"));
        if (w.Action is "paste" or "stack" or "move" && PastedChestLoot.Applies(template.Name, ctx.Services?.Settings.AllowPastedChestLoot == true))
        {
            var copy = Props.Get(id);
            return ObjectCall.Ok with
            {
                Confirmation = Props.SuppressRandomLoot(id),
                UndoUnconfirmed = (undoOpts, delayed) => copy is not null && Props.Get(id) == copy
                    && Props.TryRemove(id, undoOpts, keepFilled: delayed) == PropRemoval.Removed,
            };
        }
        return ObjectCall.Ok;
    }

    private static int ObjectChanges(Work w) => w.Action switch
    {
        "cut" or "move" => w.Originals.Length,
        "stack" => (int)Math.Min(int.MaxValue, (long)w.Originals.Length * w.Count),
        "paste" => w.Clipboard?.Props.Length ?? w.SourceProps,
        _ => 0,
    };
    private static string MirrorNote(CellClipboard? c, string? language) =>
        c?.HasMirroredAsymmetricProps == true ? " " + ShaperLocale.In(language, "ops.clipboard.mirror_note") : "";
    // How far a move carries its cells (EditObjects.MovedBy); nothing for the other actions.
    private static CellPos Moved(Work w) => w.Action == "move" ? w.Step.ToKiln() : default;
    // "Stopped partway (why): ...", with Undo as the way back only where it works.
    private static string StoppedPartway(string? language, JobOutcome result, string objects) =>
        result.Canceled || string.IsNullOrWhiteSpace(result.Reason)
            ? result.NotUndoable ? ShaperLocale.In(language, "ops.clipboard.stopped_partway_no_undo", result.CellsChanged, objects)
                : ShaperLocale.In(language, "ops.clipboard.stopped_partway", result.CellsChanged, objects)
            : result.NotUndoable ? ShaperLocale.In(language, "ops.clipboard.stopped_partway_because_no_undo", result.Reason.TrimEnd('.'), result.CellsChanged, objects)
                : ShaperLocale.In(language, "ops.clipboard.stopped_partway_because", result.Reason.TrimEnd('.'), result.CellsChanged, objects);
    /// <summary>The refusal for what stopped a clipboard action, in <paramref name="language"/> (the player's).</summary>
    protected static OperationOutcome Refusal(Exception e, string? language) => e switch
    {
        ClipboardLimitException => OperationOutcome.Refused(RefusalCode.TooLarge, TextArgumentException.Words(e, language)),
        ArgumentException => OperationOutcome.Refused(RefusalCode.BadArguments, TextArgumentException.Words(e, language)),
        OverflowException => OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(language, "ops.clipboard.too_far")),
        InvalidDataException => OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(language, "ops.clipboard.unreadable_blueprint")),
        _ => OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(language, "ops.cells.unreadable")),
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
        /// <summary><see cref="AreaObjectPick.KeptItems"/> of the objects a cut or move takes.</summary>
        public int KeptItems { get; init; }
        /// <summary>1.5.1: the clipboard's revision when the plan was made (a paste only; 0 otherwise): a frozen preview plan is
        /// refused once the clipboard has another one. Read with the clipboard, not when the preview is saved, which comes ticks
        /// later: a turn in between would stamp the old plan with the new revision.</summary>
        public long SourceRevision { get; init; }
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
        /// <summary>The objects of <see cref="Edit"/> this run places: those not standing there already.</summary>
        public IReadOnlyList<PropRecord> Placing { get; set; } = [];
        public KernelPlan? Plan { get; set; }
        /// <summary>perf-mod: a turn or mirror of <see cref="Clipboard"/>, done off the tick when the request runs.</summary>
        public Func<CellClipboard, CellClipboard>? Transform { get; init; }
    }
}

public sealed class CopyOperation(IPropWorld props) : ClipboardOperation(props)
{
    public CopyOperation(ShaperServices s) : this(KilnPropWorld.For(s)) { }
    public override string Id => "copy";
    public override string DisplayName => "Copy";
    public override OperationTraits Traits => OperationTraits.Read | OperationTraits.NeedsSelection;
}
public sealed class CutOperation(IPropWorld props) : ClipboardOperation(props)
{
    public CutOperation(ShaperServices s) : this(KilnPropWorld.For(s)) { }
    public override string Id => "cut";
    public override string DisplayName => "Cut";
}
public sealed class PasteOperation(IPropWorld props) : ClipboardOperation(props)
{
    public PasteOperation(ShaperServices s) : this(KilnPropWorld.For(s)) { }
    public override string Id => "paste";
    public override string DisplayName => "Paste";
}
public sealed class RotateClipboardOperation(IPropWorld props) : ClipboardOperation(props)
{
    public RotateClipboardOperation(ShaperServices s) : this(KilnPropWorld.For(s)) { }
    public override string Id => "rotate";
    public override string DisplayName => "Turn";
}
public sealed class FlipClipboardOperation(IPropWorld props) : ClipboardOperation(props)
{
    public FlipClipboardOperation(ShaperServices s) : this(KilnPropWorld.For(s)) { }
    public override string Id => "flip";
    public override string DisplayName => "Mirror";
}
public sealed class StackOperation(IPropWorld props) : ClipboardOperation(props)
{
    public StackOperation(ShaperServices s) : this(KilnPropWorld.For(s)) { }
    public override string Id => "stack";
    public override string DisplayName => "Repeat";
}
public sealed class MoveOperation(IPropWorld props) : ClipboardOperation(props)
{
    public MoveOperation(ShaperServices s) : this(KilnPropWorld.For(s)) { }
    public override string Id => "move";
    public override string DisplayName => "Move";
}
