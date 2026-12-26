using System.Numerics;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Core.Texts;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>Plans before the pipeline checks bases/limits. Every mutation then uses that exact frozen plan and K2 group.
/// Move, turn, copy and remove take the same objects as every area edit (<see cref="AreaObjects.Classify"/>): furniture,
/// props, stations, chests, trees, bushes, rocks and pickups. Flame Altars and blocked objects stay, objects with special
/// settings stay where they are, a container with items is only moved or removed with <c>confirm</c>, and the reply says
/// what stayed.</summary>
public abstract class PropEditOperation(IPropWorld props) : IShaperOperation, IShaperWarmUp
{
    protected IPropWorld Props { get; } = props;
    private readonly ConditionalWeakTable<OperationContext, Plan> plans = new();
    public abstract string Id { get; }
    public abstract string DisplayName { get; }
    public ShaperTabs Tab => ShaperTabs.Props;
    public virtual OperationTraits Traits => OperationTraits.Edits | OperationTraits.Props |
        (Id is "prop-delete" or "prop-move" or "prop-rotate" ? OperationTraits.Destructive : OperationTraits.None);
    public string PermissionNode => ShaperNodes.Props;
    public bool SupportsPreview => true;
    public string Usage => Id + (Id is "prop-delete" or "prop-move" or "prop-rotate" ? " [marked area or aimed prop] [confirm]" : " [marked area or aimed prop]");

    /// <summary>What this tool does with the objects it takes.</summary>
    private AreaObjectUse Use => Id switch { "prop-delete" => AreaObjectUse.Remove, "prop-duplicate" => AreaObjectUse.Copy, _ => AreaObjectUse.Move };

    /// <summary>The marked area when this edit takes its objects from it (null: a new prop, an aimed or held object, or the
    /// chosen props), so an area marked for something else never counts against the edit's size.</summary>
    private ISelection? AreaOf(OperationContext context) =>
        Id == "prop-place" || context.Args.Has("entity") || context.Args.GetBool("picked") ? null : context.Selection;

    /// <summary>The marked area's cells, for the size limit alone (<see cref="AreaLimit"/>), or the places of a row that has no preview
    /// to go by.</summary>
    public Task? WarmUp(OperationContext context) => !IsRow(context) ? AreaLimit.WarmUp(context, AreaOf(context))
        : context.PreviewOnly || !context.Args.Has("preview.token") ? WarmRow(context) : null;

    private bool IsRow(OperationContext context) => Id == "prop-place" && context.Args.GetBool("line");

    // What a row's places are worked out from, and the places.
    private sealed record AskedRow(ISelection? Marked, bool Straight, RowThing? Thing);
    private sealed record WarmedRow(AskedRow Of, LineRow Row);
    private readonly ConditionalWeakTable<OperationContext, WarmedRow> rows = new();

    // Off the tick: a long line that bends a lot takes a while with small things.
    private async Task WarmRow(OperationContext context)
    {
        AskedRow asked;
        try { asked = RowOf(context, Asked(context).Template); }
        catch (ArgumentException) { return; } // the footprint says why
        double cell = context.World.CellSize;
        var origin = context.World.Origin;
        rows.AddOrUpdate(context, new(asked, await context.OffTick("shaper.props.row", cancel => Places(asked, cell, origin, cancel))));
    }

    private static LineRow Places(AskedRow asked, double cell, WorldPosition origin, CancellationToken cancel = default) =>
        LineAlong.Row(LineAlong.Of(asked.Marked?.ToWire(), cell, origin, asked.Straight), asked.Thing, cancel);

