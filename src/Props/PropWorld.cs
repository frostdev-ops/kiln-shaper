using System.Numerics;
using Kiln;

namespace KilnShaper.Props;

/// <summary>Known state that is tied to one entity identity, not the template/transform in PlacedProp.</summary>
[Flags]
public enum PropIdentityState { None = 0, LootChest = 1, AltarClass = 2, NetworkHold = 4 }

/// <summary>What a removal did (<see cref="IPropWorld.TryRemove"/>).</summary>
public enum PropRemoval
{
    /// <summary>The object is gone.</summary>
    Removed,
    /// <summary>The world wouldn't remove it (gone already, a zone, a handler): the edit's usual failure.</summary>
    Failed,
    /// <summary>Kiln kept it because it holds items (Kiln 32.18 <c>PropRemoveRefusal.HoldsItems</c>).</summary>
    HoldsItems,
    /// <summary>Kiln kept it because what it holds couldn't be read (Kiln 32.18 <c>PropRemoveRefusal.ItemsUnreadable</c>).</summary>
    ItemsUnreadable,
}

/// <summary>Prop-only extension seam to M1's world, whose transaction options are passed to every write.</summary>
public interface IPropWorld
{
    PropCatalogue Catalogue { get; }
    PlacedProp? Get(EntityId entity);
    IReadOnlyList<PlacedProp> Query(CellBox box);
    /// <summary>Known bounds reaching this box, for copy hints only. A missing extent never changes what an edit selects.</summary>
    IReadOnlyList<Kiln.PropGeometry> Overlaps(WorldPosition min, WorldPosition max) => [];
    PropActionResult MayChange(EntityId player, WorldPosition position, bool removal);
    bool LootChestsAvailable => true;
    bool NetworkHoldsAvailable => true;
    /// <summary>The game build can place a prop at a size (Kiln's <c>build.prop_scale</c>, Kiln 32.17).</summary>
    bool ScaleAvailable => false;
    PropIdentityState IdentityState(EntityId entity);
    /// <param name="scale">The prop's absolute uniform size; null: the template's own (as every placement before 32.17).</param>
    EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null);
    /// <summary>Mark a newly placed world loot chest as having already rolled. A backend without this support
    /// must refuse the copy while the server forbids fresh loot.</summary>
    Task<bool> SuppressRandomLoot(EntityId entity) => Task.FromResult(false);
    bool Remove(EntityId entity, BuildOptions options);
    /// <summary>s8-1218: removes the object as <see cref="Remove"/> does and says why not. With <paramref name="keepFilled"/>
    /// (the player didn't say <c>confirm</c>), Kiln 32.18 keeps an object that holds items, or whose items can't be read
    /// (<c>BuildOptions.KeepFilledContainers</c>, <c>Build.TryRemoveProp</c>): it checks right before the game removes it, so
    /// nothing can fill it in between. Only this call gets the switch, never the edit's transaction: an object the same edit
    /// just placed has no inventory set up yet, so Kiln would keep it too. Without Kiln 32.18 it removes as before (Shaper's own
    /// check a moment earlier is the guard).</summary>
    PropRemoval TryRemove(EntityId entity, BuildOptions options, bool keepFilled) =>
        Remove(entity, options) ? PropRemoval.Removed : PropRemoval.Failed;
    /// <summary>How many slots of the object's inventory hold an item: 0 when it has no inventory or an empty one, null
    /// when that can't be read. Removing an object takes what is in it too; Kiln 32.18's undo brings the items back.</summary>
    int? ItemsInside(EntityId entity) => null;

    /// <summary>prop-hands: Kiln can move an object in place, keeping its entity (its items, chest settings and holds),
    /// journaled in the edit's transaction: the planned <c>Build.SetPropTransform</c>. No Kiln has it yet (it was dropped
    /// from 32.17: the game makes a static object's collision once), so this stays false until one does.</summary>
    bool MoveInPlaceAvailable => false;

    /// <summary>prop-hands: moves the object in place (see <see cref="MoveInPlaceAvailable"/>) at its own size
    /// (<paramref name="scale"/>: null keeps it). The answer says why not in plain words.</summary>
    PropActionResult MoveInPlace(EntityId entity, WorldPosition position, Quaternion rotation, float? scale, BuildOptions options) =>
        PropActionResult.Refused(Core.Texts.TextRef.Of("props.refusals.no_move_in_place"));

    /// <summary>prop-hands: what players call the object (Kiln's never-empty <see cref="PlacedProp.DisplayName"/>).</summary>
    string NameOf(PlacedProp prop) => prop.DisplayName;
}

