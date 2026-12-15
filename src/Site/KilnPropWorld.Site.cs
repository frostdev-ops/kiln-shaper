using Kiln;
using KilnShaper.Site;

namespace KilnShaper.Props;

/// <summary>Live server <see cref="ISitePropBoundsProvider"/> implementation over Kiln.Build's authored collider APIs.</summary>
internal sealed partial class KilnPropWorld : ISitePropBoundsProvider
{
    public WorldAabb? MeasureCollider(EntityId entity)
    {
        if (!Build.Available || !Capabilities.Is("build.prop_collider_bounds")) return null;
        try
        {
            return Build.PropColliderBounds(entity)?.Collider;
        }
        catch (Exception e) when (e is KilnUnavailableException or BuildException)
        {
            return null;
        }
    }

    public PropOverlap OverlapsCollider(WorldPosition min, WorldPosition max)
    {
        if (!Build.Available || !Capabilities.Is("build.props_overlap_collider"))
            return new PropOverlap([], Complete: false, "Collider overlap check is unavailable.");
        try
        {
            return Build.PropsOverlapping(min, max, PropExtent.Collider, PropFilter.All);
        }
        catch (Exception e) when (e is KilnUnavailableException or BuildException)
        {
            return new PropOverlap([], Complete: false, e.Message);
        }
    }
}
