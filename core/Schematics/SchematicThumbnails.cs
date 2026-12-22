using System.Buffers.Binary;
using System.IO.Compression;
using KilnShaper.Core.Ops;

namespace KilnShaper.Core.Schematics;

public readonly record struct ThumbnailColor(byte R, byte G, byte B);
/// <summary>Prop marker position in cell units, relative to the volume's low corner (divide Kiln offsets by CellSize).</summary>
public readonly record struct ThumbnailProp(double X, double Y, double Z);
public sealed record ThumbnailResult(byte[] Png, int DownsampleStep, int SampledCells);

/// <summary>Deterministic CPU-only isometric thumbnails. No game, graphics library or external encoder required.</summary>
public static class SchematicThumbnails
{
    /// <summary>Render material|fill&lt;&lt;8 cells, x fastest, to a transparent 128 or 256 pixel PNG. Occupancy-preserving
    /// reduction scans at most 4 M cells and rasterizes at most 48³ / 96³ coarse cells. Props are gold diamond markers, thinned
    /// evenly above <see cref="MaxMarkers"/>.</summary>
    public static ThumbnailResult Render(SchematicSize volume, ReadOnlySpan<ushort> cells,
        IReadOnlyDictionary<byte, ThumbnailColor> colors, IReadOnlyList<ThumbnailProp>? props = null, int size = 128)
        => RenderCore(volume, cells, colors, props, size);

    /// <summary>The most markers one picture draws: more than it has room for.</summary>
    public const int MaxMarkers = 50_000;

