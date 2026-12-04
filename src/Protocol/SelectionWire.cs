using Kiln;
using KilnShaper.Selections;

namespace KilnShaper.Protocol;

/// <summary>A selection on the wire: its shape, bounds and (for a polygon prism) its outline. Sphere, ellipsoid and
/// cylinder fill their bounds; <see cref="RadiusScale"/> keeps a sphere's exact radius when it is not a whole number of
/// cells (core's <c>Selection.Sphere</c>).</summary>
/// <param name="Shape">The geometry.</param>
/// <param name="Bounds">The bounding box in cells.</param>
/// <param name="RadiusScale">A sphere's radius over its whole-cell extent (1 for every other selection).</param>
/// <param name="Polygon">A polygon prism's corners in x/z cells (empty for the other shapes).</param>
public sealed record SelectionWire(SelectionShape Shape, CellBox Bounds, double RadiusScale, IReadOnlyList<(int X, int Z)> Polygon)
{
    /// <summary>Writes a selection.</summary>
    public void Encode(NetWriter w)
    {
        w.Byte((byte)Shape);
        WireCells.Write(w, Bounds);
        w.Double(RadiusScale);
        w.VarUInt((ulong)Polygon.Count);
        foreach (var (x, z) in Polygon) w.VarInt(x).VarInt(z);
    }

    /// <summary>Reads a selection (at most <see cref="ShaperProtocol.MaxPolygon"/> corners).</summary>
    public static SelectionWire Decode(ref NetReader r)
    {
        byte shape = r.Byte();
        if (shape > (byte)SelectionShape.PolygonPrism) throw new InvalidDataException($"selection shape {shape}");
        var bounds = WireCells.ReadBox(ref r);
        double scale = r.Double();
        if (!double.IsFinite(scale) || scale <= 0 || scale > 2) throw new InvalidDataException("selection radius scale");
        ulong n = r.VarUInt();
        if (n > ShaperProtocol.MaxPolygon) throw new InvalidDataException($"{n} polygon corners");
        var poly = new (int, int)[n];
        for (ulong i = 0; i < n; i++) poly[i] = (checked((int)r.VarInt()), checked((int)r.VarInt()));
        return new((SelectionShape)shape, bounds, scale, poly);
    }

    /// <summary>Writes a selection or nothing.</summary>
    public static void EncodeOptional(NetWriter w, SelectionWire? s)
    {
        w.Bool(s is not null);
        s?.Encode(w);
    }

    /// <summary>Reads a selection or nothing.</summary>
    public static SelectionWire? DecodeOptional(ref NetReader r) => r.Bool() ? Decode(ref r) : null;

    /// <inheritdoc />
    public bool Equals(SelectionWire? other) =>
        other is not null && Shape == other.Shape && Bounds == other.Bounds && RadiusScale.Equals(other.RadiusScale) &&
        Polygon.SequenceEqual(other.Polygon);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Shape, Bounds, RadiusScale, Polygon.Count);
}
