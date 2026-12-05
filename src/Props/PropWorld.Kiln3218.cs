#if KILN_3218
// s8-1218 adapter (needs the Kiln 0.2.0-dev.32.18 SDK; KILN_3218, KilnShaper.csproj): a removal that keeps an object holding
// items when the player didn't say confirm (BuildOptions.KeepFilledContainers, Build.TryRemoveProp). Kiln checks the items on
// the tick right before the game removes the object, so nothing can fill it in between.
using Kiln;

namespace KilnShaper.Props;

internal sealed partial class KilnPropWorld
{
    public PropRemoval TryRemove(EntityId entity, BuildOptions options, bool keepFilled)
    {
        if (!Build.Available || Build.Prop(entity) is not { } prop || !MayChange(options.Actor, prop.Position, true).Ok) return PropRemoval.Failed;
        return Build.TryRemoveProp(entity, ProtectedOptions(options, keepFilled: keepFilled)).Refusal switch
        {
            PropRemoveRefusal.None => PropRemoval.Removed,
            PropRemoveRefusal.HoldsItems => PropRemoval.HoldsItems,
            PropRemoveRefusal.ItemsUnreadable => PropRemoval.ItemsUnreadable,
            _ => PropRemoval.Failed,
        };
    }
}
#endif
