using System.Globalization;
using System.Numerics;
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

    // The box the game's own build cursor tests for the item that places this object.
    public (Vector3 Min, Vector3 Max)? MeasureTemplate(PropTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        // Shaper's own pieces have no item; their box is their size.
        if (InvisiblePieces.Find(template.Id) is { } piece) return (-piece.Half, piece.Half);
        if (template.ItemId == 0 || !Build.Available || !Build.PlacementAvailable) return null;
        try
        {
            var at = Build.CheckPlacement("0x" + template.ItemId.ToString("x8", CultureInfo.InvariantCulture), default, Quaternion.Identity);
            var min = new Vector3((float)at.BoundsMin.X, (float)at.BoundsMin.Y, (float)at.BoundsMin.Z);
            var max = new Vector3((float)at.BoundsMax.X, (float)at.BoundsMax.Y, (float)at.BoundsMax.Z);
            return (max - min).LengthSquared() > 1e-6f ? (min, max) : null;
        }
        catch (Exception e) when (e is KilnUnavailableException or BuildException or ArgumentException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    // One search for the note about what reaches into a copied area, the copy's own objects, and every step of a preview.
    public PropOverlap OverlapsCollider(WorldPosition min, WorldPosition max) => Meeting(min, max, ground: true);

    public PropOverlap BodiesIn(WorldPosition min, WorldPosition max) => Meeting(min, max, ground: false);

    private PropOverlap Meeting(WorldPosition min, WorldPosition max, bool ground)
    {
        if (!kiln.BuildAvailable || !kiln.FindsBodies)
            return new PropOverlap([], Complete: false, "Collider overlap check is unavailable.");
        try
        {
            return bodies.Meeting(min, max, ground);
        }
        catch (Exception e) when (e is KilnUnavailableException or BuildException)
        {
            return new PropOverlap([], Complete: false, e.Message);
        }
    }
}
