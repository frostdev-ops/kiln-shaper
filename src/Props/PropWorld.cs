using System.Numerics;
using Kiln;

namespace KilnShaper.Props;

/// <summary>Known state that is tied to one entity identity, not the template/transform in PlacedProp.</summary>
[Flags]
public enum PropIdentityState { None = 0, LootChest = 1, AltarClass = 2, NetworkHold = 4 }

/// <summary>Prop-only extension seam to M1's world, whose transaction options are passed to every write.</summary>
public interface IPropWorld
{
    PropCatalogue Catalogue { get; }
    PlacedProp? Get(EntityId entity);
    IReadOnlyList<PlacedProp> Query(CellBox box);
    PropActionResult MayChange(EntityId player, WorldPosition position, bool removal);
    bool LootChestsAvailable => true;
    bool NetworkHoldsAvailable => true;
    /// <summary>The game build can place a prop at a size (Kiln's <c>build.prop_scale</c>, Kiln 32.17).</summary>
    bool ScaleAvailable => false;
    PropIdentityState IdentityState(EntityId entity);
    /// <param name="scale">The prop's absolute uniform size; null: the template's own (as every placement before 32.17).</param>
    EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null);
    bool Remove(EntityId entity, BuildOptions options);
}

[ServerOnly]
internal sealed class KilnPropWorld(Func<IReadOnlyList<string>> exclusions) : IPropWorld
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
            var source = PropCatalogue.FromTemplates(templates, () => []);
            return catalogue = new PropCatalogue(source.Search().Select(t => t with { ItemId = icons.GetValueOrDefault(t.Id) }), exclusions);
        }
    }
    public PlacedProp? Get(EntityId entity) => Build.Available ? Build.Prop(entity) : null;
    public IReadOnlyList<PlacedProp> Query(CellBox box) => Build.Available ? Build.Props(box, PropFilter.All) : [];
    public bool LootChestsAvailable => LootChests.Available;
    public bool NetworkHoldsAvailable => NetEntityHolds.Available;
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
        if (!Gameplay.Available) return PropActionResult.Refused("Area protection isn't available right now.");
        return Gameplay.IsDenied(player, position, removal ? GameplayActions.Build | GameplayActions.Break : GameplayActions.Build, out _)
            ? PropActionResult.Refused("This area doesn't allow changing props.") : PropActionResult.Done();
    }
    public EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null) =>
        Build.Available && MayChange(options.Actor, position, false).Ok ? Build.PlaceProp(template.Id, position, rotation, usedItem, ProtectedOptions(options, scale)) : EntityId.None;
    public bool Remove(EntityId entity, BuildOptions options) => Build.Available && Build.Prop(entity) is { } prop &&
        MayChange(options.Actor, prop.Position, true).Ok && Build.RemoveProp(entity, ProtectedOptions(options));
    private static BuildOptions ProtectedOptions(BuildOptions options, float? scale = null) => new()
    {
        Actor = options.Actor, Flags = options.Flags | BuildFlags.RespectZones, Journal = options.Journal,
        LoadTimeout = options.LoadTimeout, Label = options.Label, Transaction = options.Transaction,
#if KILN_3217
        Scale = scale,
#endif
    };
}