    private static ThumbnailResult RenderCore(SchematicSize volume, ReadOnlySpan<ushort> cells,
        IReadOnlyDictionary<byte, ThumbnailColor> colors, IReadOnlyList<ThumbnailProp>? props, int pixels)
    {
        volume.Validate();
        ArgumentNullException.ThrowIfNull(colors);
        if (cells.Length != volume.Count) throw new ArgumentException("Cell count does not match dimensions.");
        if (pixels is not (128 or 256)) throw new ArgumentException("Thumbnail size must be 128 or 256.");
        if (props is not null && props.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)
            || Math.Abs(p.X) > 1e9 || Math.Abs(p.Y) > 1e9 || Math.Abs(p.Z) > 1e9))
            throw new ArgumentException("Prop markers need finite cell positions within a billion cells of the origin.");
        int limit = pixels == 128 ? 48 : 96;
        int step = (Math.Max(volume.X, Math.Max(volume.Y, volume.Z)) + limit - 1) / limit;
        int sx = (volume.X + step - 1) / step, sy = (volume.Y + step - 1) / step, sz = (volume.Z + step - 1) / step;
        var reduced = new ushort[sx * sy * sz];
        int source = 0, passed = 0;
        for (int z = 0; z < volume.Z; z++)
            for (int y = 0; y < volume.Y; y++, ComputeCancel.Row(ref passed, volume.X))
                for (int x = 0; x < volume.X; x++, source++)
                {
                    ushort cell = cells[source];
                    if ((cell >> 8) == 0) continue;
                    int at = ((z / step) * sy + y / step) * sx + x / step;
                    if ((cell >> 8) > (reduced[at] >> 8)) reduced[at] = cell;
                }
        var rgba = new byte[pixels * pixels * 4];
        // Project the real extents, not an expanded coarse cube (important for thin and non-cubic volumes).
        Point Project(double x, double y, double z) => new(x - z, (x + z) * .5 - y);
        double minX = double.PositiveInfinity, minY = minX, maxX = double.NegativeInfinity, maxY = maxX;
        void Include(Point p) { minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X); minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y); }
        for (int z = 0; z <= 1; z++)
            for (int y = 0; y <= 1; y++)
                for (int x = 0; x <= 1; x++) Include(Project(x * volume.X, y * volume.Y, z * volume.Z));
        if (props is not null) foreach (var prop in props) Include(Project(prop.X, prop.Y, prop.Z));
        double scale = (pixels - 16.0) / Math.Max(maxX - minX, maxY - minY);
        double left = (pixels - (maxX - minX) * scale) / 2, top = (pixels - (maxY - minY) * scale) / 2;
        Point Screen(double x, double y, double z)
        {
            Point p = Project(x, y, z);
            // Snap to 1/16-pixel coordinates for stable raster edges.
            return new(Math.Round((left + (p.X - minX) * scale) * 16) / 16,
                Math.Round((top + (p.Y - minY) * scale) * 16) / 16);
        }
        bool Solid(int x, int y, int z) => x < sx && y < sy && z < sz && (reduced[(z * sy + y) * sx + x] >> 8) != 0;
        // Orthographic depth increases along +x,+y,+z. Visit far cells first, with deterministic tie ordering.
        for (int depth = 0; depth <= sx + sy + sz - 3; depth++)
            for (int z = Math.Max(0, depth - sx - sy + 2); z < sz && z <= depth; z++)
                for (int y = Math.Max(0, depth - z - sx + 1); y < sy && y <= depth - z; y++)
                {
                    ComputeCancel.Row(ref passed, 1);
                    int x = depth - z - y;
                    ushort cell = reduced[(z * sy + y) * sx + x];
                    if ((cell >> 8) == 0) continue;
                    var color = colors.TryGetValue((byte)cell, out var known) ? known : new ThumbnailColor(170, 174, 184);
                    double x0 = x * step, y0 = y * step, z0 = z * step;
                    double x1 = Math.Min(x0 + step, volume.X), y1 = Math.Min(y0 + step, volume.Y), z1 = Math.Min(z0 + step, volume.Z);
                    if (!Solid(x + 1, y, z)) Quad(Screen(x1, y0, z0), Screen(x1, y0, z1), Screen(x1, y1, z1), Screen(x1, y1, z0), Shade(color, 195));
                    if (!Solid(x, y, z + 1)) Quad(Screen(x0, y0, z1), Screen(x1, y0, z1), Screen(x1, y1, z1), Screen(x0, y1, z1), Shade(color, 150));
                    if (!Solid(x, y + 1, z)) Quad(Screen(x0, y1, z0), Screen(x1, y1, z0), Screen(x1, y1, z1), Screen(x0, y1, z1), color);
                }
        int every = Math.Max(1, (int)(((props?.Count ?? 0) + MaxMarkers - 1L) / MaxMarkers));
        for (int i = 0; i < (props?.Count ?? 0); i += every)
        {
            Point p = Screen(props![i].X, props[i].Y, props[i].Z);
            Quad(new(p.X, p.Y - 3), new(p.X + 3, p.Y), new(p.X, p.Y + 3), new(p.X - 3, p.Y), new(255, 203, 85));
        }
        return new(PngEncoder.Encode(rgba, pixels), step, reduced.Length);

        void Quad(Point a, Point b, Point c, Point d, ThumbnailColor color) { Triangle(a, b, c, color); Triangle(a, c, d, color); }
        void Triangle(Point a, Point b, Point c, ThumbnailColor color)
        {
            double area = Edge(a, b, c);
            if (area == 0) return;
            if (area < 0) (b, c) = (c, b);
            int lowX = Math.Max(0, (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X))));
            int highX = Math.Min(pixels - 1, (int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
            int lowY = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
            int highY = Math.Min(pixels - 1, (int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
            for (int y = lowY; y <= highY; y++, ComputeCancel.Row(ref passed, highX - lowX + 1))
                for (int x = lowX; x <= highX; x++)
                {
                    var p = new Point(x + .5, y + .5);
                    if (Edge(a, b, p) < 0 || Edge(b, c, p) < 0 || Edge(c, a, p) < 0) continue;
                    int at = (y * pixels + x) * 4;
                    rgba[at] = color.R; rgba[at + 1] = color.G; rgba[at + 2] = color.B; rgba[at + 3] = 255;
                }
        }
    }

    private readonly record struct Point(double X, double Y);
    private static double Edge(Point a, Point b, Point p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
    private static ThumbnailColor Shade(ThumbnailColor c, int scale) => new((byte)(c.R * scale / 255), (byte)(c.G * scale / 255), (byte)(c.B * scale / 255));
}

internal static class PngEncoder
{
    internal static byte[] Encode(byte[] rgba, int size)
    {
        using var output = new MemoryStream();
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        Span<byte> header = stackalloc byte[13]; header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, size); BinaryPrimitives.WriteInt32BigEndian(header[4..], size);
        header[8] = 8; header[9] = 6; // RGBA8, non-interlaced, adaptive filtering off
        Chunk(output, "IHDR"u8, header);
        using var packed = new MemoryStream();
        // No timestamps or ancillary chunks; fixed scanline filtering and compression settings.
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, true))
            for (int y = 0; y < size; y++) { zlib.WriteByte(0); zlib.Write(rgba.AsSpan(y * size * 4, size * 4)); }
        Chunk(output, "IDAT"u8, packed.ToArray()); Chunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void Chunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> bytes)
    {
        Span<byte> value = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(value, bytes.Length); output.Write(value); output.Write(type); output.Write(bytes);
        uint crc = uint.MaxValue;
        foreach (byte b in type) crc = Add(crc, b);
        foreach (byte b in bytes) crc = Add(crc, b);
        BinaryPrimitives.WriteUInt32BigEndian(value, ~crc); output.Write(value);
    }
    private static uint Add(uint crc, byte b)
    {
        crc ^= b;
        for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
        return crc;
    }
}
