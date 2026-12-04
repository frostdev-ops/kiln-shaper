using System.Numerics;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>Plans before the pipeline checks bases/limits. Every mutation then uses that exact frozen plan and K2 group.</summary>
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
    public string Usage => Id + " [selection or aimed prop]";

    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        plans.Remove(context);
        try
        {
            if ((context.Request.Flags & RequestFlags.Temporary) != 0)
                throw new ArgumentException("Props are kept in the world. Turn off Temporary before editing props.");
            if (context.Selection is { } selection && selection.CellCount > context.Grant.MaxCells)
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
            int limit = context.Services?.Settings.Find(context.Grant.Group)?.MaxPropsPerEdit ?? 2000;
            if (plan.Changes.Length > limit)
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
            bool singlePlace = Id == "prop-place";
            double Angle(string key) => !singlePlace ? 0 : context.Args.GetBool("free") ? context.Args.GetDouble(key) % 360 : PropGeometry.SnapDegrees(context.Args.GetDouble(key));
            string token = Guid.NewGuid().ToString("N");
            context.State.Extra["props.preview"] = new SavedPlan(token, Id, Arguments(context.Args), context.Request.Flags & ~RequestFlags.Preview,
                plan, Environment.TickCount64 + 30_000);
            var center = singlePlace ? plan.Changes[0].Position : new WorldPosition((lo.X + hi.X) / 2, (lo.Y + hi.Y) / 2, (lo.Z + hi.Z) / 2);
            var data = new ShaperArgs().Set("kind", "props-preview").Set("count", plan.Changes.Length).Set("preview.token", token)
                .Set("preview", singlePlace ? "prop" : "box").Set("x", center.X).Set("y", center.Y).Set("z", center.Z)
                .Set("sizeX", singlePlace ? 1 : hi.X - lo.X).Set("sizeY", singlePlace ? 1 : hi.Y - lo.Y).Set("sizeZ", singlePlace ? 1 : hi.Z - lo.Z)
                .Set("yaw", Angle("yaw")).Set("pitch", Angle("pitch")).Set("roll", Angle("roll"))
                .Set("name", singlePlace ? plan.Changes[0].Template!.DisplayName : $"{plan.Changes.Length} props");
            string warning = Id == "prop-delete" && plan.Changes.Any(change => change.Before is { } before && PropScales.UndoLosesSize(before.Scale, Props.ScaleAvailable))
                ? " Undo brings it back at normal size." : Id == "prop-duplicate" && plan.Changes.Any(change => change.PlainChestCopy)
                ? " Copies are plain chests." : "";
            if (warning.Length > 0) data.Set("name", data.GetString("name") + "." + warning);
            return Task.FromResult(OperationOutcome.Done($"Ready: {plan.Changes.Length} prop(s)." + warning + SkippedText(plan.Skipped) + HoldWarning(), data: data));
        }
        context.Cancel.ThrowIfCancellationRequested();
        context.State.Extra.Remove("props.preview");
        // Revalidate catalog exclusions and identities after planning; never silently edit a changed/reused entity.
        foreach (var change in plan.Changes)
        {
            if (change.Template is { } t && Props.Catalogue.Resolve(t.Id.ToString()) is null)
                return Task.FromResult(OperationOutcome.Refused(RefusalCode.BadArguments, "That prop is no longer available. Choose another."));
            if (change.Before is { } before && Props.Get(before.Entity) != before)
                return Task.FromResult(OperationOutcome.Refused(RefusalCode.WorldRefused, "A selected prop changed. Select it again."));
        }
        if (Denied(context, plan) is { } denied)
            return Task.FromResult(OperationOutcome.Refused(RefusalCode.WorldRefused, denied));
        using var group = context.World.BeginGroup(context.Edit);
        int changed = 0;
        foreach (var change in plan.Changes)
        {
            EntityId placed = EntityId.None;
            if (change.Template is { } template)
            {
                placed = Props.Place(template, change.Position, change.Rotation, change.UsedItem, group.Options, PropScales.ToPlace(change.Scale));
                if (placed == EntityId.None) return FinishFailure("A prop couldn't be placed.");
            }
            if (change.Remove && change.Before is { } old && !Props.Remove(old.Entity, group.Options))
            {
                if (placed != EntityId.None && !Props.Remove(placed, group.Options)) changed++;
                return FinishFailure("A prop couldn't be removed.");
            }
            changed++;
        }
        return Task.FromResult(OperationOutcome.Done($"{DisplayName}: {changed} prop(s)." + SkippedText(plan.Skipped) + HoldWarning(), journal: group.Commit()));

        Task<OperationOutcome> FinishFailure(string text)
        {
            long journal = group.Commit();
            return Task.FromResult(new OperationOutcome(false, RefusalCode.WorldRefused,
                (changed == 0 ? text : text + " Some props changed; use Undo to put them back.") + SkippedText(plan.Skipped) + HoldWarning(), JournalId: journal));
        }
    }

    private string? Denied(OperationContext context, Plan plan)
    {
        foreach (var change in plan.Changes)
        {
            if (Id is "prop-move" or "prop-rotate" && change.Before is { } original)
            {
                bool chestLike = original.TemplateName.Contains("Storage", StringComparison.OrdinalIgnoreCase) ||
                    original.TemplateName.Contains("Chest", StringComparison.OrdinalIgnoreCase) && !original.TemplateName.Contains("Chestplate", StringComparison.OrdinalIgnoreCase);
                if (chestLike && !Props.LootChestsAvailable)
                    return "This server can't check this chest's settings right now. Try moving or turning it again later.";
                var identityState = Props.IdentityState(original.Entity);
                if ((identityState & PropIdentityState.LootChest) != 0)
                    return "This is a set-up loot chest. Move it from the Chests tab, or clear it first.";
                if ((identityState & PropIdentityState.AltarClass) != 0)
                    return "This altar has special settings. Clear them before changing it.";
                if ((identityState & PropIdentityState.NetworkHold) != 0)
                    return "This prop is hidden from some players. Clear that setting before changing it.";
            }
            if (change.Remove && change.Before is { } before && Props.MayChange(context.Caller.Player, before.Position, true) is { Ok: false } remove)
                return remove.Text;
            if (change.Template is not null && Props.MayChange(context.Caller.Player, change.Position, false) is { Ok: false } place)
                return place.Text;
        }
        return null;
    }

    private Plan CreatePlan(OperationContext c)
    {
        var args = c.Args;
        bool refund = (c.Request.Flags & RequestFlags.Refund) != 0; // Permission checked by M1's pipeline, not a client-supplied item id.
        var changes = new List<Change>();
        int skipped = 0;
        if (Id == "prop-place")
        {
            var template = Props.Catalogue.Resolve(args.GetString("template")) ?? throw new ArgumentException("Choose an available prop first.");
            var pos = Position(args, "x", "y", "z", required: true);
            changes.Add(new(null, template, pos, Rotation(args), refund ? template.ItemId : uint.MaxValue, false));
        }
        else
        {
            IReadOnlyList<PlacedProp> selected;
            if (args.Has("entity"))
            {
                if (!args.TryGetLong("entity", out var id) || id <= 0 || id > uint.MaxValue) throw new ArgumentException("Aim at a prop first.");
                var prop = Props.Get(new((uint)id)) ?? throw new ArgumentException("That prop is no longer there.");
                selected = [prop];
            }
            else if (args.GetBool("picked"))
            {
                if (c.State.Extra.GetValueOrDefault("props.selection") is not PlacedProp[] picked) throw new ArgumentException("Select the props again first.");
                selected = picked.Select(p => Props.Get(p.Entity) == p ? p : throw new ArgumentException("A selected prop changed. Select it again.")).ToArray();
            }
            else if (c.Selection is { } selection)
            {
                var inArea = Props.Query(selection.Bounds).Where(p => selection.Contains(c.World.CellOf(p.Position))).ToArray();
                selected = inArea.Where(p => (p.Flags & PropFlags.Altar) == 0 && Props.Catalogue.Resolve(p.Template.ToString()) is not null).ToArray();
                skipped = inArea.Length - selected.Count;
            }
            else if (c.State.Extra.GetValueOrDefault("props.selection") is PlacedProp[] saved)
                selected = saved.Select(p => Props.Get(p.Entity) == p ? p : throw new ArgumentException("A selected prop changed. Select it again.")).ToArray();
            else throw new ArgumentException("Select an area or aim at a prop first.");
            if (selected.Count == 0) throw new ArgumentException("There are no editable props in that selection." + SkippedText(skipped));
            var delta = Position(args, "dx", "dy", "dz", false);
            var turn = Rotation(args);
            foreach (var prop in selected)
            {
                if ((prop.Flags & PropFlags.Altar) != 0) throw new ArgumentException("Flame Altars can't be edited as props.");
                var template = Props.Catalogue.Resolve(prop.Template.ToString()) ?? throw new ArgumentException("One of these props isn't safe to edit.");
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
        { ProtectedTargets = changes.Where(change => change.Remove && change.Before is not null).Select(change => change.Before!.Entity).ToHashSet() }, skipped);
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
        bool PlainChestCopy = false, float Scale = 1);
    private static KeyValuePair<string, string>[] Arguments(ShaperArgs args) => args.Items.Where(p => p.Key != "preview.token").OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
    private string HoldWarning() => Id is "prop-move" or "prop-rotate" && !Props.NetworkHoldsAvailable
        ? " Couldn't check for holds on this server, so a hold on these props won't follow them." : "";
    private static string SkippedText(int count) => count == 0 ? "" : $" Skipped {count} prop{(count == 1 ? "" : "s")} (Flame Altars or unavailable props).";
    private sealed record Plan(Change[] Changes, OperationFootprint Footprint, int Skipped);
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
