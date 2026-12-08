namespace KilnShaper.Core.Ops;

/// <summary>Finds sub-isosurface terrain (fill 1–127) in a proposed result that should be cleared: detached components
/// anywhere in air, and multi-cell clouds hanging off denser terrain without directly touching visible terrain (fill 128+),
/// a building, or the read boundary. Components connected to a building or the read boundary (unknown support) stay.</summary>
internal sealed class TerrainFragments(CellBox bounds, Func<CellPos, Cell> read)
{
    internal const byte SubIsosurfaceFill = 127;
    private enum State : byte { Visiting, Keep, Drop }
    private readonly Dictionary<CellPos, State> states = new();
    private static readonly CellPos[] neighbors =
        (from z in Enumerable.Range(-1, 3)
         from y in Enumerable.Range(-1, 3)
         from x in Enumerable.Range(-1, 3)
         where x != 0 || y != 0 || z != 0
         select new CellPos(x, y, z)).ToArray();

    internal static bool NearEmpty(Cell cell) => cell.Class == MaterialClass.Terrain && cell.Fill <= SubIsosurfaceFill;

    internal bool Detached(CellPos position)
    {
        if (states.TryGetValue(position, out var known)) return known == State.Drop;
        var component = new List<CellPos> { position };
        var direct = new List<bool> { false };
        states.Add(position, State.Visiting);
        bool externalSupport = false;
        for (int i = 0; i < component.Count; i++)
        {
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
                    if (cell.Class == MaterialClass.Block) externalSupport = true;
                    continue;
                }
                if (states.ContainsKey(neighbor)) continue;
                states.Add(neighbor, State.Visiting);
                component.Add(neighbor);
                direct.Add(false);
            }
            direct[i] = touchesSurface;
        }
        for (int i = 0; i < component.Count; i++)
            states[component[i]] = externalSupport || direct[i] ? State.Keep : State.Drop;
        return states[position] == State.Drop;
    }
}
