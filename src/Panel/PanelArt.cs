using System.Buffers.Binary;
using System.IO.Compression;
using Kiln;
using KilnShaper.Core.Schematics;

namespace KilnShaper.Panel;

/// <summary>Shaper's own panel art, made in code (no game files): line icons as white or ink masks, and the Fill and
/// replace pictures as little voxel blocks drawn by the same renderer as blueprint thumbnails.</summary>
public static class PanelArt
{
    private const float Box = 24, Stroke = 1.9f;
    private static readonly Dictionary<string, float[][]> glyphs = Build();

    /// <summary>The ring's slate reading surface, with the same opacity rule as Shaper's windows.</summary>
    internal static Color Surface(float alpha) => new(47, 50, 69, (byte)MathF.Ceiling(Math.Clamp(alpha, .85f, 1) * 255));

    public static IReadOnlyCollection<string> GlyphIds => glyphs.Keys;
    public static bool HasGlyph(string id) => glyphs.ContainsKey(id);

    /// <summary>A line icon (24-unit drawing) as a <paramref name="size"/>-pixel PNG in one colour, antialiased.</summary>
    public static byte[] Glyph(string id, byte r, byte g, byte b, int size = 48)
    {
        if (id == SwatchGlyph) return Swatch(r, g, b, size);
        if (!glyphs.TryGetValue(id, out var lines)) lines = glyphs["more"];
        var rgba = new byte[size * size * 4];
        float unit = Box / size, half = Stroke / 2;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float px = (x + .5f) * unit, py = (y + .5f) * unit, best = float.MaxValue;
                foreach (var line in lines)
                    for (int i = 0; i + 3 < line.Length; i += 2)
                        best = MathF.Min(best, Distance(px, py, line[i], line[i + 1], line[i + 2], line[i + 3]));
                float a = Math.Clamp((half - best) / unit + .5f, 0, 1);
                if (a <= 0) continue;
                int o = (y * size + x) * 4;
                rgba[o] = r; rgba[o + 1] = g; rgba[o + 2] = b; rgba[o + 3] = (byte)(a * 255);
            }
        return Png(rgba, size, size);
    }

    /// <summary><see cref="Glyph"/>'s id for a filled square, not a line icon.</summary>
    internal const string SwatchGlyph = "swatch";

    // A square of one colour with rounded corners.
    private static byte[] Swatch(byte r, byte g, byte b, int size)
    {
        var rgba = new byte[size * size * 4];
        float corner = size / 8f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = MathF.Max(0, MathF.Max(corner - x - .5f, x + .5f - size + corner));
                float dy = MathF.Max(0, MathF.Max(corner - y - .5f, y + .5f - size + corner));
                float a = Math.Clamp(corner - MathF.Sqrt(dx * dx + dy * dy) + .5f, 0, 1);
                int o = (y * size + x) * 4;
                rgba[o] = r; rgba[o + 1] = g; rgba[o + 2] = b; rgba[o + 3] = (byte)(a * 255);
            }
        return Png(rgba, size, size);
    }

    private static float Distance(float px, float py, float x0, float y0, float x1, float y1)
    {
        float dx = x1 - x0, dy = y1 - y0, len = dx * dx + dy * dy;
        float t = len <= 0 ? 0 : Math.Clamp(((px - x0) * dx + (py - y0) * dy) / len, 0, 1);
        float ex = x0 + t * dx - px, ey = y0 + t * dy - py;
        return MathF.Sqrt(ex * ex + ey * ey);
    }

    /// <summary>The voxel picture of a fill-and-replace operation (Fill: a solid block, Walls: four walls, ...).</summary>
    public static byte[] OpPicture(string op)
    {
        const int n = 9;
        var cells = new ushort[n * n * n];
        for (int z = 0; z < n; z++) for (int y = 0; y < 6; y++) for (int x = 0; x < n; x++)
        {
            bool edge = x == 0 || x == n - 1 || z == 0 || z == n - 1, top = y == 5, bottom = y == 0;
            int edges = (x == 0 || x == n - 1 ? 1 : 0) + (z == 0 || z == n - 1 ? 1 : 0) + (top || bottom ? 1 : 0);
            byte m = op switch
            {
                "set" => 1,
                "replace" => (byte)(top ? 2 : 1),
                "walls" => (byte)(edge ? 1 : 0),
                "floor" => (byte)(bottom ? 1 : 0),
                "ceiling" => (byte)(top ? 1 : 0),
                "outline" => (byte)(edges >= 2 ? 1 : 0),
                "hollow" => (byte)(edge || top || bottom ? (x == n / 2 && top ? 0 : 1) : 0),
                "overlay" => (byte)(top ? 2 : 1),
                "tapestry" => (byte)(edge || top ? 2 : 1),
                // The corners of a box with nothing in it, in the red the previews use for ground that goes away: seen on the
                // ring's dark slate and on the cream of the tile pointed at.
                "excavate" => (byte)(edges >= 2 && (x is < 3 or >= n - 3) && (z is < 3 or >= n - 3) && y is < 2 or >= 4 ? 3 : 0),
                _ => 1,
            };
            if (m != 0) cells[(z * n + y) * n + x] = (ushort)(0xff00 | m);
        }
        var colours = new Dictionary<byte, ThumbnailColor> { [1] = new(178, 184, 176), [2] = new(150, 104, 66), [3] = new(206, 104, 72) };
        return SchematicThumbnails.Render(new(n, n, n), cells, colours).Png;
    }

    /// <summary>An 8-bit RGBA PNG (no filtering, zlib).</summary>
    public static byte[] Png(byte[] rgba, int width, int height)
    {
        if (rgba.Length != width * height * 4) throw new ArgumentException("Pixel count does not match the size.");
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
            for (int y = 0; y < height; y++) { z.WriteByte(0); z.Write(rgba, y * width * 4, width * 4); }
        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width); BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8; header[9] = 6;
        Chunk(png, "IHDR", header); Chunk(png, "IDAT", raw.ToArray()); Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(b, data.Length); s.Write(b);
        Span<byte> name = [(byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3]];
        s.Write(name); s.Write(data);
        uint crc = Crc(Crc(0xffffffff, name), data) ^ 0xffffffff;
        BinaryPrimitives.WriteUInt32BigEndian(b, crc); s.Write(b);
    }

    private static readonly uint[] crcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xedb88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();
    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var x in data) crc = crcTable[(crc ^ x) & 0xff] ^ (crc >> 8);
        return crc;
    }

    // ---- the icons: polylines in a 24-unit box ----

    private static float[] P(params float[] xy) => xy;
    private static float[] Circle(float cx, float cy, float r, float from = 0, float to = 360, int steps = 28)
    {
        int n = Math.Max(4, (int)(steps * Math.Abs(to - from) / 360));
        var pts = new float[(n + 1) * 2];
        for (int i = 0; i <= n; i++)
        {
            double a = (from + (to - from) * i / n) * Math.PI / 180;
            pts[2 * i] = cx + r * (float)Math.Cos(a); pts[2 * i + 1] = cy + r * (float)Math.Sin(a);
        }
        return pts;
    }
    private static float[] Rect(float x0, float y0, float x1, float y1) => P(x0, y0, x1, y0, x1, y1, x0, y1, x0, y0);
    private static float[] Dot(float x, float y) => P(x - .2f, y, x + .2f, y);

    private static Dictionary<string, float[][]> Build()
    {
        float[][] cube = [P(12, 3, 20, 7.5f, 20, 16.5f, 12, 21, 4, 16.5f, 4, 7.5f, 12, 3), P(4, 7.5f, 12, 12, 20, 7.5f), P(12, 12, 12, 21)];
        float[][] raise = [P(3, 20, 8, 16, 12, 14.5f, 16, 16, 21, 20), P(12, 11, 12, 3), P(8.5f, 6.5f, 12, 3, 15.5f, 6.5f)];
        float[][] dig = [P(3, 13, 7, 18, 17, 18, 21, 13), P(12, 3, 12, 13), P(8.5f, 9.5f, 12, 13, 15.5f, 9.5f)];
        float[][] smooth = [P(3, 11, 6, 9, 9, 11, 12, 13, 15, 11, 18, 9, 21, 11), P(3, 17, 21, 17)];
        float[][] level = [P(3, 18, 21, 18), P(6, 13, 18, 13), P(12, 3, 12, 9), P(9.5f, 6.5f, 12, 9, 14.5f, 6.5f)];
        float[][] paint = [P(5, 19, 6, 15, 16, 5, 19, 8, 9, 18, 5, 19), P(14, 7, 17, 10)];
        float[][] swap = [P(4, 8, 19, 8), P(16, 5, 19, 8, 16, 11), P(20, 16, 5, 16), P(8, 13, 5, 16, 8, 19)];
        float[][] undo = [P(8, 4, 4, 8, 8, 12), P(4, 8, 14, 8), Circle(14, 14, 6, -90, 90), P(14, 20, 7, 20)];
        float[][] redo = [P(16, 4, 20, 8, 16, 12), P(20, 8, 10, 8), Circle(10, 14, 6, 270, 90), P(10, 20, 17, 20)];
        return new()
        {
            ["fill"] = cube,
            ["shapes"] = [Circle(8.5f, 15.5f, 5), P(15, 3, 22, 15, 9, 15, 15, 3)],
            ["ground"] = raise,
            ["props"] = [P(9, 4, 15, 4), P(10, 4, 10, 8, 6, 13, 7, 19, 10, 21, 14, 21, 17, 19, 18, 13, 14, 8, 14, 4), P(18, 11, 21, 12, 20, 16, 17, 17)],
            ["blueprints"] = [Rect(3, 3, 10, 10), Rect(14, 3, 21, 10), Rect(3, 14, 10, 21), Circle(16.5f, 16.5f, 3.5f), P(19, 19, 22, 22)],
            ["copy"] = [Rect(8, 8, 20, 20), P(4, 16, 4, 4, 16, 4)],
            ["area"] = [P(4, 20, 15, 9), P(17, 2, 17, 5), P(17, 9, 17, 12), P(12, 7, 15, 7), P(19, 7, 22, 7), P(13.5f, 3.5f, 15, 5), P(19, 9, 20.5f, 10.5f), P(20.5f, 3.5f, 19, 5)],
            ["history"] = undo,
            ["chests"] = [Rect(3, 10, 21, 20), P(3, 10, 5, 5, 19, 5, 21, 10), Rect(10.5f, 12, 13.5f, 16)],
            ["zones"] = [P(12, 3, 20, 6, 19, 14, 12, 21, 5, 14, 4, 6, 12, 3)],
            ["tuning"] = [P(4, 5, 20, 5), P(12, 5, 12, 21), P(4, 5, 4, 9), P(20, 5, 20, 9), P(9, 21, 15, 21)],
            ["settings"] = [Circle(12, 12, 3.5f), Circle(12, 12, 7), P(12, 2, 12, 5), P(12, 19, 12, 22), P(2, 12, 5, 12), P(19, 12, 22, 12),
                P(5, 5, 7, 7), P(17, 17, 19, 19), P(19, 5, 17, 7), P(5, 19, 7, 17)],
            ["more"] = [Dot(6, 12), Dot(12, 12), Dot(18, 12)],
            // s4-water: a drop (the Water tile), and waves with an arrow down (Drain)
            ["air"] = [P(4, 8, 4, 4, 8, 4), P(16, 4, 20, 4, 20, 8), P(20, 16, 20, 20, 16, 20), P(8, 20, 4, 20, 4, 16), P(7, 10, 16, 10), P(9, 14, 18, 14)],
            ["water"] = [P(12, 3, 16.76f, 11.75f), Circle(12, 14.5f, 5.5f, -30, 210), P(7.24f, 11.75f, 12, 3), Circle(12, 14.5f, 3, 100, 160)],
            ["op.drain"] = [P(3, 6, 6, 4, 9, 6, 12, 8, 15, 6, 18, 4, 21, 6), P(12, 11, 12, 21), P(8.5f, 17.5f, 12, 21, 15.5f, 17.5f)],
            // The Props jar, crossed out like Clear cube.
            ["op.objects"] = [P(6, 3, 13, 3), P(7, 3, 7, 7, 3.5f, 11.5f, 4.5f, 17, 7, 19, 10, 19), P(12, 3, 12, 7, 14.5f, 10), P(13, 13, 21, 21), P(21, 13, 13, 21)],
            ["op.path"] = [P(4, 20, 7, 13, 10, 9, 13, 4), P(11, 20, 14, 14, 17, 10, 20, 4), P(9, 17, 10.5f, 14), P(12.5f, 11, 14, 8), P(15.5f, 6, 16.5f, 4)],
            ["op.clearcube"] = [P(12, 3, 20, 7.5f, 20, 16.5f, 12, 21, 4, 16.5f, 4, 7.5f, 12, 3), P(8.5f, 9, 15.5f, 16), P(15.5f, 9, 8.5f, 16)],
            ["brush.add"] = raise, ["brush.dig"] = dig, ["brush.smooth"] = smooth, ["brush.flatten"] = level,
            ["brush.paint"] = paint, ["brush.replace"] = swap,
            ["op.copy"] = [Rect(8, 8, 20, 20), P(4, 16, 4, 4, 16, 4)],
            ["op.cut"] = [Circle(7, 18, 3), Circle(17, 18, 3), P(9, 15.5f, 17, 3), P(15, 15.5f, 7, 3)],
            ["op.paste"] = [Rect(5, 5, 19, 21), Rect(9, 3, 15, 7), P(8, 12, 16, 12), P(8, 16, 14, 16)],
            ["op.stack"] = [Rect(3, 14, 11, 21), Rect(13, 14, 21, 21), Rect(8, 5, 16, 12)],
            ["op.move"] = [P(12, 3, 12, 21), P(3, 12, 21, 12), P(9, 6, 12, 3, 15, 6), P(9, 18, 12, 21, 15, 18), P(6, 9, 3, 12, 6, 15), P(18, 9, 21, 12, 18, 15)],
            ["op.undo"] = undo, ["op.redo"] = redo,
            ["op.turn"] = [Circle(12, 12, 7, -60, 240), P(15.5f, 2.5f, 15.5f, 6.5f, 19.5f, 6.5f)],
            ["op.mirror"] = [P(12, 2, 12, 22), P(9, 6, 3, 12, 9, 18, 9, 6), P(15, 6, 21, 12, 15, 18, 15, 6)],
            ["op.flip"] = [P(2, 12, 22, 12), P(6, 9, 12, 3, 18, 9, 6, 9), P(6, 15, 12, 21, 18, 15, 6, 15)],
            ["op.updown"] = [P(12, 3, 12, 21), P(8, 7, 12, 3, 16, 7), P(8, 17, 12, 21, 16, 17)],
            ["sel.cuboid"] = cube,
            ["sel.sphere"] = [Circle(12, 12, 8), Circle(12, 12, 8, 0, 180).Select((v, i) => i % 2 == 1 ? 12 + (v - 12) * .35f : v).ToArray()],
            ["sel.ellipsoid"] = [Circle(12, 12, 9).Select((v, i) => i % 2 == 1 ? 12 + (v - 12) * .62f : v).ToArray()],
            ["sel.cylinder"] = [Circle(12, 6, 7).Select((v, i) => i % 2 == 1 ? 6 + (v - 6) * .35f : v).ToArray(), P(5, 6, 5, 18), P(19, 6, 19, 18),
                Circle(12, 18, 7, 0, 180).Select((v, i) => i % 2 == 1 ? 18 + (v - 18) * .35f : v).ToArray()],
            ["sel.polygon"] = [P(4, 8, 11, 3, 20, 7, 18, 17, 9, 21, 4, 15, 4, 8)],
            // s7-curve: a smooth S through three points.
            ["sel.curve"] = [P(3, 19, 4.5f, 15, 7, 12, 10, 11, 12, 12, 14, 13, 17, 12, 19.5f, 9, 21, 5), Circle(3, 19, 1.6f), Circle(12, 12, 1.6f),
                Circle(21, 5, 1.6f)],
            // The Arch's switch: a wall with its opening cut through, or filled in.
            ["arch.open"] = [P(8, 20, 3, 20, 3, 4, 21, 4, 21, 20, 16, 20), P(8, 20, 8, 13), Circle(12, 13, 4, 180, 360), P(16, 13, 16, 20)],
            ["arch.closed"] = [P(3, 20, 3, 4, 21, 4, 21, 20, 3, 20), P(8, 20, 8, 13), Circle(12, 13, 4, 180, 360), P(16, 13, 16, 20),
                P(8, 16, 12, 12), P(10, 20, 16, 14)],
            // 1.13.0: an invisible wall and floor, a thin frame that stands and one that lies.
            ["piece.wall"] = [P(5, 8, 16, 3, 16, 16, 5, 21, 5, 8), P(16, 3, 19, 4.5f, 19, 17.5f, 8, 22.5f, 5, 21)],
            ["piece.floor"] = [P(2, 12, 12, 7, 22, 12, 12, 17, 2, 12), P(2, 12, 2, 15, 12, 20, 22, 15, 22, 12)],
            ["wand"] = [P(4, 20, 15, 9), P(17, 2, 17, 5), P(17, 9, 17, 12), P(12, 7, 15, 7), P(19, 7, 22, 7)],
            ["box"] = cube,
            ["close"] = [P(6, 6, 18, 18), P(18, 6, 6, 18)],
            ["arrow"] = [P(3, 12, 20, 12), P(14, 6, 20, 12, 14, 18)],
            // The ring's Back tile (an open group's way back to the section's groups).
            ["back"] = [P(21, 12, 4, 12), P(10, 6, 4, 12, 10, 18)],
            ["search"] = [Circle(10, 10, 6), P(14.5f, 14.5f, 21, 21)],
            // The Wedge's low side: toward the player (a head and shoulders), or an arrow to that side on a map (north up).
            ["wedge.me"] = [Circle(12, 7.5f, 4), P(4, 21, 4, 18, 7, 14.5f, 17, 14.5f, 20, 18, 20, 21)],
            ["wedge.north"] = [P(12, 21, 12, 4), P(6, 10, 12, 4, 18, 10)],
            ["wedge.east"] = [P(3, 12, 20, 12), P(14, 6, 20, 12, 14, 18)],
            ["wedge.south"] = [P(12, 3, 12, 20), P(6, 14, 12, 20, 18, 14)],
            ["wedge.west"] = [P(21, 12, 4, 12), P(10, 6, 4, 12, 10, 18)],
        };
    }
}
