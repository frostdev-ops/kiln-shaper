using Kiln;

namespace KilnShaper.Perf;

/// <summary>Deterministic test content: rolling terrain (dirt over rock, a partly filled surface cell, stale terrain material on
/// the air above it), a built-up base with painted and unpainted blocks and stale building material on the air next to them,
/// and a big Blueprint (a hill base under a many-storey building).</summary>
public static class Scenes
{
    public const int SX = 384, SY = 192, SZ = 384;
    public const byte Dirt = 5, Rock = 9, Ore = 20, Wall = 140, Floor = 150, Pillar = 160, Decor = 170;

    public static double Height(int x, int z) => 90 + 10 * Math.Sin(x / 29.0) + 8 * Math.Cos(z / 41.0) + 4 * Math.Sin((x + z) / 13.0);

    public static ulong Hash(int x, int y, int z)
    {
        unchecked
        {
            ulong h = (ulong)x * 0x9E3779B97F4A7C15UL ^ (ulong)y * 0xC2B2AE3D27D4EB4FUL ^ (ulong)z * 0x165667B19E3779F9UL;
            h ^= h >> 29; h *= 0xBF58476D1CE4E5B9UL; h ^= h >> 32;
            return h;
        }
    }

    /// <summary>Fills <paramref name="w"/>: terrain everywhere, and a base of houses in x,z 200..330.</summary>
    public static void Build(DenseWorld w, bool withBase = true)
    {
        w.Clear();
        for (int z = 0; z < w.SZ; z++)
        for (int x = 0; x < w.SX; x++)
        {
            double h = Height(x, z);
            int top = (int)Math.Floor(h);
            for (int y = 0; y < Math.Min(top, w.SY); y++)
            {
                byte m = top - y <= 3 ? Dirt : Hash(x, y, z) % 50 == 0 ? Ore : Rock;
                w.SetRaw(x, y, z, (ushort)(m | 255 << 8));
            }
            byte partial = (byte)Math.Clamp((h - top) * 255, 0, 255);
            if (top < w.SY) w.SetRaw(x, top, z, partial == 0 ? Dirt : (ushort)(Dirt | partial << 8));
            if (top + 1 < w.SY) w.SetRaw(x, top + 1, z, Dirt); // stale terrain material on air
        }
        if (!withBase) return;
        // A base: 4 x 4 houses of 24 x 18 x 24 cells, walls and floors, 10% of wall cells unpainted (still blocks).
        for (int hx = 0; hx < 4; hx++)
        for (int hz = 0; hz < 4; hz++)
        {
            int x0 = 200 + hx * 32, z0 = 200 + hz * 32;
            int y0 = (int)Math.Floor(Height(x0 + 12, z0 + 12)) + 1;
            for (int z = z0; z < z0 + 24; z++)
            for (int y = y0; y < y0 + 18; y++)
            for (int x = x0; x < x0 + 24; x++)
            {
                bool wall = x == x0 || x == x0 + 23 || z == z0 || z == z0 + 23;
                bool floor = (y - y0) % 6 == 0;
                if (!wall && !floor) { w.SetRaw(x, y, z, 0); continue; }
                byte m = floor ? Floor : Wall;
                byte paint = Hash(x, y, z) % 10 == 0 ? (byte)0 : (byte)200;
                w.SetRaw(x, y, z, (ushort)(m | paint << 8), block: true);
            }
            // Stale building material on the air cells touching the house (what the game leaves next to a surface).
            for (int z = z0 - 1; z <= z0 + 24; z++)
            for (int y = y0 - 1; y <= y0 + 18; y++)
            for (int x = x0 - 1; x <= x0 + 24; x++)
            {
                if (w.RawAt(x, y, z) is var r && (r >> 8) != 0) continue; // occupied: not stale
                if ((r & 0xff) >= 128) continue;
                bool touches = Touch(w, x + 1, y, z) || Touch(w, x - 1, y, z) || Touch(w, x, y + 1, z) || Touch(w, x, y - 1, z) || Touch(w, x, y, z + 1) || Touch(w, x, y, z - 1);
                if (touches) w.SetRaw(x, y, z, Wall);
            }
        }
    }

    private static bool Touch(DenseWorld w, int x, int y, int z) => (uint)x < w.SX && (uint)y < w.SY && (uint)z < w.SZ && w.RawAt(x, y, z) >> 8 != 0 && (w.RawAt(x, y, z) & 0xff) >= 128;

    /// <summary>A Blueprint of <paramref name="sx"/> x <paramref name="sy"/> x <paramref name="sz"/> cells: an 18-cell hill under a
    /// many-storey building (outer walls, a floor every 10 cells, pillars every 16 cells, 3% decor).</summary>
    public static Voxel[] Blueprint(int sx, int sy, int sz)
    {
        var cells = new Voxel[(long)sx * sy * sz];
        int i = 0;
        for (int z = 0; z < sz; z++)
        for (int y = 0; y < sy; y++)
        for (int x = 0; x < sx; x++, i++)
        {
            if (y < 18) { cells[i] = Voxel.Of(Rock, 255); continue; }
            bool wall = x == 0 || x == sx - 1 || z == 0 || z == sz - 1;
            bool floor = (y - 18) % 10 == 0;
            bool pillar = x % 16 == 0 && z % 16 == 0;
            if (wall) cells[i] = Voxel.Of(Wall, 180);
            else if (floor) cells[i] = Voxel.Of(Floor, 128);
            else if (pillar) cells[i] = Voxel.Of(Pillar, 255);
            else if (Hash(x, y, z) % 33 == 0) cells[i] = Voxel.Of(Decor, 255);
        }
        return cells;
    }
}
