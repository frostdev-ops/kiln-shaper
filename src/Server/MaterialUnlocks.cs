using Kiln;

namespace KilnShaper.Server;

/// <summary>Resolve the material requirements used by the world's terrain and building registries.
/// Item recipes can have different requirements. Uses <see cref="KnowledgeMode.Player"/> so the requesting player's
/// progression mode (shared world or personal) applies.</summary>
[ServerOnly]
internal static class MaterialUnlocks
{
    public static IReadOnlyDictionary<byte, bool?> Check(EntityId player, IReadOnlyCollection<byte> requested)
    {
        if (player.IsNone || requested.Count == 0) return new Dictionary<byte, bool?>();
        try
        {
            if (!IsKnowledgeReady(Knowledge.Available, Knowledge.Status)) return new Dictionary<byte, bool?>();
            if (!TryPickPart0(ReflectedResources.All("keen::TerraformingEfficiencyRegistryResource"), r => r.Part, out var registry) ||
                registry is null)
                return new Dictionary<byte, bool?>();
            var types = GameTypes.Find("keen::KnowledgeQueryDataType")?.EnumValues;
            var comparisons = GameTypes.Find("keen::CompareOperator")?.EnumValues;
            if (types is null || comparisons is null) return new Dictionary<byte, bool?>();
            var result = new Dictionary<byte, bool?>(requested.Count);
            if (requested.Any(m => m is > 0 and < 128)) Read(false);
            if (requested.Any(m => m >= 128)) Read(true);
            return result;

            void Read(bool building)
            {
                // Fetch columns once for the whole edit. Every native read runs on the same server tick.
                var list = building ? "buildingConfigs" : "terrainConfigs";
                const string query = "worldKnowledgeQueryData.";
                AddRows(result, requested, building,
                    registry.GetAll<byte>(list, building ? "buildingMaterial.value" : "terrainMaterial.value"),
                    registry.GetAll<uint>(list, query + "knowledgeOrQueryId.value"),
                    registry.GetAll<long>(list, query + "type"),
                    registry.GetAll<long>(list, query + "compareOperator"),
                    registry.GetAll<uint>(list, query + "compareValue"),
                    registry.GetAll<bool>(list, query + "isExplicitPlayerKnowledgeQuery"),
                    types, comparisons, q => Knowledge.TryQuery(player, q, KnowledgeMode.Player));
            }
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException or
            KeyNotFoundException or InvalidCastException or FormatException or OverflowException or InvalidDataException)
        {
            return new Dictionary<byte, bool?>();
        }
    }

    internal static bool IsKnowledgeReady(bool available, KnowledgeStatus? status) =>
        available && status is { Applying: true };

    internal static bool TryPickPart0<T>(IEnumerable<T> items, Func<T, uint> partOf, out T? chosen)
    {
        chosen = default;
        bool found = false;
        foreach (var item in items)
        {
            if (partOf(item) != 0) continue;
            if (found) { chosen = default; return false; }
            chosen = item;
            found = true;
        }
        return found;
    }

    internal static void AddRows(Dictionary<byte, bool?> result, IReadOnlyCollection<byte> requested, bool building,
        byte[] materials, uint[] ids, long[] kinds, long[] comparisons, uint[] values, bool[] personal,
        IReadOnlyList<(string Name, long Value)> typeNames, IReadOnlyList<(string Name, long Value)> compareNames,
        Func<KnowledgeQuery, bool?> query)
    {
        int n = materials.Length;
        if (ids.Length != n || kinds.Length != n || comparisons.Length != n || values.Length != n || personal.Length != n)
            return;
        for (int i = 0; i < n; i++)
        {
            if (materials[i] >= 128 || (!building && materials[i] == 0)) continue;
            byte material = (byte)(materials[i] + (building ? 128 : 0));
            if (!requested.Contains(material)) continue;
            // Neither an absent row nor an ambiguous duplicate constitutes a free material.
            if (!result.TryAdd(material, null)) { result[material] = null; continue; }
            if (ids[i] == 0) { result[material] = true; continue; }
            if (Named(typeNames, kinds[i], out KnowledgeQueryType type) &&
                Named(compareNames, comparisons[i], out KnowledgeCompare compare))
                result[material] = query(new(ids[i], type, compare, values[i], personal[i]));
        }
    }

    // The public enums have stable values. The game can renumber the corresponding reflected enums.
    private static bool Named<T>(IReadOnlyList<(string Name, long Value)> names, long value, out T parsed) where T : struct, Enum
    {
        foreach (var row in names)
            if (row.Value == value && Enum.TryParse(row.Name, out parsed) && Enum.GetName(parsed) == row.Name)
                return true;
        parsed = default;
        return false;
    }
}
