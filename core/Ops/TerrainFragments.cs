namespace KilnShaper.Core.Ops;

/// <summary>Finds detached near-empty terrain in a proposed result, not the old snapshot. A component of fill 1–40 is
/// kept if it touches denser terrain, a building, or the read boundary (its support is unknown). Edges and corners count
/// as connected too, conservatively preserving thin surface features.
/// This is a fill classification, not a limit on component or edit size.</summary>
internal sealed class TerrainFragments(CellBox bounds, Func<CellPos, Cell> read)
{
    internal const byte NearEmptyFill = 40;
    private enum State : byte { Visiting, Supported, Detached }
    private readonly Dictionary<CellPos, State> states = new();
    private static readonly CellPos[] neighbors =
        (from z in Enumerable.Range(-1, 3)
         from y in Enumerable.Range(-1, 3)
         from x in Enumerable.Range(-1, 3)
         where x != 0 || y != 0 || z != 0
         select new CellPos(x, y, z)).ToArray();

    internal static bool NearEmpty(Cell cell) => cell.Class == MaterialClass.Terrain && cell.Fill <= NearEmptyFill;

    internal bool Detached(CellPos position)
    {
        if (states.TryGetValue(position, out var known)) return known == State.Detached;
        var component = new List<CellPos> { position };
        states.Add(position, State.Visiting);
        bool supported = false;
        for (int i = 0; i < component.Count; i++)
        {
            foreach (var offset in neighbors)
            {
                if (!component[i].TryOffset(offset, out var neighbor) || !bounds.Contains(neighbor))
                {
                    supported = true;
                    continue;
                }
                var cell = read(neighbor);
                if (cell.IsAir) continue;
                if (!NearEmpty(cell)) { supported = true; continue; }
                if (states.ContainsKey(neighbor)) continue;
                states.Add(neighbor, State.Visiting);
                component.Add(neighbor);
            }
        }
        var result = supported ? State.Supported : State.Detached;
        foreach (var p in component) states[p] = result;
        return !supported;
    }
}
