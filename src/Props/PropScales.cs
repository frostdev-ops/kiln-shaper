using System.Numerics;

namespace KilnShaper.Props;

/// <summary>A prop's size when Shaper places it again (Kiln 32.17's <c>BuildOptions.Scale</c>): the size it read back from
/// <c>PlacedProp.Scale</c>, so a moved, turned, copied, pasted or loaded prop keeps it. Kiln places one uniform size, so an
/// uneven stretch is refused, and a game build without <c>build.prop_scale</c> refuses a scaled prop rather than placing it
/// at normal size. Size 1 goes to Kiln as none (the template's own), so unscaled props place exactly as before.</summary>
internal static class PropScales
{
    private const float Tolerance = 1e-4f;

    /// <summary>prop-hands: the sizes a placement may ask for (Place more sends the size it read from an object): anything
    /// outside is refused as not a real size.</summary>
    public const float Smallest = .01f, Largest = 100;

    /// <summary>prop-hands: a placement's requested size, or why it isn't one (null: fine).</summary>
    public static string? Requested(double size, bool available)
    {
        if (!double.IsFinite(size) || size < Smallest || size > Largest)
            return string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"Choose a size from {Smallest:0.##} to {Largest:0} times the usual size.");
        return !IsNormal((float)size) && !available ? "This server can't place objects at a different size." : null;
    }

    /// <summary>The prop's one size, or null when it is stretched unevenly (or not a usable number).</summary>
    public static float? Uniform(Vector3 scale)
    {
        if (!float.IsFinite(scale.X) || !float.IsFinite(scale.Y) || !float.IsFinite(scale.Z) || !(scale.X > 0) || !(scale.Y > 0) || !(scale.Z > 0))
            return null;
        float most = Math.Max(scale.X, Math.Max(scale.Y, scale.Z)), least = Math.Min(scale.X, Math.Min(scale.Y, scale.Z));
        return most - least <= Tolerance * most ? scale.X : null;
    }

    /// <summary>Size 1, give or take the game's rounding.</summary>
    public static bool IsNormal(float size) => Math.Abs(size - 1) <= Tolerance;

    /// <summary>Size 1, give or take the game's rounding, on every axis.</summary>
    public static bool IsNormal(Vector3 scale) => Uniform(scale) is { } size && IsNormal(size);

    /// <summary>What Kiln is asked for: null for size 1 (the template's own), else the size.</summary>
    public static float? ToPlace(float size) => IsNormal(size) ? null : size;

    /// <summary>The size a placed prop keeps when Shaper places it again; refuses (in the words the caller gives) a prop it
    /// can't place at its size.</summary>
    public static float Keep(Vector3 scale, bool available, string uneven, string unavailable)
    {
        if (Uniform(scale) is not { } size) throw new ArgumentException(uneven);
        if (IsNormal(size)) return 1;
        if (!available) throw new ArgumentException(unavailable);
        return size;
    }

    /// <summary>Whether undo may put this removed (or moved) object back at another size: Kiln's undo only puts back a size
    /// Kiln set, and Shaper can't tell which sizes those are, so any size but the usual one may come back as the usual one
    /// until Kiln's fix lands (KILN-ASKS (a)).</summary>
    public static bool UndoMayLoseSize(Vector3 scale) => !IsNormal(scale);
}