    /// <summary>Remove objects over the marked area: Clear's sister on the Fill card, in its words ("objects", not "props").</summary>
    private bool ClearsObjects(OperationContext context) => Id == ShaperJobs.RemoveObjects && AreaOf(context) is not null;

    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        plans.Remove(context);
        string language = context.Language;
        try
        {
            if ((context.Request.Flags & RequestFlags.Temporary) != 0)
                throw new ArgumentException(ShaperLocale.In(language, "props.refusals.temporary"));
            if (AreaLimit.Over(context, AreaOf(context)) is { } over)
            {
                refusal = over;
                return OperationFootprint.None;
            }
            Plan plan;
            if (!context.PreviewOnly && context.Args.Get("preview.token") is { } token)
            {
                if (context.State.Extra.GetValueOrDefault("props.preview") is not SavedPlan saved || saved.Token != token || saved.Operation != Id ||
                    saved.Expires < Environment.TickCount64 || saved.Flags != (context.Request.Flags & ~RequestFlags.Preview) ||
                    !saved.Arguments.SequenceEqual(Arguments(context.Args)) ||
                    saved.Plan.Line is { } line && !ReferenceEquals(line, context.State.Selection)) // a row of another line
                    throw new ArgumentException(ShaperLocale.In(language, "props.refusals.preview_expired"));
                plan = saved.Plan;
            }
            else plan = CreatePlan(context);
            if (PropLimits.Over(context, plan.Changes.Length, out int limit))
            {
                refusal = OperationOutcome.Refused(RefusalCode.TooLarge, ClearsObjects(context)
                    ? ShaperLocale.In(language, "ops.objects.over_limit", plan.Changes.Length, limit) : ShaperLocale.In(language, "props.refusals.over_limit", plan.Changes.Length, limit));
                return OperationFootprint.None;
            }
            if (Denied(context, plan) is { } denied)
            {
                refusal = denied;
                return OperationFootprint.None;
            }
            plans.Add(context, plan);
            refusal = null;
            return plan.Footprint;
        }
        catch (ArgumentException e)
        {
            refusal = AreaObjects.WithKept(context, OperationOutcome.Refused(RefusalCode.BadArguments, OperationText.Error(language, e)),
                e.Data[AreaObjects.KeptItemsKey] as int? ?? 0);
            return OperationFootprint.None;
        }
    }

    public async Task<OperationOutcome> RunAsync(OperationContext context)
    {
        string language = context.Language;
        if (!plans.TryGetValue(context, out var plan))
            return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(language, "props.refusals.no_plan"));
        plans.Remove(context);
        if (context.PreviewOnly)
        {
            context.Cancel.ThrowIfCancellationRequested(); // replaced meanwhile: the plan kept is the newer preview's
            var box = plan.Footprint.Box!.Value;
            var lo = context.World.CornerOf(box.Min);
            var hi = context.World.CornerOf(box.End);
            bool row = plan.Line is not null, singlePlace = !row && Id == "prop-place" || plan.Held is not null;
            // prop-hands: a held object's marker shows its final turn (the object's own, turned further by the tool).
            var heldAngles = plan.Held is not null ? PropGeometry.Angles(plan.Changes[0].Rotation) : default;
            double Angle(string key) => plan.Held is not null ? key switch { "yaw" => heldAngles.Yaw, "pitch" => heldAngles.Pitch, _ => heldAngles.Roll }
                : !singlePlace ? 0 : context.Args.GetBool("free") ? context.Args.GetDouble(key) % 360 : PropGeometry.SnapDegrees(context.Args.GetDouble(key));
            string token = Guid.NewGuid().ToString("N");
            context.State.Extra["props.preview"] = new SavedPlan(token, Id, Arguments(context.Args), context.Request.Flags & ~RequestFlags.Preview,
                plan, Environment.TickCount64 + 30_000);
            // a row's places are drawn by the client; the marker names it, on the middle one (a box round them all would hide them)
            var center = row ? plan.Changes[plan.Changes.Length / 2].Position
                : singlePlace ? plan.Changes[0].Position : new WorldPosition((lo.X + hi.X) / 2, (lo.Y + hi.Y) / 2, (lo.Z + hi.Z) / 2);
            // Only what gets placed can stand outside a base (DATA-3); said here, while another spot can still be chosen.
            string outside = OutsideBases.Note(context, plan.Changes.Where(c => c.Template is not null).Select(c => c.Position).ToArray());
            var data = new ShaperArgs().Set("kind", "props-preview").Set("count", plan.Changes.Length).Set("preview.token", token)
                .Set("preview", singlePlace ? "prop" : row ? "point" : "box").Set("x", center.X).Set("y", center.Y).Set("z", center.Z)
                .Set("sizeX", singlePlace ? plan.Changes[0].Scale : hi.X - lo.X).Set("sizeY", singlePlace ? plan.Changes[0].Scale : hi.Y - lo.Y)
                .Set("sizeZ", singlePlace ? plan.Changes[0].Scale : hi.Z - lo.Z)
                .Set("yaw", Angle("yaw")).Set("pitch", Angle("pitch")).Set("roll", Angle("roll"))
                .Set("name", plan.Held?.Name ?? (singlePlace ? PropNames.Shown(plan.Changes[0].Template!.Name, plan.Changes[0].Template!.DisplayName, plan.Changes[0].Rotation, language)
                    : row ? plan.Changes.Length + " × " + PropNames.Shown(plan.Changes[0].Template!.Name, plan.Changes[0].Template!.DisplayName,
                        plan.Changes[0].Rotation, language)
                    : ClearsObjects(context) ? AreaObjects.Objects(language, plan.Changes.Length)
                    : ShaperLocale.In(language, "props.preview_name", plan.Changes.Length)));
            if (singlePlace)
            {
                var change = plan.Changes[0];
                // Keep the angle fields for previous clients. The quaternion retains the object's exact turn at a pole.
                data.Set("prop.template", change.Template!.Name)
                    .Set("prop.qx", change.Rotation.X).Set("prop.qy", change.Rotation.Y)
                    .Set("prop.qz", change.Rotation.Z).Set("prop.qw", change.Rotation.W);
            }
            if (plan.Held is { } held)
            {
                data.Set("held", held.Token);
                string ready = Id == "prop-duplicate" ? ShaperLocale.In(language, "props.hands.ready_copy", held.Name) : ShaperLocale.In(language, "props.hands.ready_put", held.Name);
                return OperationOutcome.Done(ready + plan.Note + outside, data: data);
            }
            string warning = Id == "prop-duplicate" && plan.Changes.Any(change => change.PlainChestCopy) ? " " + ShaperLocale.In(language, "props.plain_chest_copies") : "";
            if (warning.Length > 0) data.Set("name", data.GetString("name") + "." + warning);
            if (plan.KeptItems > 0) data.Set(AreaObjects.KeptItemsKey, plan.KeptItems);
            string would = ClearsObjects(context)
                ? ShaperLocale.In(language, "ops.kernel.would", OperationText.Name(this, language), ShaperLocale.In(language, "ops.kernel.what.remove", AreaObjects.Objects(language, plan.Changes.Length)))
                : plan.Changes.Length == 1 ? ShaperLocale.In(language, "props.ready_one", 1) : ShaperLocale.In(language, "props.ready_other", plan.Changes.Length);
            return OperationOutcome.Done(would + warning + plan.Note + outside + HoldWarning(language), data: data);
        }
        // Stopped before the first object changes.
        OperationOutcome Unchanged() => OperationOutcome.Refused(RefusalCode.Failed, ShaperLocale.In(language, "errors.canceled_nothing_changed"));
        if (context.Cancel.IsCancellationRequested) return Unchanged();
        context.State.Extra.Remove("props.preview");
        // Revalidate catalog exclusions and identities after planning; never silently edit a changed/reused entity.
        // prop-hands: a hands-on put-down never takes confirm: a fresh put-down only ever moves an empty object.
        // PERF-6: checked at the pace of an area edit's objects (CellIo.Pacer).
        bool removes = Id == "prop-delete";
        var attached = new List<EntityId?>(removes ? plan.Changes.Length : 0);
        bool confirmed = plan.Held is null && AreaObjects.Confirmed(context);
        var look = new CellIo.Pacer(context, 4 * CellIo.ObjectsPerTick(context), throwOnCancel: false);
        foreach (var change in plan.Changes)
        {
            await look.Step();
            if (context.Cancel.IsCancellationRequested) return Unchanged();
            if (change.Template is { } t && (Id == "prop-place" ? ResolvePlaceable(t.Id.ToString()) : Props.Catalogue.ResolveObject(t.Id)) is null)
                return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(language, "props.refusals.prop_gone"));
            if (change.Before is { } before && Props.Get(before.Entity) != before)
                return OperationOutcome.Refused(RefusalCode.WorldRefused, plan.Held is not null
                    ? ShaperLocale.In(language, "props.refusals.held_changed") : ShaperLocale.In(language, "props.refusals.selection_changed"));
            // Items put in a container after the preview would be destroyed with it: that needs a fresh look (or confirm).
            if (change.Remove && !confirmed && change.Before is { } container && Props.ItemsInside(container.Entity) is not 0)
                return OperationOutcome.Refused(RefusalCode.WorldRefused, ShaperLocale.In(language, "props.refusals.container_changed"));
            if (Denied(context, change) is { } denied)
                return denied;
            if (removes) attached.Add(Props.AttachedTo(change.Before!.Entity));
        }
        // The game soon destroys an object when the one it is attached to goes (RemovalOrder). Removals go over ticks, what is
        // attached first. A move or turn changes everything in one tick: its copies can attach to originals that are still to go.
        int[] order = [.. Enumerable.Range(0, plan.Changes.Length)];
        bool[] withPrevious = [];
        if (removes)
        {
            if (await RemovalOrder.WhenSettledAsync(context, Props, plan.Changes.Select(c => c.Before!).ToArray(), [.. attached]) is not { } removals)
                return Unchanged();
            (order, withPrevious) = removals;
        }
        using var group = context.World.BeginGroup(context.Edit);
        int changed = 0, holds = 0, unreadable = 0, stayed = 0;
        var stand = new List<WorldPosition>(); // where this edit's own objects stand now
        var became = new Dictionary<EntityId, PlacedProp?>(); // UXB-11: the player's chosen props follow the edit
        EntityId lastPlaced = EntityId.None;
        // A copy of a world's loot chest is told to stay empty, which can take a tick, so those copies come first.
        var early = new Dictionary<int, (EntityId Placed, PlacedProp? Copy)>();
        bool waited = false;
        // A row is one thing to the player: when it fails or is stopped halfway, nothing of it stays. A cancel puts it back at once: it can
        // be the player leaving, whose history goes right after.
        Task<bool>? putBack = null;
        long putBackJournal = 0;
        using var stopping = plan.Line is null ? default : context.Cancel.Register(() => putBack ??= PutRowBack());
        if (await LootCopies() is { } stopped) return await FinishFailure(stopped);
        var pace = new CellIo.Pacer(context, CellIo.ObjectsPerTick(context), throwOnCancel: false);
        for (int step = 0; step < order.Length; step++)
        {
            int at = order[step];
            var change = plan.Changes[at];
            if (removes) await pace.Step(withPrevious[step]);
            else if (plan.Line is not null) await pace.Step(); // a row of thousands goes down over ticks, as removals do
            // A cancel ends the wait: this says what was done, with its undo step.
            if (context.Cancel.IsCancellationRequested) return await FinishFailure(ShaperLocale.In(language, "ops.kernel.canceled"));
            // The checks above may be ticks old by now: each object is looked at again right before it changes, and one that
            // someone moved, filled or set up since stays as it is.
            if (change.Before is { } seen)
            {
                if (Props.Get(seen.Entity) != seen || change.Remove && IdentityReason(seen, language) is not null)
                {
                    if (plan.Held is not null) return await FinishFailure(ShaperLocale.In(language, "props.refusals.held_changed"));
                    if (!DropEarly(at)) return await FinishFailure(ShaperLocale.In(language, "props.failed.remove"));
                    stayed++;
                    continue;
                }
                if (change.Remove && !confirmed && Props.ItemsInside(seen.Entity) is var inside && inside is not 0)
                {
                    if (plan.Held is not null) return await FinishFailure(ShaperLocale.In(language, "props.refusals.held_changed"));
                    if (!DropEarly(at)) return await FinishFailure(ShaperLocale.In(language, "props.failed.remove"));
                    if (inside is null) unreadable++;
                    else holds++;
                    continue;
                }
            }
            EntityId placed = EntityId.None;
            PlacedProp? copy = null;
            try
            {
                if (change.InPlace && change.Before is { } moving)
                {
                    // prop-hands: the same entity moves (Build.SetPropTransform, once a Kiln has it): items, settings and holds stay.
                    var moved = Props.MoveInPlace(moving.Entity, change.Position, change.Rotation, PropScales.ToPlace(change.Scale), group.Options);
                    if (!moved.Ok) return await FinishFailure(moved.Text.Length > 0 ? moved.TextIn(language) : ShaperLocale.In(language, "props.failed.move"));
                    lastPlaced = moving.Entity;
                    became[moving.Entity] = Props.Get(moving.Entity);
                    changed++;
                    continue;
                }
                if (early.Remove(at, out var first)) (placed, copy) = first;
                else if (change.Template is { } template)
                {
                    placed = Props.Place(template, change.Position, change.Rotation, change.UsedItem, group.Options, PropScales.ToPlace(change.Scale));
                    if (placed == EntityId.None) return await FinishFailure(ShaperLocale.In(language, "props.failed.place"));
                    copy = Props.Get(placed);
                }
                if (change.Remove && change.Before is { } old)
                {
                    // s8-1218: without confirm (a hands put-down never has it), Kiln 32.18 checks for items right at the
                    // removal and keeps a filled object. Its copy goes again (a plain removal: a copy placed this tick has no
                    // inventory set up yet, so the check would keep it too).
                    var removal = Props.TryRemove(old.Entity, group.Options, keepFilled: !confirmed);
                    if (removal != PropRemoval.Removed)
                    {
                        bool kept = removal is PropRemoval.HoldsItems or PropRemoval.ItemsUnreadable;
                        if (placed != EntityId.None && !Withdraw(placed, copy, waited))
                        {
                            changed++;
                            return await FinishFailure(ShaperLocale.In(language, "props.failed.remove"));
                        }
                        if (!kept) return await FinishFailure(ShaperLocale.In(language, "props.failed.remove"));
                        if (plan.Held is not null) return await FinishFailure(ShaperLocale.In(language, "props.refusals.held_changed"));
                        if (removal == PropRemoval.HoldsItems) holds++;
                        else unreadable++;
                        continue;
                    }
                    // SEC-4: an undo must know which new object this one became.
                    var follows = placed == EntityId.None ? null
                        : copy ?? old with { Entity = placed, Position = change.Position, Rotation = change.Rotation };
                    if (follows is not null) Props.Moved(old, follows);
                    became[old.Entity] = follows;
                }
            }
            catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
            {
                // Kiln threw in the middle of this object (its world went away, say): never leave the object standing twice.
                context.Services?.Log($"Shaper {Id} stopped at an object: {e.Message}");
                if (placed != EntityId.None && !(change.Remove && change.Before is { } original && !Standing(original.Entity)) && !Withdraw(placed, copy, waited))
                    changed++;
                return await FinishFailure(placed == EntityId.None && change.Template is not null
                    ? ShaperLocale.In(language, "props.failed.place") : ShaperLocale.In(language, "props.failed.remove"));
            }
            if (placed != EntityId.None) { lastPlaced = placed; stand.Add(change.Position); }
            changed++;
        }
        string outsideBase = OutsideBases.Note(context, stand);
        string itemsNote = AreaObjects.ItemsNote(context, holds, unreadable);
        if (plan.Held is { } put)
        {
            var source = plan.Changes[0].Before!;
            string text = Id == "prop-duplicate" ? ShaperLocale.In(language, "props.hands.copied", put.Name)
                : put.Fresh && plan.Note.Length == 0 ? ShaperLocale.In(language, "props.hands.moved_fresh") : ShaperLocale.In(language, "props.hands.moved", put.Name);
            var answer = new ShaperArgs().Set("kind", "prop-held").Set("held", put.Token).Set("entity", (long)source.Entity.Value)
                .Set("placed", (long)lastPlaced.Value);
            Chosen(answer);
            return OperationOutcome.Done(text + plan.Note + outsideBase, journal: group.Commit(), data: answer);
        }
        string did = ClearsObjects(context)
            ? ShaperLocale.In(language, "ops.kernel.did", OperationText.Name(this, language), ShaperLocale.In(language, "ops.kernel.what.removed", AreaObjects.Objects(language, changed)))
            : changed == 1 ? ShaperLocale.In(language, "props.done_one", OperationText.Name(this, language), changed)
            : ShaperLocale.In(language, "props.done_other", OperationText.Name(this, language), changed);
        return OperationOutcome.Done(did + plan.Note + Stayed(language, stayed) + itemsNote + outsideBase + HoldWarning(language),
            journal: group.Commit(), data: Chosen(new ShaperArgs()));

        ShaperArgs Chosen(ShaperArgs data)
        {
            if (PropSelection.Follow(context.State, became) is { } left) data.Set(PropSelection.CountKey, left);
            return data;
        }

        // Places the copies that have to be told to stay empty and waits for all of them; the words when that fails.
        async Task<string?> LootCopies()
        {
            if (removes) return null;
            bool allowed = context.Services?.Settings.AllowPastedChestLoot == true;
            var told = new List<Task<bool>>();
            var paced = new CellIo.Pacer(context, CellIo.ObjectsPerTick(context), throwOnCancel: false);
            try
            {
                for (int i = 0; i < plan.Changes.Length; i++)
                {
                    var change = plan.Changes[i];
                    if (change.InPlace || change.Template is not { } template || !PastedChestLoot.Applies(template.Name, allowed)) continue;
                    if (plan.Line is not null)
                    {
                        await paced.Step();
                        if (context.Cancel.IsCancellationRequested) return ShaperLocale.In(language, "ops.kernel.canceled");
                    }
                    var chest = Props.Place(template, change.Position, change.Rotation, change.UsedItem, group.Options, PropScales.ToPlace(change.Scale));
                    if (chest == EntityId.None) return ShaperLocale.In(language, "props.failed.place");
                    early[i] = (chest, Props.Get(chest));
                    told.Add(Props.SuppressRandomLoot(chest));
                }
                waited = told.Any(t => !t.IsCompleted);
                return (await Task.WhenAll(told)).All(ok => ok) ? null : ShaperLocale.In(language, "props.failed.empty_copy");
            }
            catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
            {
                context.Services?.Log($"Shaper {Id} stopped at a loot chest: {e.Message}");
                return ShaperLocale.In(language, "props.failed.place");
            }
        }

        // Takes the copy made early for a change away again (none: fine); false when it's still there.
        bool DropEarly(int at)
        {
            if (!early.Remove(at, out var chest) || Withdraw(chest.Placed, chest.Copy, waited)) return true;
            changed++;
            return false;
        }

        // Closes the row's undo step and takes it back; false: some of it still stands. With undo off Kiln would drop the step as it
        // closes: it is kept until this is done, as in CellIo.WriteAsync.
        async Task<bool> PutRowBack()
        {
            var settings = context.Services?.Settings;
            bool undoOff = settings is { HistoryEntries: <= 0 };
            try
            {
                if (undoOff) context.World.ConfigureHistory(context.Edit.Owner, 1, settings!.HistoryCells);
                putBackJournal = group.Commit();
                return putBackJournal == 0 ? changed + early.Count == 0 : await context.World.UndoEntry(putBackJournal) is { Complete: true };
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                context.Services?.Log($"Kiln Shaper: a row of objects that stopped halfway couldn't be put back ({e.Message}).");
                return false;
            }
            finally { if (undoOff) context.World.ConfigureHistory(context.Edit.Owner, settings!.HistoryEntries, settings.HistoryCells); }
        }

        async Task<OperationOutcome> FinishFailure(string text)
        {
            if (plan.Line is not null)
            {
                bool nothing = changed + early.Count == 0, back = await (putBack ??= PutRowBack());
                if (!nothing || !back) text += " " + KernelOperation.PutBackWords(context, back);
                return new(false, RefusalCode.WorldRefused, text, JournalId: back ? 0 : putBackJournal);
            }
            foreach (int at in early.Keys.ToArray()) DropEarly(at);
            long journal = group.Commit();
            PropSelection.Follow(context.State, became);
            return new OperationOutcome(false, RefusalCode.WorldRefused,
                (changed == 0 ? text : text + " " + (KernelOperation.UndoWorks(context) ? ShaperLocale.In(language, "props.failed.partly")
                    : ShaperLocale.In(language, "ops.kernel.changes_remain_no_undo"))) + plan.Note + OutsideBases.Note(context, stand) + HoldWarning(language), JournalId: journal);
        }

        bool Standing(EntityId entity)
        {
            try { return Props.Get(entity) is not null; }
            catch (Exception e) when (e is not OutOfMemoryException) { return true; } // unknown: treat the original as there
        }

        // Takes a copy this edit placed away again; false when it's still there. Once a tick has passed (delayed), a copy
        // someone changed or put items in stays.
        bool Withdraw(EntityId copyId, PlacedProp? asPlaced, bool delayed)
        {
            try
            {
                if (!delayed) return Props.Remove(copyId, group.Options);
                return asPlaced is not null && Props.Get(copyId) == asPlaced && Props.TryRemove(copyId, group.Options, keepFilled: true) == PropRemoval.Removed;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }
    }

    // Objects someone changed while the edit ran (the area edits' words).
    private static string Stayed(string? language, int n) => n <= 0 ? ""
        : " " + (n == 1 ? ShaperLocale.In(language, "ops.objects.stayed_one", AreaObjects.Objects(language, n))
            : ShaperLocale.In(language, "ops.objects.stayed_other", AreaObjects.Objects(language, n)));

    private OperationOutcome? Denied(OperationContext context, Plan plan)
    {
        foreach (var change in plan.Changes)
            if (Denied(context, change) is { } denied) return denied;
        return null;
    }

    private OperationOutcome? Denied(OperationContext context, Change change)
    {
        if (change.Remove && change.Before is { } original && IdentityReason(original, context.Language) is { } identity)
            return OperationOutcome.Refused(RefusalCode.WorldRefused, identity);
        if (context.Edit.IncludeProtected) return null; // an admin's "include protected objects": zones don't count
        if ((change.Remove || change.InPlace) && change.Before is { } before && Props.MayChange(context.Caller.Player, before.Position, true) is { Ok: false } remove)
            return No(remove);
        if (change.Template is not null && Props.MayChange(context.Caller.Player, change.Position, false) is { Ok: false } place)
            return No(place);
        return null;

        // Only a zone's no is one an admin can pass; the world not being ready isn't.
        OperationOutcome No(PropActionResult no) => OperationOutcome.Refused(RefusalCode.WorldRefused, no.TextFor(context, hasSwitch: false)) with
        {
            Data = context.Grant.Admin && !context.Caller.FromCommand && no.OfZone ? new ShaperArgs().Set(ShaperProtocol.AnywayKey, 1) : null,
        };
    }

    /// <summary>Why a prop with settings tied to it can't be moved, turned or removed (they don't follow it to a new spot,
    /// and a removed one comes back without them), or null.</summary>
    private string? IdentityReason(PlacedProp original, string? language)
    {
        if (Id is "prop-move" or "prop-rotate")
        {
            bool chestLike = original.TemplateName.Contains("Storage", StringComparison.OrdinalIgnoreCase) ||
                original.TemplateName.Contains("Chest", StringComparison.OrdinalIgnoreCase) && !original.TemplateName.Contains("Chestplate", StringComparison.OrdinalIgnoreCase);
            if (chestLike && !Props.LootChestsAvailable)
                return ShaperLocale.In(language, "props.identity.cant_check_chest");
        }
        var identityState = Props.IdentityState(original.Entity);
        if ((identityState & PropIdentityState.LootChest) != 0)
            return Id == "prop-delete" ? ShaperLocale.In(language, "props.identity.loot_chest_remove")
                : ShaperLocale.In(language, "props.identity.loot_chest_move");
        if ((identityState & PropIdentityState.AltarClass) != 0)
            return ShaperLocale.In(language, "props.identity.altar");
        if ((identityState & PropIdentityState.NetworkHold) != 0)
            return ShaperLocale.In(language, "props.identity.hidden");
        return null;
    }

    /// <summary>The one-object answer when the only object chosen stays: the exact reason beats a count.</summary>
    private string? SingleReason(PlacedProp prop, string? language)
    {
        if ((prop.Flags & PropFlags.Altar) != 0) return ShaperLocale.In(language, "props.refusals.altar");
        if (Props.Catalogue.ResolveObject(prop.Template) is null) return ShaperLocale.In(language, "props.refusals.not_a_prop");
        return Use == AreaObjectUse.Copy ? null : IdentityReason(prop, language);
    }

    private Plan CreatePlan(OperationContext c)
    {
        var args = c.Args;
        string language = c.Language;
        bool refund = (c.Request.Flags & RequestFlags.Refund) != 0; // Permission checked by M1's pipeline, not a client-supplied item id.
        var changes = new List<Change>();
        string note = "";
        int keptItems = 0;
        if (Id == "prop-place" && args.GetBool("line"))
            return RowPlan(c, refund);
        if (Id == "prop-place")
        {
            var (template, size) = Asked(c);
            var pos = Position(args, "x", "y", "z", required: true);
            // an invisible piece whose second side is the longer one is turned a quarter about its own thickness first
            var rotation = PiecePlacing.Turned(Rotation(args), InvisiblePieces.Find(template.Id) is not null && args.GetBool("quarter") ? 1 : 0);
            changes.Add(new(null, template, pos, rotation, refund ? template.ItemId : uint.MaxValue, false, Scale: size));
        }
        else if (Id is "prop-move" or "prop-duplicate" && args.Get("held") is { Length: > 0 })
            return HeldPlan(c, refund);
        else
        {
            IReadOnlyList<PlacedProp> found;
            if (args.Has("entity"))
            {
                if (!args.TryGetLong("entity", out var id) || id <= 0 || id > uint.MaxValue) throw new ArgumentException(ShaperLocale.In(language, "props.refusals.aim_prop"));
                var prop = Props.Get(new((uint)id)) ?? throw new ArgumentException(ShaperLocale.In(language, "props.refusals.prop_not_there"));
                found = [prop];
            }
            else if (args.GetBool("picked"))
            {
                if (PropSelection.Get(c.State) is not { Length: > 0 } picked) throw new ArgumentException(ShaperLocale.In(language, "props.refusals.select_again"));
                found = picked.Select(p => Props.Get(p.Entity) == p ? p : throw new ArgumentException(ShaperLocale.In(language, "props.refusals.selection_changed"))).ToArray();
            }
            else if (AreaOf(c) is { } selection)
                found = Props.Query(selection.Bounds).Where(p => selection.Contains(c.World.CellOf(p.Position))).ToArray();
            else if (PropSelection.Get(c.State) is { Length: > 0 } saved)
                found = saved.Select(p => Props.Get(p.Entity) == p ? p : throw new ArgumentException(ShaperLocale.In(language, "props.refusals.selection_changed"))).ToArray();
            else throw new ArgumentException(ShaperLocale.In(language, "props.refusals.nothing_chosen"));
            var pick = AreaObjects.Classify(c, Props, Use, found);
            note = pick.Note;
            keptItems = pick.KeptItems;
            if (pick.Taken.Length == 0)
            {
                if (found.Count == 1 && SingleReason(found[0], language) is { } why) throw new ArgumentException(why);
                throw new ArgumentException(note.Length > 0 ? ShaperLocale.In(language, "props.refusals.nothing_to_change") + note
                    : ClearsObjects(c) ? ShaperLocale.In(language, "props.refusals.no_objects") : ShaperLocale.In(language, "props.refusals.none_editable"))
                    { Data = { [AreaObjects.KeptItemsKey] = keptItems } };
            }
            var delta = Position(args, "dx", "dy", "dz", false);
            var turn = Rotation(args);
            foreach (var prop in pick.Taken)
            {
                var template = Props.Catalogue.ResolveObject(prop.Template) ?? throw new ArgumentException(ShaperLocale.In(language, "props.refusals.unsafe"));
                float scale = Id == "prop-delete" ? 1 : PropScales.Keep(prop.Scale, Props.ScaleAvailable,
                    ShaperLocale.In(language, "props.refusals.stretched"), ShaperLocale.In(language, "props.refusals.scaled"));
                var target = Id is "prop-move" or "prop-duplicate" ?
                    new WorldPosition(prop.Position.X + delta.X, prop.Position.Y + delta.Y, prop.Position.Z + delta.Z) : prop.Position;
                PropGeometry.Validate(target);
                var rotation = Id == "prop-rotate" ? Quaternion.Normalize(turn * prop.Rotation) : prop.Rotation;
                // Moving a prop preserves its existing refund exactly. Copying is a new creative placement.
                uint item = Id == "prop-duplicate" ? (refund ? template.ItemId : uint.MaxValue) : prop.ItemId is 0 or uint.MaxValue ? uint.MaxValue : prop.ItemId;
                changes.Add(new(prop, Id == "prop-delete" ? null : template, target, rotation, item, Id != "prop-duplicate",
                    Id == "prop-duplicate" && (Props.IdentityState(prop.Entity) & PropIdentityState.LootChest) != 0, scale));
            }
            note += Unopened(c, changes);
        }
        return new(changes.ToArray(), FootprintOf(c, changes, AreaLimit.Cells(c, AreaOf(c))), note) { KeptItems = keptItems };
    }

    // The kind and the size prop-place asks for.
    private (PropTemplate Template, float Size) Asked(OperationContext c)
    {
        var args = c.Args;
        string language = c.Language;
        var template = ResolvePlaceable(args.GetString("template")) ?? throw new ArgumentException(MissingSize(args.GetString("template"), language)
            ?? ShaperLocale.In(language, "props.refusals.pick_prop"));
        // prop-hands: Place more sends the size it read from an object; bounded here, the server's call.
        float size = 1;
        if (args.Has("scale"))
        {
            if (!args.TryGetDouble("scale", out double asked)) throw new ArgumentException(ShaperLocale.In(language, "props.refusals.bad_size"));
            if (PropScales.Requested(asked, Props.ScaleAvailable, language) is { } why) throw new ArgumentException(why);
            size = PropScales.IsNormal((float)asked) ? 1 : (float)asked;
        }
        return (template, size);
    }

    /// <summary>A whole row along the player's marked Curve or Outline, one undo step. The places are worked out here, from the
    /// server's own copy of the area and never from points a client sends, with the player's turn: <c>line</c>, <c>straight</c> (a
    /// curve from point to point), <c>front</c> (the line's cells lie in front of the surface the player clicked), <c>lift</c> (up or
    /// down) and, for anything but an invisible piece, <c>box</c> (its model's box at the size asked, as the client knows it, bounded
    /// here). Each place is checked as a single <c>prop-place</c> is.</summary>
    private Plan RowPlan(OperationContext c, bool refund)
    {
        var args = c.Args;
        string language = c.Language;
        var (template, size) = Asked(c);
        double lift = 0;
        if (args.Has("lift") && !(args.TryGetDouble("lift", out lift) && Math.Abs(lift) <= 64))
            throw new ArgumentException(ShaperLocale.In(language, "props.refusals.bad_position"));
        var asked = RowOf(c, template);
        // worked out before the checks, unless the player marked something else meanwhile
        var row = rows.TryGetValue(c, out var warm) && warm.Of == asked ? warm.Row : Places(asked, c.World.CellSize, c.World.Origin);
        if (row.Problem != RowProblem.None) throw new ArgumentException(LineRow.Words(row.Problem, language));
        var changes = new Change[row.Places.Length];
        for (int i = 0; i < changes.Length; i++)
        {
            var (at, rotation) = LineAlong.Stand(row.Places[i], row.Thing, c.World.CellSize, lift);
            changes[i] = new(null, template, at, rotation, refund ? template.ItemId : uint.MaxValue, false, Scale: size);
        }
        var footprint = FootprintOf(c, changes);
        // checked round each place, as one alone is: not the box round them all
        var cells = changes.Select(change => BoxMath.Between(c.World.CellOf(new(change.Position.X - .5, change.Position.Y - .5, change.Position.Z - .5)),
            c.World.CellOf(new(change.Position.X + .5, change.Position.Y + .5, change.Position.Z + .5)))).ToArray();
        return new(changes, footprint with { Scope = new FootprintScope(new PlacedCells(cells, footprint.Box!.Value), 0) }, "") { Line = asked.Marked };
    }

    // The line and the thing a row is asked for with.
    private static AskedRow RowOf(OperationContext c, PropTemplate template)
    {
        var args = c.Args;
        var turn = Rotation(args);
        RowThing? thing = null;
        if (InvisiblePieces.Find(template.Id) is { } piece)
        {
            int quarter = args.GetBool("quarter") ? 1 : 0;
            thing = LineAlong.Piece(piece, args.GetDouble("yaw"), args.GetBool("free"), PiecePlacing.Flat(PiecePlacing.Turned(turn, quarter)),
                quarter, c.World.CellSize);
        }
        else
        {
            var box = args.GetString("box").Split(',');
            var n = new float[6];
            if (box.Length == 6 && box.Select((text, i) => float.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out n[i])).All(read => read))
                thing = LineAlong.Prop(new(n[0], n[1], n[2]), new(n[3], n[4], n[5]), turn);
        }
        return new(c.State.Selection, args.GetBool("straight"), thing is { } one ? one with { Front = args.GetBool("front") } : null);
    }

    /// <summary>The note for world loot chests nobody opened yet: a moved or turned one is a new, empty chest, and a removed
    /// one takes its loot with it (empty, or starting with a space).</summary>
    private string Unopened(OperationContext c, IEnumerable<Change> changes)
    {
        bool rollsAgain = c.Services?.Settings.AllowPastedChestLoot == true;
        int n = changes.Count(change => change.Remove && change.Before is { } chest && (change.Template is null || !rollsAgain) && Props.LootWaiting(chest));
        return n == 0 ? "" : " " + (n == 1 ? ShaperLocale.In(c.Language, "props.unopened_one", n) : ShaperLocale.In(c.Language, "props.unopened_other", n));
    }

    /// <summary>The footprint of these changes: both ends of a move, and at least <paramref name="searched"/> cells (the area
    /// that was searched for them).</summary>
    private static OperationFootprint FootprintOf(OperationContext c, IReadOnlyList<Change> changes, long searched = 1)
    {
        // Kiln's prop placement base check covers +/- 0.5 m, not only its anchor cell. The pipeline must
        // authorize that whole envelope before it can safely opt into InBases for the grouped calls.
        CellPos[] cells = changes.SelectMany(change => change.Before is { } old ? new[] { old.Position, change.Position } : new[] { change.Position })
            .SelectMany(p => new[] { c.World.CellOf(new(p.X - .5, p.Y - .5, p.Z - .5)), c.World.CellOf(new(p.X + .5, p.Y + .5, p.Z + .5)) }).ToArray();
        int minX = cells.Min(p => p.X), minY = cells.Min(p => p.Y), minZ = cells.Min(p => p.Z);
        var bounds = new CellBox(minX, minY, minZ, checked(cells.Max(p => p.X) - minX + 1),
            checked(cells.Max(p => p.Y) - minY + 1), checked(cells.Max(p => p.Z) - minZ + 1));
        return new(bounds, Math.Max(changes.Count, searched))
        {
            ProtectedTargets = changes.Where(change => (change.Remove || change.InPlace) && change.Before is not null).Select(change => change.Before!.Entity).ToHashSet(),
            Objects = changes.SelectMany(PlacesOf).ToArray(),
        };

        // As Denied asks before the edit.
        static IEnumerable<ObjectPlace> PlacesOf(Change change)
        {
            if ((change.Remove || change.InPlace) && change.Before is { } before) yield return new(before.Position, Taken: true);
            if (change.Template is not null) yield return new(change.Position, Taken: false);
        }
    }

    /// <summary>prop-hands: one object picked up (or copied) by hand and put down at an exact spot: <c>entity</c> (the server's
    /// id from the aimed-object answer), <c>x</c>/<c>y</c>/<c>z</c> (the spot), <c>yaw</c>/<c>pitch</c>/<c>roll</c>/<c>free</c>
    /// (a turn on top of its own), <c>held</c> (the pick-up's token, echoed back). The server checks everything again: the
    /// object rule, reach, the spot's numbers, and (until Kiln moves objects in place) that a moved one has nothing inside and
    /// no settings, so placing a fresh one and removing the old loses nothing.</summary>
    private Plan HeldPlan(OperationContext c, bool refund)
    {
        var args = c.Args;
        string language = c.Language;
        bool copy = Id == "prop-duplicate";
        if (!args.TryGetLong("entity", out var id) || id <= 0 || id > uint.MaxValue) throw new ArgumentException(ShaperLocale.In(language, "props.hands.aim_object"));
        var prop = Props.Get(new((uint)id)) ?? throw new ArgumentException(ShaperLocale.In(language, "props.hands.object_gone"));
        string token = args.GetString("held");
        if (token.Length > 64) throw new ArgumentException(ShaperLocale.In(language, "props.hands.pick_again"));
        var target = Position(args, "x", "y", "z", required: true);
        if ((copy ? PropHands.CopyRefusal(c, Props, prop, out _) : PropHands.MoveRefusal(c, Props, prop, out _)) is { } why)
            throw new ArgumentException(why);
        if ((PropHands.OutOfReach(c, prop.Position, false) ?? PropHands.OutOfReach(c, target, true)) is { } far)
            throw new ArgumentException(far);
        var template = Props.Catalogue.ResolveObject(prop.Template) ?? throw new ArgumentException(ShaperLocale.In(language, "props.hands.cant_pick_up"));
        var rotation = Quaternion.Normalize(Rotation(args) * prop.Rotation);
        // Another size for an invisible piece, or the same that holds water: only a piece becomes a piece, with the quarter its new sides
        // stand for.
        bool resized = args.Has("piece") || args.Has("quarter");
        if (resized)
        {
            if (InvisiblePieces.Find(prop.Template) is not null && MissingSize(args.GetString("piece"), language) is { } missing) throw new ArgumentException(missing);
            if (InvisiblePieces.Find(prop.Template) is null || ResolvePlaceable(args.GetString("piece")) is not { } other ||
                InvisiblePieces.Find(other.Id) is null || !args.TryGetLong("quarter", out long quarters) || quarters is < -1 or > 1)
                throw new ArgumentException(ShaperLocale.In(language, "props.hands.pick_again"));
            template = other;
            rotation = PiecePlacing.Turned(rotation, (int)quarters);
        }
        bool inPlace = !copy && !resized && Props.MoveInPlaceAvailable;
        float scale = inPlace ? PropScales.Uniform(prop.Scale) is { } own && !PropScales.IsNormal(own) ? own : 1
            : PropScales.Keep(prop.Scale, Props.ScaleAvailable, ShaperLocale.In(language, "props.hands.stretched_put"),
                ShaperLocale.In(language, "props.hands.resized"));
        // A move keeps its refund exactly; a copy is a new creative placement (its refund needs the refund node).
        uint item = copy ? (refund ? template.ItemId : uint.MaxValue) : prop.ItemId is 0 or uint.MaxValue ? uint.MaxValue : prop.ItemId;
        var change = new Change(prop, template, target, rotation, item, Remove: !copy && !inPlace,
            PlainChestCopy: copy && (Props.IdentityState(prop.Entity) & PropIdentityState.LootChest) != 0, Scale: scale) { InPlace = inPlace };
        // s8-1218: Kiln 32.18's undo puts the object back at the size it had, so a move needs no size note.
        string note = copy ? PropHands.CopyNote(Props, prop, language) : Unopened(c, [change]);
        return new([change], FootprintOf(c, [change]), note)
        {
            Held = new(token, PropNames.Shown(template.Name, Props.NameOf(prop), rotation, language), !copy && !inPlace),
        };
    }

    /// <summary>prop-hands: a kind <c>prop-place</c> takes: the Props list's (by id or name), or by id any object kind an area
    /// edit takes (Place more's eyedropper: trees, stations, chests).</summary>
    private PropTemplate? ResolvePlaceable(string value) =>
        Props.Catalogue.Resolve(value) ?? (Guid.TryParse(value, out var id) ? Props.Catalogue.ResolveObject(id) : null);

    /// <summary>What to say when <paramref name="value"/> is a size of Shaper's invisible pieces that can't be placed here: the server
    /// leaves it out, or it didn't get into the game. Null: it can, or it is no piece.</summary>
    private string? MissingSize(string value, string language) =>
        (Guid.TryParse(value, out var id) ? InvisiblePieces.Find(id) : InvisiblePieces.Find(value)) is { } piece && ResolvePlaceable(value) is null
            ? piece.Water ? ShaperLocale.In(language, "props.refusals.no_size_water") : ShaperLocale.In(language, "props.refusals.no_size") : null;

    /// <summary>prop-hands: forgets the staged put-down of the pick-up <paramref name="token"/> (the player put the object back),
    /// so an Enter after that can't move it. True when there was one.</summary>
    internal static bool ForgetHeld(PlayerShaperState state, string token)
    {
        if (token.Length == 0 || state.Extra.GetValueOrDefault("props.preview") is not SavedPlan saved ||
            !saved.Arguments.Any(p => p.Key == "held" && p.Value == token)) return false;
        state.Extra.Remove("props.preview");
        return true;
    }

    internal static WorldPosition Position(ShaperArgs args, string x, string y, string z, bool required)
    {
        if ((required && (!args.Has(x) || !args.Has(y) || !args.Has(z))) ||
            !args.TryGetDouble(x, out double px) || !args.TryGetDouble(y, out double py) || !args.TryGetDouble(z, out double pz))
            throw TextErrors.Argument(TextRef.Of("props.refusals.bad_position"), "Choose a valid position first.");
        var p = new WorldPosition(px, py, pz);
        PropGeometry.Validate(p);
        return p;
    }
    internal static Quaternion Rotation(ShaperArgs args)
    {
        if (!args.TryGetDouble("yaw", out double yaw) || !args.TryGetDouble("pitch", out double pitch) || !args.TryGetDouble("roll", out double roll))
            throw TextErrors.Argument(TextRef.Of("props.refusals.bad_turn"), "Choose a valid turn angle.");
        return PropGeometry.Rotation(yaw, pitch, roll, args.GetBool("free"));
    }
    /// <param name="Scale">The size the prop is placed at (1: the template's own).</param>
    private sealed record Change(PlacedProp? Before, PropTemplate? Template, WorldPosition Position, Quaternion Rotation, uint UsedItem, bool Remove,
        bool PlainChestCopy = false, float Scale = 1)
    {
        /// <summary>prop-hands: the same entity moves (<see cref="IPropWorld.MoveInPlace"/>); nothing is placed or removed.</summary>
        public bool InPlace { get; init; }
    }
    private static KeyValuePair<string, string>[] Arguments(ShaperArgs args) => args.Items.Where(p => p.Key != "preview.token").OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
    private string HoldWarning(string? language) => Id is "prop-move" or "prop-rotate" && !Props.NetworkHoldsAvailable
        ? " " + ShaperLocale.In(language, "props.hold_warning") : "";
    /// <param name="Note">What stayed and why, in plain words (empty, or starting with a space).</param>
    private sealed record Plan(Change[] Changes, OperationFootprint Footprint, string Note)
    {
        /// <summary>prop-hands: a hands-on put-down (its token, the object's name, and whether it was put down fresh).</summary>
        public HeldPut? Held { get; init; }
        /// <summary><see cref="AreaObjectPick.KeptItems"/>.</summary>
        public int KeptItems { get; init; }
        /// <summary>A whole row along this marked area; null: not one.</summary>
        public KilnShaper.Selections.ISelection? Line { get; init; }
    }
    private sealed record HeldPut(string Token, string Name, bool Fresh);
    private sealed record SavedPlan(string Token, string Operation, KeyValuePair<string, string>[] Arguments, RequestFlags Flags, Plan Plan, long Expires);
}
public sealed class PlacePropOperation(IPropWorld props) : PropEditOperation(props)
{
    public PlacePropOperation(ShaperServices services) : this(KilnPropWorld.For(services)) { }
    public override string Id => "prop-place";
    public override string DisplayName => "Place prop";
}
public sealed class MovePropsOperation(IPropWorld props) : PropEditOperation(props)
{
    public MovePropsOperation(ShaperServices services) : this(KilnPropWorld.For(services)) { }
    public override string Id => "prop-move";
    public override string DisplayName => "Move objects";
}
public sealed class RotatePropsOperation(IPropWorld props) : PropEditOperation(props)
{
    public RotatePropsOperation(ShaperServices services) : this(KilnPropWorld.For(services)) { }
    public override string Id => "prop-rotate";
    public override string DisplayName => "Turn objects";
}
public sealed class DuplicatePropsOperation(IPropWorld props) : PropEditOperation(props)
{
    public DuplicatePropsOperation(ShaperServices services) : this(KilnPropWorld.For(services)) { }
    public override string Id => "prop-duplicate";
    public override string DisplayName => "Copy objects";
}
public sealed class DeletePropsOperation(IPropWorld props) : PropEditOperation(props)
{
    public DeletePropsOperation(ShaperServices services) : this(KilnPropWorld.For(services)) { }
    public override string Id => "prop-delete";
    public override string DisplayName => "Remove objects";
}
