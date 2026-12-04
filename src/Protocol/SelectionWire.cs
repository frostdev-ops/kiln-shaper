using Kiln;
using KilnShaper.Selections;

namespace KilnShaper.Protocol;

/// <summary>A selection on the wire: its shape, bounds and (for a polygon prism) its outline. Sphere, ellipsoid and
/// cylinder fill their bounds; <see cref="RadiusScale"/> keeps a sphere's exact radius when it is not a whole number of
/// cells (core's <c>Selection.Sphere</c>). A curve (s7-curve) also carries its points and thickness in
/// <see cref="Curve"/>; those bytes follow only for <see cref="SelectionShape.Curve"/>, so every other shape is encoded
/// exactly as before.</summary>
/// <param name="Shape">The geometry.</param>
/// <param name="Bounds">The bounding box in cells.</param>
/// <param name="RadiusScale">A sphere's radius over its whole-cell extent (1 for every other selection).</param>
/// <param name="Polygon">A polygon prism's corners in x/z cells (empty for the other shapes).</param>
/// <param name="Curve">A curve's points and cross-section (null for the other shapes).</param>
public sealed record SelectionWire(SelectionShape Shape, CellBox Bounds, double RadiusScale, IReadOnlyList<(int X, int Z)> Polygon,
    CurveWire? Curve = null)
{
    /// <summary>Writes a selection.</summary>
    public void Encode(NetWriter w)
    {
        w.Byte((byte)Shape);
        WireCells.Write(w, Bounds);
        w.Double(RadiusScale);
        w.VarUInt((ulong)Polygon.Count);
        foreach (var (x, z) in Polygon) w.VarInt(x).VarInt(z);
        if (Shape == SelectionShape.Curve)
            (Curve ?? throw new InvalidOperationException("A curve selection needs its curve.")).Encode(w);
    }

    /// <summary>Reads a selection (at most <see cref="ShaperProtocol.MaxPolygon"/> corners).</summary>
    public static SelectionWire Decode(ref NetReader r)
    {
        byte shape = r.Byte();
        if (shape > (byte)SelectionShape.Curve) throw new InvalidDataException($"selection shape {shape}");
        var bounds = WireCells.ReadBox(ref r);
        double scale = r.Double();
        if (!double.IsFinite(scale) || scale <= 0 || scale > 2) throw new InvalidDataException("selection radius scale");
        ulong n = r.VarUInt();
        if (n > ShaperProtocol.MaxPolygon) throw new InvalidDataException($"{n} polygon corners");
        var poly = new (int, int)[n];
        for (ulong i = 0; i < n; i++) poly[i] = (checked((int)r.VarInt()), checked((int)r.VarInt()));
        var curve = shape == (byte)SelectionShape.Curve ? CurveWire.Decode(ref r) : null;
        return new((SelectionShape)shape, bounds, scale, poly, curve);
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
        Polygon.SequenceEqual(other.Polygon) && Equals(Curve, other.Curve);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Shape, Bounds, RadiusScale, Polygon.Count, Curve);
}

/// <summary>A curve selection's own part of the wire (s7-curve): its cross-section, thickness, loop switch and points
/// (core's <c>Curve</c>; the server rebuilds the curve from it and checks it).</summary>
/// <param name="Section">0 round, 1 flat.</param>
/// <param name="Closed">The path closes into a loop.</param>
/// <param name="Radius">The round radius in cells.</param>
/// <param name="Width">The flat width in cells.</param>
/// <param name="Height">The flat height in cells.</param>
/// <param name="Points">The points: cell and thickness there in percent.</param>
public sealed record CurveWire(byte Section, bool Closed, double Radius, double Width, double Height, IReadOnlyList<(CellPos Cell, int Size)> Points)
{
    /// <summary>Writes the curve.</summary>
    public void Encode(NetWriter w)
    {
        w.Byte(Section).Bool(Closed).Double(Radius).Double(Width).Double(Height);
        w.VarUInt((ulong)Points.Count);
        foreach (var (cell, size) in Points)
        {
            WireCells.Write(w, cell);
            w.VarUInt((ulong)Math.Max(0, size));
        }
    }

    /// <summary>Reads a curve (at most <see cref="ShaperProtocol.MaxCurvePoints"/> points; the server checks the rest when
    /// it rebuilds the curve).</summary>
    public static CurveWire Decode(ref NetReader r)
    {
        byte section = r.Byte();
        bool closed = r.Bool();
        double radius = r.Double(), width = r.Double(), height = r.Double();
        if (!double.IsFinite(radius) || !double.IsFinite(width) || !double.IsFinite(height)) throw new InvalidDataException("curve thickness");
        ulong n = r.VarUInt();
        if (n == 0 || n > ShaperProtocol.MaxCurvePoints) throw new InvalidDataException($"{n} curve points");
        var points = new (CellPos, int)[n];
        for (ulong i = 0; i < n; i++)
        {
            var cell = WireCells.Read(ref r);
            ulong size = r.VarUInt();
            if (size > ushort.MaxValue) throw new InvalidDataException("curve point size");
            points[i] = (cell, (int)size);
        }
        return new(section, closed, radius, width, height, points);
    }

    /// <inheritdoc />
    public bool Equals(CurveWire? other) =>
        other is not null && Section == other.Section && Closed == other.Closed && Radius.Equals(other.Radius) &&
        Width.Equals(other.Width) && Height.Equals(other.Height) && Points.SequenceEqual(other.Points);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Section, Closed, Radius, Width, Height, Points.Count);

    /// <summary>Every field and point, so two different curves never print alike (the clipboard keys a frozen preview by a
    /// selection's text).</summary>
    public override string ToString() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"CurveWire {{ Section = {Section}, Closed = {Closed}, Radius = {Radius:R}, Width = {Width:R}, Height = {Height:R}, Points = [{string.Join("; ", Points.Select(p => $"{p.Cell.X},{p.Cell.Y},{p.Cell.Z}@{p.Size}"))}] }}");
}
