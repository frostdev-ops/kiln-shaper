using System.Globalization;
using KilnShaper.Core.Ops;
using KilnShaper.Selections;

namespace KilnShaper.Ops;

/// <summary>The Wedge's options as a request carries them (HTR and Wulfhram, 12-21).
/// <list type="bullet">
/// <item><c>facing=</c> names the LOW side, in Shaper's and Kiln's world axes: <c>north</c> (<c>n</c>) is +z, <c>south</c>
/// (<c>s</c>) -z, <c>east</c> (<c>e</c>) +x, <c>west</c> (<c>w</c>) -x, the same words as <c>shift</c>, <c>expand</c> and
/// <c>stack</c>. <c>me</c> (or no facing) turns the low side toward the player, so they walk up the ramp from where they
/// stand: the panel sends the side it resolved from the camera; the server falls back to the player's aim, then to where
/// they stand.</item>
/// <item><c>angle=</c> is <c>free</c> (the default: the rear wall is the area's full height) or whole degrees 1–89.</item>
/// </list></summary>
public static class WedgeOptions
{
    /// <summary>The request keys.</summary>
    public const string Facing = "facing", Angle = "angle";

    /// <summary>The facing word for "toward me" and the free angle's word.</summary>
    public const string Me = "me", FreeWord = "free";

    // The four sides in turning order (a quarter turn each, clockwise seen from above with +z north and +x east).
    private static readonly ShaperFace[] turning = [ShaperFace.North, ShaperFace.East, ShaperFace.South, ShaperFace.West];

    /// <summary>The four sides the card offers, in its order.</summary>
    public static IReadOnlyList<ShaperFace> Sides => turning;

    /// <summary>Reads a facing word. True with null for none, <c>me</c> or <c>look</c> (the caller's default); false for
    /// anything that isn't one of the four sides (up and down included).</summary>
    public static bool TryFacing(string? word, out ShaperFace? low)
    {
        low = null;
        if (string.IsNullOrWhiteSpace(word)) return true;
        // No new strings: the aimed ghost reads this every client tick (performance floor).
        var w = word.AsSpan().Trim();
        if (Is(w, Me) || Is(w, "look")) return true;
        low = Is(w, "north") || Is(w, "n") ? ShaperFace.North
            : Is(w, "east") || Is(w, "e") ? ShaperFace.East
            : Is(w, "south") || Is(w, "s") ? ShaperFace.South
            : Is(w, "west") || Is(w, "w") ? ShaperFace.West
            : null;
        return low is not null;
    }

    private static bool Is(ReadOnlySpan<char> word, string name) => word.Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads an angle: none or <c>free</c> is <see cref="WedgeSlope.Free"/>; otherwise whole degrees 1–89 (a
    /// trailing ° is fine). False for anything else.</summary>
    public static bool TryAngle(string? word, out int degrees)
    {
        degrees = WedgeSlope.Free;
        if (string.IsNullOrWhiteSpace(word)) return true;
        var w = word.AsSpan().Trim().TrimEnd('°').Trim();
        if (Is(w, FreeWord)) return true;
        return int.TryParse(w, NumberStyles.Integer, CultureInfo.InvariantCulture, out degrees) &&
            degrees is >= WedgeSlope.MinDegrees and <= WedgeSlope.MaxDegrees;
    }

    /// <summary>The low side for a camera looking along (<paramref name="x"/>, <paramref name="z"/>): the side toward the
    /// viewer, the opposite of where they look, snapped to the nearest of four. Null looking straight up or down.</summary>
    public static ShaperFace? FromLook(double x, double z) => Toward(-x, -z);

    /// <summary>The side of a box toward an offset (<paramref name="dx"/>, <paramref name="dz"/>) from its centre, snapped to the
    /// nearest of four (east/west wins a tie). Null for no horizontal offset.</summary>
    public static ShaperFace? Toward(double dx, double dz)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dz)) return null;
        double ax = Math.Abs(dx), az = Math.Abs(dz);
        if (ax < 1e-6 && az < 1e-6) return null;
        if (ax >= az) return dx > 0 ? ShaperFace.East : ShaperFace.West;
        return dz > 0 ? ShaperFace.North : ShaperFace.South;
    }

    /// <summary><paramref name="low"/> turned by <paramref name="quarters"/> quarter turns (positive: north → east → south →
    /// west).</summary>
    public static ShaperFace Turn(ShaperFace low, int quarters)
    {
        int at = Array.IndexOf(turning, low);
        if (at < 0) throw new ArgumentOutOfRangeException(nameof(low));
        return turning[((at + quarters) % 4 + 4) % 4];
    }

    /// <summary>The run along the slope for a box <paramref name="sizeX"/> × <paramref name="sizeZ"/> with the low side
    /// <paramref name="low"/>.</summary>
    public static int Run(ShaperFace low, int sizeX, int sizeZ) => low is ShaperFace.East or ShaperFace.West ? sizeX : sizeZ;
}

/// <summary>The strip's and card's slope readout ("Slope 27° · rises 0.5 per block"). The text is made only when the run,
/// height or angle changes, never per frame (performance floor).</summary>
internal sealed class WedgeReadout
{
    private int run = -1, height = -1, degrees = -1;
    private string text = "";

    /// <summary>The readout for a slope <paramref name="run"/> cells long and <paramref name="height"/> high at
    /// <paramref name="degrees"/> (<see cref="WedgeSlope.Free"/> or 1–89); "" for an empty size.</summary>
    public string For(int run, int height, int degrees)
    {
        if (run == this.run && height == this.height && degrees == this.degrees) return text;
        this.run = run; this.height = height; this.degrees = degrees;
        return text = Text(run, height, degrees);
    }

    /// <summary>The words, made now.</summary>
    public static string Text(int run, int height, int degrees)
    {
        if (run <= 0 || height <= 0 || !WedgeSlope.Valid(degrees)) return "";
        var (angle, rise) = Numbers(run, height, degrees);
        return ShaperLocale.Get("panel.strip.slope", angle, rise);
    }

    /// <summary>The readout's numbers: whole degrees, and the rise per block with up to two decimals.</summary>
    public static (int Degrees, string Rise) Numbers(int run, int height, int degrees) =>
        ((int)Math.Round(WedgeSlope.Degrees(run, height, degrees), MidpointRounding.AwayFromZero),
         WedgeSlope.Rise(run, height, degrees).ToString("0.##", CultureInfo.InvariantCulture));
}
