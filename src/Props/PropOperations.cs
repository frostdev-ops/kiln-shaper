using System.Numerics;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>Plans before the pipeline checks bases/limits. Every mutation then uses that exact frozen plan and K2 group.
/// Move, turn, copy and remove take the same objects as every area edit (<see cref="AreaObjects.Classify"/>): furniture,
/// props, stations, chests, trees, bushes, rocks and pickups. Flame Altars and blocked objects stay, objects with special
/// settings stay where they are, a container with items is only moved or removed with <c>confirm</c>, and the reply says
/// what stayed.</summary>
public abstract class PropEditOperation(IPropWorld props) : IShaperOperation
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
    public string Usage => Id + (Id is "prop-delete" or "prop-move" or "prop-rotate" ? " [selection or aimed prop] [confirm]" : " [selection or aimed prop]");

    /// <summary>What this tool does with the objects it takes.</summary>
    private AreaObjectUse Use => Id switch { "prop-delete" => AreaObjectUse.Remove, "prop-duplicate" => AreaObjectUse.Copy, _ => AreaObjectUse.Move };

    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        plans.Remove(context);
        try
        {
            if ((context.Request.Flags & RequestFlags.Temporary) != 0)
                throw new ArgumentException("Props are kept in the world. Turn off Temporary before editing props.");
            if (context.Selection is { } selection && context.Grant.MaxCells > 0 && selection.CellCount > context.Grant.MaxCells)
            {
                refusal = OperationOutcome.Refused(RefusalCode.TooLarge, "Select a smaller area first.");
                return OperationFootprint.None;
            }
            Plan plan;
            if (!context.PreviewOnly && context.Args.Get("preview.token") is { } token)
            {
                if (context.State.Extra.GetValueOrDefault("props.preview") is not SavedPlan saved || saved.Token != token || saved.Operation != Id ||
                    saved.Expires < Environment.TickCount64 || saved.Flags != (context.Request.Flags & ~RequestFlags.Preview) ||
                    !saved.Arguments.SequenceEqual(Arguments(context.Args)))
                    throw new ArgumentException("That preview expired or changed. Preview the props again.");
                plan = saved.Plan;
            }
            else plan = CreatePlan(context);
            if (PropLimits.Over(context, plan.Changes.Length, out int limit))
            {
                refusal = OperationOutcome.Refused(RefusalCode.TooLarge, FormattableString.Invariant($"This would change {plan.Changes.Length:N0} props; your limit is {limit:N0} per edit."));
                return OperationFootprint.None;
            }
            if (Denied(context, plan) is { } denied)
            {
                refusal = OperationOutcome.Refused(RefusalCode.WorldRefused, denied);
                return OperationFootprint.None;
            }
            plans.Add(context, plan);
            refusal = null;
            return plan.Footprint;
        }
        catch (ArgumentException e)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, e.Message);
            return OperationFootprint.None;
        }
    }

    public Task<OperationOutcome> RunAsync(OperationContext context)
    {
        if (!plans.TryGetValue(context, out var plan))
            return Task.FromResult(OperationOutcome.Refused(RefusalCode.BadArguments, "Choose the props and preview again."));
        plans.Remove(context);
        if (context.PreviewOnly)
        {
            var box = plan.Footprint.Box!.Value;
            var lo = context.World.CornerOf(box.Min);
            var hi = context.World.CornerOf(box.End);
            bool singlePlace = Id == "prop-place" || plan.Held is not null;
            // prop-hands: a held object's marker shows its final turn (the object's own, turned further by the tool).
            var heldAngles = plan.Held is not null ? PropGeometry.Angles(plan.Changes[0].Rotation) : default;
            double Angle(string key) => plan.Held is not null ? key switch { "yaw" => heldAngles.Yaw, "pitch" => heldAngles.Pitch, _ => heldAngles.Roll }
                : !singlePlace ? 0 : context.Args.GetBool("free") ? context.Args.GetDouble(key) % 360 : PropGeometry.SnapDegrees(context.Args.GetDouble(key));
            string token = Guid.NewGuid().ToString("N");
            context.State.Extra["props.preview"] = new SavedPlan(token, Id, Arguments(context.Args), context.Request.Flags & ~RequestFlags.Preview,
                plan, Environment.TickCount64 + 30_000);
            var center = singlePlace ? plan.Changes[0].Position : new WorldPosition((lo.X + hi.X) / 2, (lo.Y + hi.Y) / 2, (lo.Z + hi.Z) / 2);
            var data = new ShaperArgs().Set("kind", "props-preview").Set("count", plan.Changes.Length).Set("preview.token", token)
                .Set("preview", singlePlace ? "prop" : "box").Set("x", center.X).Set("y", center.Y).Set("z", center.Z)
                .Set("sizeX", singlePlace ? plan.Changes[0].Scale : hi.X - lo.X).Set("sizeY", singlePlace ? plan.Changes[0].Scale : hi.Y - lo.Y)
                .Set("sizeZ", singlePlace ? plan.Changes[0].Scale : hi.Z - lo.Z)
                .Set("yaw", Angle("yaw")).Set("pitch", Angle("pitch")).Set("roll", Angle("roll"))
                .Set("name", plan.Held?.Name ?? (singlePlace ? plan.Changes[0].Template!.DisplayName : $"{plan.Changes.Length} props"));
            if (plan.Held is { } held)
            {
                data.Set("held", held.Token);
                string ready = Id == "prop-duplicate" ? $"Ready to place a copy of {held.Name} here." : $"Ready to put {held.Name} down here.";
                return Task.FromResult(OperationOutcome.Done(ready + plan.Note, data: data));
            }
            string warning = Id == "prop-duplicate" && plan.Changes.Any(change => change.PlainChestCopy) ? " Copies are plain chests." : "";
            if (warning.Length > 0) data.Set("name", data.GetString("name") + "." + warning);
            return Task.FromResult(OperationOutcome.Done($"Ready: {plan.Changes.Length} prop(s)." + warning + plan.Note + HoldWarning(), data: data));
        }
        context.Cancel.ThrowIfCancellationRequested();
        context.State.Extra.Remove("props.preview");
        // Revalidate catalog exclusions and identities after planning; never silently edit a changed/reused entity.
        // prop-hands: a hands-on put-down never takes confirm: a fresh put-down only ever moves an empty object.
        bool confirmed = plan.Held is null && AreaObjects.Confirmed(context);
        foreach (var change in plan.Changes)
        {
            if (change.Template is { } t && (Id == "prop-place" ? ResolvePlaceable(t.Id.ToString()) : Props.Catalogue.ResolveObject(t.Id)) is null)
                return Task.FromResult(OperationOutcome.Refused(RefusalCode.BadArguments, "That prop is no longer available. Choose another."));
            if (change.Before is { } before && Props.Get(before.Entity) != before)
                return Task.FromResult(OperationOutcome.Refused(RefusalCode.WorldRefused, plan.Held is not null
                    ? "That object changed since you picked it up. Put it back and pick it up again." : "A selected prop changed. Select it again."));
            // Items put in a container after the preview would be destroyed with it: that needs a fresh look (or confirm).
            if (change.Remove && !confirmed && change.Before is { } container && Props.ItemsInside(container.Entity) is not 0)
                return Task.FromResult(OperationOutcome.Refused(RefusalCode.WorldRefused, "A container changed since the preview. Preview the props again."));
        }
        if (Denied(context, plan) is { } denied)
            return Task.FromResult(OperationOutcome.Refused(RefusalCode.WorldRefused, denied));
        using var group = context.World.BeginGroup(context.Edit);
        int changed = 0, holds = 0, unreadable = 0;
        EntityId lastPlaced = EntityId.None;
        foreach (var change in plan.Changes)
        {
            EntityId placed = EntityId.None;
            if (change.InPlace && change.Before is { } moving)
            {
                // prop-hands: the same entity moves (Build.SetPropTransform, once a Kiln has it): items, settings and holds stay.
                var moved = Props.MoveInPlace(moving.Entity, change.Position, change.Rotation, PropScales.ToPlace(change.Scale), group.Options);
                if (!moved.Ok) return FinishFailure(moved.Text.Length > 0 ? moved.Text : "The object couldn't be moved.");
                lastPlaced = moving.Entity;
                changed++;
                continue;
            }
            if (change.Template is { } template)
            {
                placed = Props.Place(template, change.Position, change.Rotation, change.UsedItem, group.Options, PropScales.ToPlace(change.Scale));
                if (placed == EntityId.None) return FinishFailure("A prop couldn't be placed.");
                lastPlaced = placed;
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
                    if (placed != EntityId.None && !Props.Remove(placed, group.Options))
                    {
                        changed++;
                        return FinishFailure("A prop couldn't be removed.");
                    }
                    if (!kept) return FinishFailure("A prop couldn't be removed.");
                    if (plan.Held is not null) return FinishFailure("That object changed since you picked it up. Put it back and pick it up again.");
                    if (removal == PropRemoval.HoldsItems) holds++;
                    else unreadable++;
                    continue;
                }
            }
            changed++;
        }
        string itemsNote = AreaObjects.ItemsNote(context, holds, unreadable);
        if (plan.Held is { } put)
        {
            var source = plan.Changes[0].Before!;
            string text = Id == "prop-duplicate" ? $"Copied {put.Name}." : put.Fresh ? PropHands.MovedFresh : $"Moved {put.Name}.";
            var answer = new ShaperArgs().Set("kind", "prop-held").Set("held", put.Token).Set("entity", (long)source.Entity.Value)
                .Set("placed", (long)lastPlaced.Value);
            return Task.FromResult(OperationOutcome.Done(text + plan.Note, journal: group.Commit(), data: answer));
        }
        return Task.FromResult(OperationOutcome.Done($"{DisplayName}: {changed} prop(s)." + plan.Note + itemsNote + HoldWarning(), journal: group.Commit()));

        Task<OperationOutcome> FinishFailure(string text)
        {
            long journal = group.Commit();
            return Task.FromResult(new OperationOutcome(false, RefusalCode.WorldRefused,
                (changed == 0 ? text : text + " Some props changed; use Undo to put them back.") + plan.Note + HoldWarning(), JournalId: journal));
        }
    }

    private string? Denied(OperationContext context, Plan plan)
    {
        foreach (var change in plan.Changes)
        {
            if (change.Remove && change.Before is { } original && IdentityReason(original) is { } identity)
                return identity;
            if ((change.Remove || change.InPlace) && change.Before is { } before && Props.MayChange(context.Caller.Player, before.Position, true) is { Ok: false } remove)
                return remove.Text;
            if (change.Template is not null && Props.MayChange(context.Caller.Player, change.Position, false) is { Ok: false } place)
                return place.Text;
        }
        return null;
    }

    /// <summary>Why a prop with settings tied to it can't be moved, turned or removed (they don't follow it to a new spot,
    /// and a removed one comes back without them), or null.</summary>
    private string? IdentityReason(PlacedProp original)
    {
        if (Id is "prop-move" or "prop-rotate")
        {
            bool chestLike = original.TemplateName.Contains("Storage", StringComparison.OrdinalIgnoreCase) ||
                original.TemplateName.Contains("Chest", StringComparison.OrdinalIgnoreCase) && !original.TemplateName.Contains("Chestplate", StringComparison.OrdinalIgnoreCase);
            if (chestLike && !Props.LootChestsAvailable)
                return "This server can't check this chest's settings right now. Try moving or turning it again later.";
        }
        var identityState = Props.IdentityState(original.Entity);
        if ((identityState & PropIdentityState.LootChest) != 0)
            return Id == "prop-delete" ? "This is a set-up loot chest. Clear it from the Chests tab before removing it."
                : "This is a set-up loot chest. Move it from the Chests tab, or clear it first.";
        if ((identityState & PropIdentityState.AltarClass) != 0)
            return "This altar has special settings. Clear them before changing it.";
        if ((identityState & PropIdentityState.NetworkHold) != 0)
            return "This prop is hidden from some players. Clear that setting before changing it.";
        return null;
    }

    /// <summary>The one-object answer when the only object chosen stays: the exact reason beats a count.</summary>
    private string? SingleReason(PlacedProp prop)
    {
        if ((prop.Flags & PropFlags.Altar) != 0) return "Flame Altars can't be edited as props.";
        if (Props.Catalogue.ResolveObject(prop.Template) is null) return "This object can't be edited as a prop.";
        return Use == AreaObjectUse.Copy ? null : IdentityReason(prop);
    }

    private Plan CreatePlan(OperationContext c)
    {
        var args = c.Args;
        bool refund = (c.Request.Flags & RequestFlags.Refund) != 0; // Permission checked by M1's pipeline, not a client-supplied item id.
        var changes = new List<Change>();
        string note = "";
        if (Id == "prop-place")
        {
            var template = ResolvePlaceable(args.GetString("template")) ?? throw new ArgumentException("Choose an available prop first.");
            var pos = Position(args, "x", "y", "z", required: true);
            // prop-hands: Place more sends the size it read from an object; bounded here, the server's call.
            float size = 1;
            if (args.Has("scale"))
            {
                if (!args.TryGetDouble("scale", out double asked)) throw new ArgumentException("Choose a valid size.");
                if (PropScales.Requested(asked, Props.ScaleAvailable) is { } why) throw new ArgumentException(why);
                size = PropScales.IsNormal((float)asked) ? 1 : (float)asked;
            }
            changes.Add(new(null, template, pos, Rotation(args), refund ? template.ItemId : uint.MaxValue, false, Scale: size));
        }
        else if (Id is "prop-move" or "prop-duplicate" && args.Get("held") is { Length: > 0 })
            return HeldPlan(c, refund);
        else
        {
            IReadOnlyList<PlacedProp> found;
            if (args.Has("entity"))
            {
                if (!args.TryGetLong("entity", out var id) || id <= 0 || id > uint.MaxValue) throw new ArgumentException("Aim at a prop first.");
                var prop = Props.Get(new((uint)id)) ?? throw new ArgumentException("That prop is no longer there.");
                found = [prop];
            }
            else if (args.GetBool("picked"))
            {
                if (c.State.Extra.GetValueOrDefault("props.selection") is not PlacedProp[] picked) throw new ArgumentException("Select the props again first.");
                found = picked.Select(p => Props.Get(p.Entity) == p ? p : throw new ArgumentException("A selected prop changed. Select it again.")).ToArray();
            }
            else if (c.Selection is { } selection)
                found = Props.Query(selection.Bounds).Where(p => selection.Contains(c.World.CellOf(p.Position))).ToArray();
            else if (c.State.Extra.GetValueOrDefault("props.selection") is PlacedProp[] saved)
                found = saved.Select(p => Props.Get(p.Entity) == p ? p : throw new ArgumentException("A selected prop changed. Select it again.")).ToArray();
            else throw new ArgumentException("Select an area or aim at a prop first.");
            var pick = AreaObjects.Classify(c, Props, Use, found);
            note = pick.Note;
            if (pick.Taken.Length == 0)
            {
                if (found.Count == 1 && SingleReason(found[0]) is { } why) throw new ArgumentException(why);
                throw new ArgumentException(note.Length == 0 ? "There are no editable props in that selection." : "Nothing to change." + note);
            }
            var delta = Position(args, "dx", "dy", "dz", false);
            var turn = Rotation(args);
            foreach (var prop in pick.Taken)
            {
                var template = Props.Catalogue.ResolveObject(prop.Template) ?? throw new ArgumentException("One of these props isn't safe to edit.");
                float scale = Id == "prop-delete" ? 1 : PropScales.Keep(prop.Scale, Props.ScaleAvailable,
                    "A prop stretched unevenly can't be moved, turned or copied.", "Scaled props can't be moved, turned or copied on this server.");
                var target = Id is "prop-move" or "prop-duplicate" ?
                    new WorldPosition(prop.Position.X + delta.X, prop.Position.Y + delta.Y, prop.Position.Z + delta.Z) : prop.Position;
                PropGeometry.Validate(target);
                var rotation = Id == "prop-rotate" ? Quaternion.Normalize(turn * prop.Rotation) : prop.Rotation;
                // Moving a prop preserves its existing refund exactly. Copying is a new creative placement.
                uint item = Id == "prop-duplicate" ? (refund ? template.ItemId : uint.MaxValue) : prop.ItemId is 0 or uint.MaxValue ? uint.MaxValue : prop.ItemId;
                changes.Add(new(prop, Id == "prop-delete" ? null : template, target, rotation, item, Id != "prop-duplicate",
                    Id == "prop-duplicate" && (Props.IdentityState(prop.Entity) & PropIdentityState.LootChest) != 0, scale));
            }
        }
        // Kiln's prop placement base check covers +/- 0.5 m, not only its anchor cell. The pipeline must
        // authorize that whole envelope before it can safely opt into InBases for the grouped calls.
        CellPos[] cells = changes.SelectMany(change => change.Before is { } old
                ? new[] { old.Position, change.Position } : new[] { change.Position })
            .SelectMany(p => new[] { c.World.CellOf(new(p.X - .5, p.Y - .5, p.Z - .5)), c.World.CellOf(new(p.X + .5, p.Y + .5, p.Z + .5)) }).ToArray();
        int minX = cells.Min(p => p.X), minY = cells.Min(p => p.Y), minZ = cells.Min(p => p.Z);
        var bounds = new CellBox(minX, minY, minZ, checked(cells.Max(p => p.X) - minX + 1),
            checked(cells.Max(p => p.Y) - minY + 1), checked(cells.Max(p => p.Z) - minZ + 1));
        return new(changes.ToArray(), new(bounds, Math.Max(changes.Count, c.Selection?.CellCount ?? 1))
        { ProtectedTargets = changes.Where(change => (change.Remove || change.InPlace) && change.Before is not null).Select(change => change.Before!.Entity).ToHashSet() }, note);
    }

    /// <summary>prop-hands: the area edits' footprint of these changes (both ends of a move, with Kiln's half-metre base check).</summary>
    private static OperationFootprint FootprintOf(OperationContext c, IReadOnlyList<Change> changes)
    {
        CellPos[] cells = changes.SelectMany(change => change.Before is { } old ? new[] { old.Position, change.Position } : new[] { change.Position })
            .SelectMany(p => new[] { c.World.CellOf(new(p.X - .5, p.Y - .5, p.Z - .5)), c.World.CellOf(new(p.X + .5, p.Y + .5, p.Z + .5)) }).ToArray();
        int minX = cells.Min(p => p.X), minY = cells.Min(p => p.Y), minZ = cells.Min(p => p.Z);
        var bounds = new CellBox(minX, minY, minZ, checked(cells.Max(p => p.X) - minX + 1),
            checked(cells.Max(p => p.Y) - minY + 1), checked(cells.Max(p => p.Z) - minZ + 1));
        return new(bounds, changes.Count)
        { ProtectedTargets = changes.Where(change => (change.Remove || change.InPlace) && change.Before is not null).Select(change => change.Before!.Entity).ToHashSet() };
    }

    /// <summary>prop-hands: one object picked up (or copied) by hand and put down at an exact spot: <c>entity</c> (the server's
    /// id from the aimed-object answer), <c>x</c>/<c>y</c>/<c>z</c> (the spot), <c>yaw</c>/<c>pitch</c>/<c>roll</c>/<c>free</c>
    /// (a turn on top of its own), <c>held</c> (the pick-up's token, echoed back). The server checks everything again: the
    /// object rule, reach, the spot's numbers, and (until Kiln moves objects in place) that a moved one has nothing inside and
    /// no settings, so placing a fresh one and removing the old loses nothing.</summary>
    private Plan HeldPlan(OperationContext c, bool refund)
    {
        var args = c.Args;
        bool copy = Id == "prop-duplicate";
        if (!args.TryGetLong("entity", out var id) || id <= 0 || id > uint.MaxValue) throw new ArgumentException("Aim at an object first.");
        var prop = Props.Get(new((uint)id)) ?? throw new ArgumentException("That object is no longer there.");
        string token = args.GetString("held");
        if (token.Length > 64) throw new ArgumentException("Pick the object up again.");
        var target = Position(args, "x", "y", "z", required: true);
        if ((copy ? PropHands.CopyRefusal(c, Props, prop, out _) : PropHands.MoveRefusal(c, Props, prop, target, out _)) is { } why)
            throw new ArgumentException(why);
        if ((PropHands.OutOfReach(c, prop.Position, "That object") ?? PropHands.OutOfReach(c, target, "That spot")) is { } far)
            throw new ArgumentException(far);
        var template = Props.Catalogue.ResolveObject(prop.Template) ?? throw new ArgumentException("This object can't be picked up.");
        var rotation = Quaternion.Normalize(Rotation(args) * prop.Rotation);
        bool inPlace = !copy && Props.MoveInPlaceAvailable;
        float scale = inPlace ? PropScales.Uniform(prop.Scale) is { } own && !PropScales.IsNormal(own) ? own : 1
            : PropScales.Keep(prop.Scale, Props.ScaleAvailable, "This object is stretched unevenly, so Shaper can't put it down again.",
                "This object has a different size, and this server can't place objects at a different size.");
        // A move keeps its refund exactly; a copy is a new creative placement (its refund needs the refund node).
        uint item = copy ? (refund ? template.ItemId : uint.MaxValue) : prop.ItemId is 0 or uint.MaxValue ? uint.MaxValue : prop.ItemId;
        var change = new Change(prop, template, target, rotation, item, Remove: !copy && !inPlace,
            PlainChestCopy: copy && (Props.IdentityState(prop.Entity) & PropIdentityState.LootChest) != 0, Scale: scale) { InPlace = inPlace };
        // s8-1218: Kiln 32.18's undo puts the object back at the size it had, so a move needs no size note.
        string note = copy ? PropHands.CopyNote(Props, prop) : "";
        return new([change], FootprintOf(c, [change]), note) { Held = new(token, Props.NameOf(prop), !copy && !inPlace) };
    }

    /// <summary>prop-hands: a kind <c>prop-place</c> takes: the Props list's (by id or name), or by id any object kind an area
    /// edit takes (Place more's eyedropper: trees, stations, chests).</summary>
    private PropTemplate? ResolvePlaceable(string value) =>
        Props.Catalogue.Resolve(value) ?? (Guid.TryParse(value, out var id) ? Props.Catalogue.ResolveObject(id) : null);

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
            throw new ArgumentException("Choose a valid position first.");
        var p = new WorldPosition(px, py, pz);
        PropGeometry.Validate(p);
        return p;
    }
    internal static Quaternion Rotation(ShaperArgs args)
    {
        if (!args.TryGetDouble("yaw", out double yaw) || !args.TryGetDouble("pitch", out double pitch) || !args.TryGetDouble("roll", out double roll))
            throw new ArgumentException("Choose a valid turn angle.");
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
    private string HoldWarning() => Id is "prop-move" or "prop-rotate" && !Props.NetworkHoldsAvailable
        ? " Couldn't check for holds on this server, so a hold on these props won't follow them." : "";
    /// <param name="Note">What stayed and why, in plain words (empty, or starting with a space).</param>
    private sealed record Plan(Change[] Changes, OperationFootprint Footprint, string Note)
    {
        /// <summary>prop-hands: a hands-on put-down (its token, the object's name, and whether it was put down fresh).</summary>
        public HeldPut? Held { get; init; }
    }
    private sealed record HeldPut(string Token, string Name, bool Fresh);
    private sealed record SavedPlan(string Token, string Operation, KeyValuePair<string, string>[] Arguments, RequestFlags Flags, Plan Plan, long Expires);
}
public sealed class PlacePropOperation(IPropWorld props) : PropEditOperation(props)
{
    public PlacePropOperation(ShaperServices services) : this(new KilnPropWorld(() => services.Settings.UnsafeProps)) { }
    public override string Id => "prop-place";
    public override string DisplayName => "Place prop";
}
public sealed class MovePropsOperation(IPropWorld props) : PropEditOperation(props)
{
    public MovePropsOperation(ShaperServices services) : this(new KilnPropWorld(() => services.Settings.UnsafeProps)) { }
    public override string Id => "prop-move";
    public override string DisplayName => "Move props";
}
public sealed class RotatePropsOperation(IPropWorld props) : PropEditOperation(props)
{
    public RotatePropsOperation(ShaperServices services) : this(new KilnPropWorld(() => services.Settings.UnsafeProps)) { }
    public override string Id => "prop-rotate";
    public override string DisplayName => "Turn props";
}
public sealed class DuplicatePropsOperation(IPropWorld props) : PropEditOperation(props)
{
    public DuplicatePropsOperation(ShaperServices services) : this(new KilnPropWorld(() => services.Settings.UnsafeProps)) { }
    public override string Id => "prop-duplicate";
    public override string DisplayName => "Copy props";
}
public sealed class DeletePropsOperation(IPropWorld props) : PropEditOperation(props)
{
    public DeletePropsOperation(ShaperServices services) : this(new KilnPropWorld(() => services.Settings.UnsafeProps)) { }
    public override string Id => "prop-delete";
    public override string DisplayName => "Remove props";
}