[ServerOnly]
internal sealed partial class KilnPropWorld(Func<IReadOnlyList<string>> exclusions) : IPropWorld
{
    private PropCatalogue? catalogue;
    public PropCatalogue Catalogue
    {
        get
        {
            if (catalogue is not null) return catalogue;
            if (!Spawn.Available || !Build.Available) throw new KilnUnavailableException("kiln.build", "Props aren't ready yet.");
            var templates = Spawn.Templates;
            if (templates.Count == 0) throw new InvalidOperationException("Props are still loading. Try again shortly.");
            var icons = new Dictionary<Guid, uint>();
            if (Items.Available)
                foreach (var item in Items.All)
                    if (Build.TemplateOf(item.Id.Value) is { } guid) icons.TryAdd(guid, item.Id.Value);
            var source = PropCatalogue.FromTemplates(templates, () => [], FamilyOf);
            var areaTemplates = PropCatalogue.AreaTemplatesOf(templates, new HashSet<Guid>(icons.Keys), FamilyOf)
                .Select(t => t with { ItemId = icons.GetValueOrDefault(t.Id) }).ToArray();
            return catalogue = new PropCatalogue(source.Search().Select(t => t with { ItemId = icons.GetValueOrDefault(t.Id) }), exclusions)
            {
                AreaTemplates = areaTemplates,
                LivingTemplates = source.LivingTemplates,
            };
        }
    }
    // s8-1218: the game's family of a template (Kiln 32.18 TemplateInfo.Family; "" when unknown or on an older SDK).
#if KILN_3218
    private static string FamilyOf(TemplateInfo t) => t.Family ?? "";
#else
    private static string FamilyOf(TemplateInfo t) => "";
#endif
    public PlacedProp? Get(EntityId entity) => Build.Available ? Build.Prop(entity) : null;
    public IReadOnlyList<PlacedProp> Query(CellBox box) => Build.Available ? Build.Props(box, PropFilter.All) : [];
    public IReadOnlyList<Kiln.PropGeometry> Overlaps(WorldPosition min, WorldPosition max)
    {
        if (!Build.Available) return [];
        try
        {
            if (Capabilities.Is("build.props_overlap"))
                return Build.PropsOverlapping(min, max, PropExtent.Model, PropFilter.All).Matches;
            if (Capabilities.Is("build.props_overlap_collider"))
                return Build.PropsOverlapping(min, max, PropExtent.Collider, PropFilter.All).Matches;
        }
        catch (Exception e) when (e is KilnUnavailableException or BuildException)
        {
            // A world transition can take away this optional warning after the capability check.
        }
        return [];
    }
    public int? ItemsInside(EntityId entity)
    {
        if (!Items.Available) return null;
        try { return Items.Read(entity)?.UsedSlots ?? 0; }
        catch (KilnUnavailableException) { return null; }
    }
    public bool LootChestsAvailable => LootChests.Available;
    public bool NetworkHoldsAvailable => NetEntityHolds.Available;
    // prop-hands: MoveInPlaceAvailable/MoveInPlace keep their "not yet" defaults. When a Kiln ships Build.SetPropTransform,
    // they call it here (with ProtectedOptions, like Place and Remove) behind that Kiln's #if.
    public string NameOf(PlacedProp prop)
    {
        try { return prop.DisplayName; }
        catch (KilnUnavailableException) { return Catalogue.ResolveObject(prop.Template)?.DisplayName ?? prop.TemplateName; }
    }
#if KILN_3217
    public bool ScaleAvailable => Build.PropScaleAvailable;
#endif
    public PropIdentityState IdentityState(EntityId entity)
    {
        var state = PropIdentityState.None;
        if (LootChests.Available && LootChests.Get(entity) is not null) state |= PropIdentityState.LootChest;
        if (AltarClasses.Available && AltarClasses.Get(entity) is not null) state |= PropIdentityState.AltarClass;
        if (NetEntityHolds.Available && NetEntityHolds.IsHeld(entity)) state |= PropIdentityState.NetworkHold;
        return state;
    }
    public PropActionResult MayChange(EntityId player, WorldPosition position, bool removal)
    {
        if (!Gameplay.Available) return PropActionResult.Refused(Core.Texts.TextRef.Of("props.refusals.protection_unavailable"));
        return Gameplay.IsDenied(player, position, removal ? GameplayActions.Build | GameplayActions.Break : GameplayActions.Build, out _)
            ? PropActionResult.Refused(Core.Texts.TextRef.Of("props.refusals.area_protected")) : PropActionResult.Done();
    }
    public EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null) =>
        Build.Available && MayChange(options.Actor, position, false).Ok ? Build.PlaceProp(template.Id, position, rotation, usedItem, ProtectedOptions(options, scale)) : EntityId.None;
    public Task<bool> SuppressRandomLoot(EntityId entity) => PastedChestLoot.Suppress(entity);
    public bool Remove(EntityId entity, BuildOptions options) => Build.Available && Build.Prop(entity) is { } prop &&
        MayChange(options.Actor, prop.Position, true).Ok && Build.RemoveProp(entity, ProtectedOptions(options));
    // keepFilled: s8-1218, Kiln 32.18's BuildOptions.KeepFilledContainers, for TryRemove only (PropWorld.Kiln3218.cs).
    private static BuildOptions ProtectedOptions(BuildOptions options, float? scale = null, bool keepFilled = false) => new()
    {
        Actor = options.Actor, Flags = options.Flags | BuildFlags.RespectZones, Journal = options.Journal,
        LoadTimeout = options.LoadTimeout, Label = options.Label, Transaction = options.Transaction,
#if KILN_3217
        Scale = scale,
#endif
#if KILN_3218
        KeepFilledContainers = keepFilled,
#endif
    };
}
