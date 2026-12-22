namespace KilnShaper.Core.Ops;

/// <summary>Finds sub-isosurface terrain (fill 1–127) in a proposed result that should be cleared: detached components
/// anywhere in air, multi-cell clouds hanging off visible terrain (fill 128+) or buildings without directly touching
/// them, and any sub-isosurface terrain inside a wholly-read 8x8x8 brick that contains no visible terrain (fill 128+) or
/// building block. Components connected to the read boundary (unknown support) stay unless inside a wholly-read
/// brick with no visible matter.</summary>
internal sealed class TerrainFragments(CellBox bounds, Func<CellPos, Cell> read)
{
    internal const byte SubIsosurfaceFill = 127;
    private enum State : byte { Visiting, Keep, Drop }
    private readonly Dictionary<CellPos, State> states = new();
    private readonly Dictionary<(int X, int Y, int Z), bool> brickHasVisible = new();
    private readonly List<CellPos> component = new();
    private readonly List<bool> direct = new();
    private static readonly CellPos[] neighbors =
        (from z in Enumerable.Range(-1, 3)
         from y in Enumerable.Range(-1, 3)
         from x in Enumerable.Range(-1, 3)
         where x != 0 || y != 0 || z != 0
         select new CellPos(x, y, z)).ToArray();

    internal static bool NearEmpty(Cell cell) => cell.Class == MaterialClass.Terrain && cell.Fill <= SubIsosurfaceFill;

    private bool BrickAllowsSubIsosurface(CellPos p)
    {
        var key = (p.X >> 3, p.Y >> 3, p.Z >> 3);
        if (brickHasVisible.TryGetValue(key, out bool allowed)) return allowed;
        long x0 = (long)key.Item1 << 3, y0 = (long)key.Item2 << 3, z0 = (long)key.Item3 << 3;
        if (x0 < bounds.X || x0 + 7 >= bounds.End.X ||
            y0 < bounds.Y || y0 + 7 >= bounds.End.Y ||
            z0 < bounds.Z || z0 + 7 >= bounds.End.Z)
        {
            brickHasVisible.Add(key, true);
            return true;
        }
        ComputeCancel.Step(); // up to 512 cells, each worked out as the kernel would change it
        int bx = (int)x0, by = (int)y0, bz = (int)z0;
        for (int dz = 0; dz < 8; dz++)
        for (int dy = 0; dy < 8; dy++)
        for (int dx = 0; dx < 8; dx++)
        {
            var cell = read(new CellPos(bx + dx, by + dy, bz + dz));
            if (!cell.IsAir && !NearEmpty(cell))
            {
                brickHasVisible.Add(key, true);
                return true;
            }
        }
        brickHasVisible.Add(key, false);
        return false;
    }

    internal bool Detached(CellPos position)
    {
        if (states.TryGetValue(position, out var known)) return known == State.Drop;
        if (!BrickAllowsSubIsosurface(position))
        {
            states.Add(position, State.Drop);
            return true;
        }
        component.Clear();
        direct.Clear();
        component.Add(position);
        direct.Add(false);
        states.Add(position, State.Visiting);
        bool externalSupport = false;
        for (int i = 0; i < component.Count; i++)
        {
            if (i % 64 == 63) ComputeCancel.Step(); // 26 neighbours each, all of a loose cloud of any size in one go
            bool touchesSurface = false;
            foreach (var offset in neighbors)
            {
                if (!component[i].TryOffset(offset, out var neighbor) || !bounds.Contains(neighbor))
                {
                    externalSupport = true;
                    touchesSurface = true;
                    continue;
                }
                var cell = read(neighbor);
                if (cell.IsAir) continue;
                if (!NearEmpty(cell))
                {
                    touchesSurface = true;
                    continue;
                }
                if (states.ContainsKey(neighbor)) continue;
                if (!BrickAllowsSubIsosurface(neighbor))
                {
                    states.Add(neighbor, State.Drop);
                    continue;
                }
                states.Add(neighbor, State.Visiting);
                component.Add(neighbor);
                direct.Add(false);
            }
            direct[i] = touchesSurface;
        }
        for (int i = 0; i < component.Count; i++)
        {
            if (i % LongWork.Cells == LongWork.Cells - 1) ComputeCancel.Step();
            states[component[i]] = externalSupport || direct[i] ? State.Keep : State.Drop;
        }
        return states[position] == State.Drop;
    }
}
