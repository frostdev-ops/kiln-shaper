using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>Which object the crosshair is on. The ring round the aimed object and "Select aimed prop" ask the same question here.</summary>
internal static class PropAim
{
    /// <summary>The request's key: the crosshair is on an object, not on the ground or a wall. The bodies of the objects count then.</summary>
    public const string OnObject = "object";

    /// <summary>How far from the crosshair's hit an object's own point may be where nothing is known of its body.</summary>
    public const double NearMetres = 2;

    /// <summary>How far off the own point of an object may be whose body the crosshair is on. A few kinds reach farther still.</summary>
    public const double FarMetres = 32;

    /// <summary>How near the crosshair's hit the own point of a thing without a solid body may be (a flower, a loose pickup): the crosshair
    /// goes through it and meets what it stands on.</summary>
    public const double LooseMetres = .3;

    /// <summary>The request of "Select aimed prop" for a point under the crosshair.</summary>
    public static ShaperArgs Ask(WorldPosition point, bool onObject)
    {
        var args = new ShaperArgs().Set("aim", true).Set("x", point.X).Set("y", point.Y).Set("z", point.Z);
        return onObject ? args.Set(OnObject, true) : args;
    }

    /// <summary>The object at <paramref name="hit"/>: the one whose body the crosshair is on, else the one whose own point is nearest and
    /// near. Null when there is none. It may be one that can't be selected or picked up (an altar): what stands beside it isn't meant.</summary>
    /// <param name="onObject">The crosshair is on an object (<see cref="OnObject"/>). On the ground nothing far off is looked for: that
    /// costs a second look at the server's objects.</param>
    public static PlacedProp? At(IShaperWorld world, IPropWorld props, WorldPosition hit, bool onObject)
    {
        var near = Around(NearMetres);
        if (onObject && (Touched(near) ?? Touched(Around(FarMetres))) is { } touched) return touched;
        return near.Where(p => Away(p) <= NearMetres * NearMetres * 3).MinBy(Away);

        PlacedProp[] Around(double metres)
        {
            var a = world.CellOf(new(hit.X - metres, hit.Y - metres, hit.Z - metres));
            var b = world.CellOf(new(hit.X + metres, hit.Y + metres, hit.Z + metres));
            return [.. props.Query(new(a.X, a.Y, a.Z, b.X - a.X + 1, b.Y - a.Y + 1, b.Z - a.Z + 1)).Where(p => PropHands.Visible(props, p))];
        }

        double Away(PlacedProp p) => SelectPropsOperation.DistanceSquared(p.Position, hit);

        // The game turns a waterwheel on the player's side only, so its rim is up to 0.3 m off here. That counts for more far out on a large body.
        PlacedProp? Touched(PlacedProp[] objects) => objects.Select(p => (Prop: p, Off: Off(p)))
            .Where(o => o.Off <= Math.Min(.04 + .026 * Math.Sqrt(Away(o.Prop)), .5)).OrderBy(o => o.Off).ThenBy(o => Away(o.Prop)).Select(o => o.Prop).FirstOrDefault();

        double Off(PlacedProp p) => props.BodyOf(p.Template) is { } body ? body.Off(p, hit)
            : Away(p) <= LooseMetres * LooseMetres && props.Catalogue.ResolveObject(p.Template) is not null ? 0 : double.PositiveInfinity;
    }
}
